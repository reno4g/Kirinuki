using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace Kirinuki.Shell;

internal sealed class TrayIcon : IDisposable
{
    private readonly WinForms.NotifyIcon _icon;
    private readonly WinForms.ToolStripMenuItem _captureItem;
    private readonly WinForms.ToolStripMenuItem _recordItem;
    private readonly WinForms.ToolStripMenuItem _replayItem;
    private readonly WinForms.ToolStripMenuItem _replaySaveItem;
    private readonly Drawing.Icon _idleIcon;
    private readonly Drawing.Icon _recordingIcon;
    private string? _captureHotkey;
    private string? _recordHotkey;
    private string? _replaySaveHotkey;
    private bool _recording;
    private TimeSpan _recordedFor;
    private bool _replayRunning;
    private TimeSpan _buffered;

    public TrayIcon()
    {
        _captureItem = new WinForms.ToolStripMenuItem("撮影", null, (_, _) => CaptureRequested?.Invoke(this, EventArgs.Empty))
        {
            Font = new Drawing.Font(WinForms.Control.DefaultFont, Drawing.FontStyle.Bold),
        };
        _recordItem = new WinForms.ToolStripMenuItem("録画開始", null, (_, _) => RecordRequested?.Invoke(this, EventArgs.Empty));
        _replayItem = new WinForms.ToolStripMenuItem("常時録画を開始", null, (_, _) => ReplayToggleRequested?.Invoke(this, EventArgs.Empty));
        _replaySaveItem = new WinForms.ToolStripMenuItem("直近を保存", null, (_, _) => ReplaySaveRequested?.Invoke(this, EventArgs.Empty))
        {
            Enabled = false,
        };

        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add(_captureItem);
        menu.Items.Add(_recordItem);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(_replayItem);
        menu.Items.Add(_replaySaveItem);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Kirinuki を開く", null, (_, _) => OpenRequested?.Invoke(this, EventArgs.Empty));
        menu.Items.Add("作業フォルダを開く", null, (_, _) => OpenFolderRequested?.Invoke(this, EventArgs.Empty));
        menu.Items.Add("設定…", null, (_, _) => SettingsRequested?.Invoke(this, EventArgs.Empty));
        menu.Items.Add("使い方（PDF）", null, (_, _) => GuideRequested?.Invoke(this, EventArgs.Empty));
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
    public event EventHandler? ReplayToggleRequested;
    public event EventHandler? ReplaySaveRequested;
    public event EventHandler? OpenRequested;
    public event EventHandler? OpenFolderRequested;
    public event EventHandler? SettingsRequested;
    public event EventHandler? GuideRequested;
    public event EventHandler? ExitRequested;

    public void SetHotkeyLabels(string? capture, string? record, string? replaySave)
    {
        _captureHotkey = capture;
        _recordHotkey = record;
        _replaySaveHotkey = replaySave;
        Refresh();
    }

    /// <summary>Red dot on the icon and a stop entry in the menu while recording.</summary>
    public void SetRecording(bool recording)
    {
        _recording = recording;
        _recordedFor = TimeSpan.Zero;
        Refresh();
    }

    public void SetRecordingTime(TimeSpan elapsed)
    {
        _recordedFor = elapsed;
        UpdateText();
    }

    /// <summary>The always-on buffer: the menu offers to stop it and to save what it holds.</summary>
    public void SetReplay(bool running, TimeSpan buffered)
    {
        _replayRunning = running;
        _buffered = buffered;
        Refresh();
    }

    public void SetBuffered(TimeSpan buffered)
    {
        _buffered = buffered;
        _replayItem.Text = Label(ReplayLabel(), null);
        UpdateText();
    }

    private void Refresh()
    {
        _icon.Icon = _recording || _replayRunning ? _recordingIcon : _idleIcon;
        _captureItem.Text = Label("撮影", _captureHotkey);
        _recordItem.Text = Label(_recording ? "録画を停止" : "録画開始", _recordHotkey);
        _replayItem.Text = Label(ReplayLabel(), null);
        _replaySaveItem.Text = Label("直近を保存", _replaySaveHotkey);
        _replaySaveItem.Enabled = _replayRunning;
        UpdateText();
    }

    private string ReplayLabel() => _replayRunning
        ? $"常時録画を停止（{Held(_buffered)}保持中）"
        : "常時録画を開始";

    private static string Held(TimeSpan span) =>
        span.TotalMinutes < 1 ? $"{span.TotalSeconds:0} 秒ぶん" : $"{span.TotalMinutes:0.0} 分ぶん";

    private void UpdateText()
    {
        var parts = new List<string>();
        if (_recording) parts.Add($"録画中 {_recordedFor:m\\:ss}");
        if (_replayRunning) parts.Add($"常時録画 {_buffered:m\\:ss}");
        _icon.Text = parts.Count == 0 ? "Kirinuki" : $"Kirinuki（{string.Join(" / ", parts)}）";
    }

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
