using System.Diagnostics;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;

namespace Kirinuki.Recording;

public sealed record CapturedFrame(ID3D11Texture2D Texture, TimeSpan Timestamp, int Width, int Height) : IDisposable
{
    public void Dispose() => Texture.Dispose();
}

/// <summary>
/// Continuous capture of one monitor via Windows Graphics Capture. Frames arrive only when
/// the screen changes; each one is copied into its own texture so the caller can hold it
/// while the capture pool recycles its own buffers.
/// </summary>
public sealed class MonitorCapture : IDisposable
{
    private const int PoolBuffers = 4;

    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private readonly GraphicsCaptureItem _item;
    private readonly Direct3D11CaptureFramePool _pool;
    private readonly GraphicsCaptureSession _session;
    private readonly object _gate = new();
    private TimeSpan? _start;
    private bool _stopped;

    public MonitorCapture(IntPtr monitor)
    {
        D3D11.D3D11CreateDevice(
            null, DriverType.Hardware,
            DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport,
            [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0],
            out _device!).CheckError();
        _context = _device.ImmediateContext;

        _item = Interop.CreateItemForMonitor(monitor);
        Width = _item.Size.Width;
        Height = _item.Size.Height;

        var winRtDevice = Interop.CreateWinRtDevice(_device);
        _pool = Direct3D11CaptureFramePool.CreateFreeThreaded(winRtDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, PoolBuffers, _item.Size);
        _pool.FrameArrived += OnFrameArrived;
        _session = _pool.CreateCaptureSession(_item);
        // The yellow border is Windows' own capture indicator; keep it off for a clean image.
        // The property only exists on newer builds, so it is set through the ABI by name.
        TrySetBorderRequired(_session, false);
        _session.IsCursorCaptureEnabled = true;
    }

    /// <summary>Raised on a capture thread. The handler owns the frame and must dispose it.</summary>
    public event Action<CapturedFrame>? FrameArrived;

    /// <summary>Raised when the monitor goes away (unplugged, resolution change).</summary>
    public event Action? Closed;

    public ID3D11Device Device => _device;
    public int Width { get; }
    public int Height { get; }

    public void Start()
    {
        // Frame timestamps are QPC-based, so the timeline can start at the moment of the
        // call rather than at the first frame — which may be seconds away on a still screen.
        lock (_gate) _start = TimeSpan.FromSeconds((double)Stopwatch.GetTimestamp() / Stopwatch.Frequency);
        _session.StartCapture();
    }

    private void OnFrameArrived(Direct3D11CaptureFramePool pool, object? args)
    {
        using var frame = pool.TryGetNextFrame();
        if (frame is null) return;
        lock (_gate)
        {
            if (_stopped) return;
            _start ??= frame.SystemRelativeTime;
            var timestamp = frame.SystemRelativeTime - _start.Value;
            if (timestamp < TimeSpan.Zero) timestamp = TimeSpan.Zero;

            using var source = Interop.GetTexture(frame.Surface);
            var description = source.Description;
            // A plain GPU copy: the encoder reads it later, after the pool has moved on.
            description.BindFlags = BindFlags.ShaderResource;
            description.Usage = ResourceUsage.Default;
            description.CPUAccessFlags = CpuAccessFlags.None;
            description.MiscFlags = ResourceOptionFlags.None;
            var copy = _device.CreateTexture2D(description);
            _context.CopyResource(copy, source);
            _context.Flush();

            FrameArrived?.Invoke(new CapturedFrame(copy, timestamp, (int)description.Width, (int)description.Height));
        }
    }

    /// <summary>
    /// IsBorderRequired arrived in a later Windows 11 build, and the projection this app
    /// targets does not expose it. Setting it is a nicety, so a failure is ignored.
    /// </summary>
    private static void TrySetBorderRequired(GraphicsCaptureSession session, bool required)
    {
        try
        {
            var property = session.GetType().GetProperty("IsBorderRequired");
            if (property?.CanWrite == true) property.SetValue(session, required);
        }
        catch (Exception e) when (e is MissingMemberException or System.Reflection.TargetInvocationException or NotSupportedException)
        {
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_stopped) return;
            _stopped = true;
        }
        _pool.FrameArrived -= OnFrameArrived;
        _session.Dispose();
        _pool.Dispose();
        _context.Dispose();
        _device.Dispose();
        Closed?.Invoke();
    }
}
