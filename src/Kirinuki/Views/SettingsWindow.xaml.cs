using System.Windows;
using System.Windows.Input;
using Kirinuki.Core.Settings;
using Microsoft.Win32;

namespace Kirinuki.Views;

internal partial class SettingsWindow : Window
{
    private readonly AppSettings _current;
    private HotkeySetting _hotkey;

    public SettingsWindow(AppSettings current)
    {
        InitializeComponent();
        _current = current;
        FolderBox.Text = current.WorkFolder;
        _hotkey = current.Hotkey;
        HotkeyBox.Text = _hotkey.ToString();
        Result = current;
    }

    public AppSettings Result { get; private set; }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "作業フォルダを選択" };
        if (Directory.Exists(FolderBox.Text)) dialog.InitialDirectory = FolderBox.Text;
        if (dialog.ShowDialog(this) == true) FolderBox.Text = dialog.FolderName;
    }

    private void HotkeyBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt
            or Key.LWin or Key.RWin or Key.Tab or Key.Escape) return;

        var modifiers = Keyboard.Modifiers;
        var isFunctionKey = key is >= Key.F1 and <= Key.F24 or Key.PrintScreen;
        if (modifiers == ModifierKeys.None && !isFunctionKey)
        {
            HotkeyError.Text = "Ctrl / Shift / Alt / Win のどれかと組み合わせてください（F キーと PrintScreen は単独でも可）。";
            return;
        }
        HotkeyError.Text = "";
        _hotkey = new HotkeySetting(modifiers, key);
        HotkeyBox.Text = _hotkey.ToString();
    }

    private void ResetHotkey_Click(object sender, RoutedEventArgs e)
    {
        _hotkey = HotkeySetting.Default;
        HotkeyBox.Text = _hotkey.ToString();
        HotkeyError.Text = "";
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var folder = FolderBox.Text.Trim();
        if (folder.Length == 0 || !Path.IsPathFullyQualified(folder))
        {
            MessageBox.Show(this, "作業フォルダはフルパスで指定してください。", "Kirinuki", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        try
        {
            Directory.CreateDirectory(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            MessageBox.Show(this, $"このフォルダは使えません。\n{ex.Message}", "Kirinuki", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        Result = new AppSettings { WorkFolder = folder, Hotkey = _hotkey, View = _current.View };
        DialogResult = true;
    }
}
