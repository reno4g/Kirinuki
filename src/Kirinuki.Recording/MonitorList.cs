using System.Runtime.InteropServices;

namespace Kirinuki.Recording;

public sealed record MonitorInfo(IntPtr Handle, string DeviceName, string Label, int Width, int Height, bool IsPrimary);

public static partial class MonitorList
{
    private const uint MonitorDefaultToPrimary = 1;
    private const int MonitorInfoFlagPrimary = 1;

    /// <summary>Monitors in the order Windows reports them, primary first.</summary>
    public static IReadOnlyList<MonitorInfo> All()
    {
        var monitors = new List<MonitorInfo>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (handle, _, _, _) =>
        {
            if (TryDescribe(handle) is { } info) monitors.Add(info);
            return true;
        }, IntPtr.Zero);
        return monitors.OrderByDescending(m => m.IsPrimary).ToList();
    }

    /// <summary>The monitor saved in settings, falling back to the primary one.</summary>
    public static MonitorInfo Resolve(string? deviceName)
    {
        var monitors = All();
        return monitors.FirstOrDefault(m => m.DeviceName == deviceName)
            ?? monitors.FirstOrDefault(m => m.IsPrimary)
            ?? monitors.FirstOrDefault()
            ?? Primary();
    }

    private static MonitorInfo Primary()
    {
        var handle = MonitorFromPoint(default, MonitorDefaultToPrimary);
        return TryDescribe(handle) ?? new MonitorInfo(handle, "", "プライマリ", 0, 0, true);
    }

    private static MonitorInfo? TryDescribe(IntPtr handle)
    {
        var info = new MonitorInfoEx { Size = Marshal.SizeOf<MonitorInfoEx>() };
        if (!GetMonitorInfo(handle, ref info)) return null;
        var width = info.Monitor.Right - info.Monitor.Left;
        var height = info.Monitor.Bottom - info.Monitor.Top;
        var isPrimary = (info.Flags & MonitorInfoFlagPrimary) != 0;
        var label = $"{width} × {height}{(isPrimary ? "（メイン）" : "")}";
        return new MonitorInfo(handle, info.DeviceName, label, width, height, isPrimary);
    }

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr dc, IntPtr rect, IntPtr data);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumDisplayMonitors(IntPtr dc, IntPtr clip,
        [MarshalAs(UnmanagedType.FunctionPtr)] MonitorEnumProc callback, IntPtr data);

    // MonitorInfoEx carries an inline fixed-length string, which the source-generated
    // marshaller does not handle; DllImport does.
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfoEx info);

    [LibraryImport("user32.dll")]
    private static partial IntPtr MonitorFromPoint(NativePoint point, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfoEx
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public int Flags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
    }
}
