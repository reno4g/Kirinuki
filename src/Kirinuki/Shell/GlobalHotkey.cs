using System.Windows.Input;
using System.Windows.Interop;
using Kirinuki.Core.Settings;

namespace Kirinuki.Shell;

/// <summary>System-wide hotkey via RegisterHotKey on a message-only window.</summary>
internal sealed class GlobalHotkey : IDisposable
{
    private const int HotkeyId = 0x4B31;
    private static readonly IntPtr HwndMessage = new(-3);

    private readonly HwndSource _source;
    private bool _registered;

    public GlobalHotkey()
    {
        _source = new HwndSource(new HwndSourceParameters("KirinukiHotkey") { ParentWindow = HwndMessage, WindowStyle = 0 });
        _source.AddHook(WndProc);
    }

    public event EventHandler? Pressed;

    /// <summary>Returns false when another app already owns the combination.</summary>
    public bool Register(HotkeySetting hotkey)
    {
        Unregister();
        // ModifierKeys values match the MOD_* flags (Alt=1, Control=2, Shift=4, Windows=8).
        var modifiers = (uint)hotkey.Modifiers | Native.MOD_NOREPEAT;
        var vk = (uint)KeyInterop.VirtualKeyFromKey(hotkey.Key);
        _registered = Native.RegisterHotKey(_source.Handle, HotkeyId, modifiers, vk);
        return _registered;
    }

    public void Unregister()
    {
        if (!_registered) return;
        Native.UnregisterHotKey(_source.Handle, HotkeyId);
        _registered = false;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Native.WM_HOTKEY && wParam.ToInt32() == HotkeyId)
        {
            handled = true;
            Pressed?.Invoke(this, EventArgs.Empty);
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        Unregister();
        _source.RemoveHook(WndProc);
        _source.Dispose();
    }
}
