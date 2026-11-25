using System.Runtime.InteropServices;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace Kirinuki.Recording;

/// <summary>
/// Bridges WinRT capture types and the plain COM D3D11 objects Vortice exposes. The two
/// interop interfaces involved are called through their COM vtables: they are factory-level
/// interfaces that the C# projection does not surface.
/// </summary>
internal static unsafe partial class Interop
{
    private static readonly Guid IGraphicsCaptureItemInteropIid = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
    private static readonly Guid IGraphicsCaptureItemIid = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
    private static readonly Guid IDirect3DDxgiInterfaceAccessIid = new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");

    [LibraryImport("d3d11.dll")]
    private static partial int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);

    [LibraryImport("combase.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int WindowsCreateString(string sourceString, int length, out IntPtr hstring);

    [LibraryImport("combase.dll")]
    private static partial int WindowsDeleteString(IntPtr hstring);

    [LibraryImport("combase.dll")]
    private static partial int RoGetActivationFactory(IntPtr classId, in Guid iid, out IntPtr factory);

    /// <summary>Wraps a D3D11 device as the WinRT device the capture API expects.</summary>
    public static IDirect3DDevice CreateWinRtDevice(ID3D11Device device)
    {
        using var dxgi = device.QueryInterface<IDXGIDevice>();
        Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi.NativePointer, out var abi));
        try
        {
            return MarshalInterface<IDirect3DDevice>.FromAbi(abi);
        }
        finally
        {
            Marshal.Release(abi);
        }
    }

    public static GraphicsCaptureItem CreateItemForMonitor(IntPtr monitor)
    {
        var factory = GetActivationFactory("Windows.Graphics.Capture.GraphicsCaptureItem", IGraphicsCaptureItemInteropIid);
        try
        {
            // IGraphicsCaptureItemInterop: IUnknown (0-2), CreateForWindow (3), CreateForMonitor (4).
            var createForMonitor = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)(*(void***)factory)[4];
            IntPtr abi;
            var iid = IGraphicsCaptureItemIid;
            Marshal.ThrowExceptionForHR(createForMonitor(factory, monitor, &iid, &abi));
            try
            {
                return MarshalInterface<GraphicsCaptureItem>.FromAbi(abi);
            }
            finally
            {
                Marshal.Release(abi);
            }
        }
        finally
        {
            Marshal.Release(factory);
        }
    }

    /// <summary>Unwraps the D3D11 texture behind a captured frame's surface.</summary>
    public static ID3D11Texture2D GetTexture(IDirect3DSurface surface)
    {
        var surfaceAbi = MarshalInterface<IDirect3DSurface>.FromManaged(surface);
        try
        {
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(surfaceAbi, in IDirect3DDxgiInterfaceAccessIid, out var access));
            try
            {
                // IDirect3DDxgiInterfaceAccess: IUnknown (0-2), GetInterface (3).
                var getInterface = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)(*(void***)access)[3];
                var iid = typeof(ID3D11Texture2D).GUID;
                IntPtr texture;
                Marshal.ThrowExceptionForHR(getInterface(access, &iid, &texture));
                return new ID3D11Texture2D(texture);
            }
            finally
            {
                Marshal.Release(access);
            }
        }
        finally
        {
            Marshal.Release(surfaceAbi);
        }
    }

    /// <summary>
    /// Seeks a source reader. Vortice's SetCurrentPosition overload does not move the read
    /// position, so the COM method is called directly with a PROPVARIANT holding the time.
    /// </summary>
    public static void Seek(Vortice.MediaFoundation.IMFSourceReader reader, TimeSpan position)
    {
        const int setCurrentPositionSlot = 8;
        const ushort VT_I8 = 20;

        var instance = reader.NativePointer;
        var setCurrentPosition = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, byte*, int>)(*(void***)instance)[setCurrentPositionSlot];

        // PROPVARIANT: type tag up front, then the value at the 8-byte aligned union.
        Span<byte> variant = stackalloc byte[24];
        variant.Clear();
        BitConverter.TryWriteBytes(variant, VT_I8);
        BitConverter.TryWriteBytes(variant[8..], position.Ticks);

        var timeFormat = Guid.Empty;
        fixed (byte* value = variant)
        {
            Marshal.ThrowExceptionForHR(setCurrentPosition(instance, &timeFormat, value));
        }
    }

    /// <summary>
    /// Sets a UINT32 encoder parameter through ICodecAPI, which neither the sink writer
    /// nor Vortice exposes directly. Returns false when the encoder does not support it.
    /// </summary>
    public static bool TrySetCodecValue(IntPtr codecApi, Guid parameter, uint value)
    {
        const int setValueSlot = 9;
        const ushort VT_UI4 = 19;

        if (codecApi == IntPtr.Zero) return false;
        var setValue = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, byte*, int>)(*(void***)codecApi)[setValueSlot];

        Span<byte> variant = stackalloc byte[24];
        variant.Clear();
        BitConverter.TryWriteBytes(variant, VT_UI4);
        BitConverter.TryWriteBytes(variant[8..], value);

        fixed (byte* data = variant)
        {
            return setValue(codecApi, &parameter, data) >= 0;
        }
    }

    private static IntPtr GetActivationFactory(string runtimeClassName, Guid iid)
    {
        Marshal.ThrowExceptionForHR(WindowsCreateString(runtimeClassName, runtimeClassName.Length, out var classId));
        try
        {
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(classId, in iid, out var factory));
            return factory;
        }
        finally
        {
            WindowsDeleteString(classId);
        }
    }
}
