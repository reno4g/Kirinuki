using WinForms = System.Windows.Forms;

namespace Kirinuki.Shell;

internal sealed class TrayIcon : IDisposable
{
    private readonly WinForms.NotifyIcon _icon;
    private readonly WinForms.ToolStripMenuItem _captureItem;

    public TrayIcon()
    {
        _captureItem = new WinForms.ToolStripMenuItem("撮影", null, (_, _) => CaptureRequested?.Invoke(this, EventArgs.Empty));
        _captureItem.Font = new System.Drawing.Font(_captureItem.Font, System.Drawing.FontStyle.Bold);

        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add(_captureItem);
        menu.Items.Add("Kirinuki を開く", null, (_, _) => OpenRequested?.Invoke(this, EventArgs.Empty));
        menu.Items.Add("作業フォルダを開く", null, (_, _) => OpenFolderRequested?.Invoke(this, EventArgs.Empty));
        menu.Items.Add("設定…", null, (_, _) => SettingsRequested?.Invoke(this, EventArgs.Empty));
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("終了", null, (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty));

        _icon = new WinForms.NotifyIcon
        {
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!),
            Text = "Kirinuki",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left) OpenRequested?.Invoke(this, EventArgs.Empty);
        };
    }

    public event EventHandler? CaptureRequested;
    public event EventHandler? OpenRequested;
    public event EventHandler? OpenFolderRequested;
    public event EventHandler? SettingsRequested;
    public event EventHandler? ExitRequested;

    public void SetHotkeyLabel(string? hotkey) =>
        _captureItem.Text = hotkey is null ? "撮影" : $"撮影\t{hotkey}";

    public void Notify(string title, string message, bool warning = false) =>
        _icon.ShowBalloonTip(4000, title, message, warning ? WinForms.ToolTipIcon.Warning : WinForms.ToolTipIcon.Info);

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}
