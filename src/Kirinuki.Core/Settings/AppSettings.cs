using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Input;
using Kirinuki.Core.Recording;

namespace Kirinuki.Core.Settings;

public sealed class AppSettings
{
    public string WorkFolder { get; set; } = DefaultWorkFolder;

    public HotkeySetting Hotkey { get; set; } = HotkeySetting.Default;

    /// <summary>Last history layout the user chose in the main window.</summary>
    public HistoryView View { get; set; } = HistoryView.List;

    public RecordingSettings Recording { get; set; } = new();

    public static string DefaultWorkFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Kirinuki");
}

public sealed class RecordingSettings
{
    public HotkeySetting Hotkey { get; set; } = DefaultHotkey;

    /// <summary>Device name of the monitor to record, or null for the primary one.</summary>
    public string? MonitorDeviceName { get; set; }

    public VideoQuality Quality { get; set; } = VideoQuality.Standard;

    public int Fps { get; set; } = 30;

    public bool CaptureAudio { get; set; } = true;

    public static HotkeySetting DefaultHotkey { get; } = new(ModifierKeys.Control | ModifierKeys.Shift, Key.D3);

    /// <summary>Keeps values written by other versions inside the supported range.</summary>
    public RecordingSettings Normalized() => new()
    {
        Hotkey = Hotkey ?? DefaultHotkey,
        MonitorDeviceName = string.IsNullOrWhiteSpace(MonitorDeviceName) ? null : MonitorDeviceName,
        Quality = Enum.IsDefined(Quality) ? Quality : VideoQuality.Standard,
        Fps = Fps is 30 or 60 ? Fps : 30,
        CaptureAudio = CaptureAudio,
    };
}

public enum HistoryView { List, Grid }

public sealed record HotkeySetting(ModifierKeys Modifiers, Key Key)
{
    public static HotkeySetting Default { get; } = new(ModifierKeys.Control | ModifierKeys.Shift, Key.D2);

    public override string ToString()
    {
        var parts = new List<string>();
        if (Modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (Modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (Modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (Modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(KeyLabel(Key));
        return string.Join("+", parts);
    }

    private static string KeyLabel(Key key) => key switch
    {
        >= Key.D0 and <= Key.D9 => ((int)(key - Key.D0)).ToString(),
        >= Key.NumPad0 and <= Key.NumPad9 => "Num" + (int)(key - Key.NumPad0),
        _ => key.ToString(),
    };
}

public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _path;

    public SettingsStore(string path) => _path = path;

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Kirinuki", "settings.json");

    /// <summary>Loads settings; missing or unreadable files fall back to defaults.</summary>
    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(_path)) return new AppSettings();
            var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_path), JsonOptions) ?? new AppSettings();
            if (string.IsNullOrWhiteSpace(settings.WorkFolder)) settings.WorkFolder = AppSettings.DefaultWorkFolder;
            settings.Hotkey ??= HotkeySetting.Default;
            settings.Recording = (settings.Recording ?? new RecordingSettings()).Normalized();
            return settings;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path, JsonSerializer.Serialize(settings, JsonOptions));
    }
}
