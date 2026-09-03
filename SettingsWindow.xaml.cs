using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace StickyNoteIt;

public partial class SettingsWindow : Window
{
    private readonly Settings _settings;
    private bool _loading;

    /// <summary>Raised when the user changes something; the app saves and applies it.</summary>
    public event EventHandler? SettingsChanged;

    public SettingsWindow(Settings settings, bool hotKeyHeld)
    {
        InitializeComponent();
        _settings = settings;

        _loading = true;
        StartupCheck.IsChecked = settings.RunAtStartup;
        HotKeyCheck.IsChecked = settings.BoardHotKeyEnabled;
        UpdateCheck.IsChecked = settings.AutoUpdateCheck;
        // Names, not the choice objects: nothing here needs binding, and the list is
        // internal to the app.
        foreach (HotKeyChoice choice in HotKeyChoices.All) HotKeyBox.Items.Add(choice.Name);
        HotKeyBox.SelectedIndex = HotKeyChoices.IndexOf(settings.BoardHotKey);
        _loading = false;

        ShowHotKeyState(hotKeyHeld);
        BuildPalette();

        StorageBox.Text = Storage.MemoFolder;
        ModeText.Text = Storage.IsPortable
            ? "포터블 모드 — 프로그램 폴더 안에 저장되므로 폴더째 옮기면 메모도 함께 따라갑니다."
            : "프로그램 폴더에 쓸 수 없어 사용자 폴더(%APPDATA%)에 저장하고 있습니다.";

        string version = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
        VersionText.Text = "StickyNoteIt " + version.Split('+')[0];
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        // the app's note windows live inside explorer's desktop, so this process is
        // rarely the foreground one - push the dialog to the front explicitly
        DesktopPin.BringToFront(new WindowInteropHelper(this).Handle);
    }

    private void BuildPalette()
    {
        ColorPanel.Children.Clear();
        foreach (NoteColor color in NotePalette.Colors)
        {
            NoteColor choice = color;
            bool selected = choice.Id == _settings.DefaultNoteColor;

            var swatch = new Border
            {
                Width = 44,
                Height = 34,
                Margin = new Thickness(0, 0, 6, 8),
                CornerRadius = new CornerRadius(4),
                Background = NotePalette.Brush(choice.Body),
                BorderBrush = NotePalette.Brush(selected ? "#7A6A2E" : choice.Edge),
                BorderThickness = new Thickness(selected ? 2.5 : 1),
                Cursor = Cursors.Hand,
                ToolTip = choice.Name,
                Child = new TextBlock
                {
                    Text = selected ? "✓" : "",
                    FontSize = 15,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x4A, 0x42, 0x25)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            swatch.MouseLeftButtonDown += (_, _) => PickColor(choice.Id);
            ColorPanel.Children.Add(swatch);
        }
    }

    private void PickColor(string id)
    {
        if (_settings.DefaultNoteColor == id) return;
        _settings.DefaultNoteColor = id;
        BuildPalette();
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void StartupCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.RunAtStartup = StartupCheck.IsChecked == true;
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void HotKey_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.BoardHotKeyEnabled = HotKeyCheck.IsChecked == true;
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void HotKeyBox_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || HotKeyBox.SelectedIndex < 0) return;
        _settings.BoardHotKey = HotKeyChoices.All[HotKeyBox.SelectedIndex].Id;
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Says whether the shortcut is actually in hand. Windows gives a combination to
    /// whichever program asked for it first, so wanting one and holding one are two
    /// different things and only the app knows which happened.
    /// </summary>
    public void ShowHotKeyState(bool held)
    {
        bool wanted = _settings.BoardHotKeyEnabled;
        HotKeyBox.IsEnabled = wanted;

        HotKeyStatus.Text = !wanted ? ""
            : held ? "사용 중"
            : "다른 프로그램이 이미 쓰고 있습니다. 다른 조합을 골라 주세요.";
        HotKeyStatus.Foreground = NotePalette.Brush(held ? "#6E8A5A" : "#B4483C");
    }

    private void UpdateCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.AutoUpdateCheck = UpdateCheck.IsChecked == true;
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// A check the user asked for, which is the one that has to answer out loud. The
    /// release folder is read by scraping a Google page, so "nothing found" and
    /// "could not read the folder" are both possible and telling them apart is the
    /// only way to know the feature still works.
    /// </summary>
    private async void UpdateNow_Click(object sender, RoutedEventArgs e)
    {
        UpdateNowButton.IsEnabled = false;
        UpdateStatus.Text = "확인하는 중...";
        try
        {
            UpdateStatus.Text = await ((App)Application.Current).CheckForUpdate(askedByUser: true);
        }
        finally
        {
            UpdateNowButton.IsEnabled = true;
        }
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        Storage.EnsureMemoFolder();
        try
        {
            Process.Start(new ProcessStartInfo(Storage.MemoFolder) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            MessageBox.Show("폴더를 열지 못했습니다:\n" + Storage.MemoFolder, "StickyNoteIt");
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
