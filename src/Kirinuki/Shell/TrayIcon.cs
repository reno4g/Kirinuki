using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace Kirinuki.Shell;

internal sealed class TrayIcon : IDisposable
{
    private readonly WinForms.NotifyIcon _icon;
    private readonly WinForms.ToolStripMenuItem _captureItem;
    private readonly WinForms.ToolStripMenuItem _recordItem;
    private readonly Drawing.Icon _idleIcon;
    private readonly Drawing.Icon _recordingIcon;
    private string? _captureHotkey;
    private string? _recordHotkey;

    public TrayIcon()
    {
        _captureItem = new WinForms.ToolStripMenuItem("撮影", null, (_, _) => CaptureRequested?.Invoke(this, EventArgs.Empty))
        {
            Font = new Drawing.Font(WinForms.Control.DefaultFont, Drawing.FontStyle.Bold),
        };
        _recordItem = new WinForms.ToolStripMenuItem("録画開始", null, (_, _) => RecordRequested?.Invoke(this, EventArgs.Empty));

        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add(_captureItem);
        menu.Items.Add(_recordItem);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Kirinuki を開く", null, (_, _) => OpenRequested?.Invoke(this, EventArgs.Empty));
        menu.Items.Add("作業フォルダを開く", null, (_, _) => OpenFolderRequested?.Invoke(this, EventArgs.Empty));
        menu.Items.Add("設定…", null, (_, _) => SettingsRequested?.Invoke(this, EventArgs.Empty));
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("終了", null, (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty));

        _idleIcon = Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!)!;
        _recordingIcon = WithRecordingDot(_idleIcon);

        _icon = new WinForms.NotifyIcon
        {
            Icon = _idleIcon,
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
    public event EventHandler? RecordRequested;
    public event EventHandler? OpenRequested;
    public event EventHandler? OpenFolderRequested;
    public event EventHandler? SettingsRequested;
    public event EventHandler? ExitRequested;

    public void SetHotkeyLabels(string? capture, string? record)
    {
        _captureHotkey = capture;
        _recordHotkey = record;
        _captureItem.Text = Label("撮影", capture);
        SetRecording(false);
    }

    /// <summary>Red dot on the icon and a stop entry in the menu while recording.</summary>
    public void SetRecording(bool recording)
    {
        _icon.Icon = recording ? _recordingIcon : _idleIcon;
        _icon.Text = recording ? "Kirinuki（録画中）" : "Kirinuki";
        _recordItem.Text = Label(recording ? "録画を停止" : "録画開始", _recordHotkey);
        _captureItem.Text = Label("撮影", _captureHotkey);
    }

    public void SetRecordingTime(TimeSpan elapsed) =>
        _icon.Text = $"Kirinuki（録画中 {elapsed:m\\:ss}）";

    private static string Label(string text, string? hotkey) => hotkey is null ? text : $"{text}\t{hotkey}";

    private static Drawing.Icon WithRecordingDot(Drawing.Icon source)
    {
        using var bitmap = new Drawing.Bitmap(source.Width, source.Height, Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var graphics = Drawing.Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
            graphics.DrawIcon(source, new Drawing.Rectangle(0, 0, bitmap.Width, bitmap.Height));
            var size = bitmap.Width * 0.5f;
            using var brush = new Drawing.SolidBrush(Drawing.Color.FromArgb(230, 60, 60));
            using var pen = new Drawing.Pen(Drawing.Color.White, Math.Max(1, bitmap.Width * 0.06f));
            var dot = new Drawing.RectangleF(bitmap.Width - size, bitmap.Height - size, size, size);
            graphics.FillEllipse(brush, dot);
            graphics.DrawEllipse(pen, dot);
        }
        return Drawing.Icon.FromHandle(bitmap.GetHicon());
    }

    public void Notify(string title, string message, bool warning = false) =>
        _icon.ShowBalloonTip(4000, title, message, warning ? WinForms.ToolTipIcon.Warning : WinForms.ToolTipIcon.Info);

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _recordingIcon.Dispose();
        _idleIcon.Dispose();
    }
}
