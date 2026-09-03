using System.Drawing;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace StickyNoteIt;

public partial class App : Application
{
    /// <summary>
    /// How many notes may exist at once, the storage bin's included. The board
    /// shows six in slots of their own and cascades the rest over the seventh, so
    /// an unbounded count would eventually cascade off the board.
    ///
    /// Counting the bin's notes too means archiving never frees a slot, and
    /// restoring one never needs one - only making a new note can hit the ceiling.
    /// </summary>
    private const int MaxNotes = 12;

    private readonly List<Note> _notes = new();
    private readonly Dictionary<string, NoteWindow> _windows = new();

    private Forms.NotifyIcon? _tray;
    private SettingsWindow? _settingsWindow;
    private StorageBinWindow? _binWindow;
    private BoardWindow? _boardWindow;
    private HotKey? _hotKey;

    /// <summary>Whether the board shortcut is actually held right now, not merely wanted.</summary>
    private bool _hotKeyHeld;

    private Settings _settings = new();
    private DispatcherTimer? _watchdog;
    private DispatcherTimer? _saveTimer;
    private DispatcherTimer? _startupTimer;

    /// <summary>Guards against a startup check and a settings-window check overlapping.</summary>
    private bool _checkingUpdate;

    private IntPtr _layer;
    private (int X, int Y, int Width, int Height) _layerBounds;
    private Mutex? _singleInstance;

    protected override void OnStartup(StartupEventArgs e)
    {
        _singleInstance = new Mutex(initiallyOwned: true, @"Local\StickyNoteIt.SingleInstance", out bool isFirst);
        if (!isFirst)
        {
            Shutdown();
            return;
        }

        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        _settings = SettingsStore.Load();
        SettingsStore.Save(_settings);
        // Re-applying also refreshes the recorded path, so autostart survives the
        // portable folder being moved.
        AutoStart.SetEnabled(_settings.RunAtStartup);

        _notes.AddRange(NoteStore.Load());
        if (_notes.Count == 0)
        {
            _notes.Add(NewNoteModel());
            NoteStore.Save(_notes);
        }

        BuildTray();

        _hotKey = new HotKey();
        _hotKey.Pressed += (_, _) => OpenBoard();
        ApplyHotKey();

        _layer = DesktopPin.FindDesktopLayer();
        _layerBounds = DesktopPin.LayerBounds(_layer);
        foreach (Note note in OnDesktop()) OpenWindow(note);

        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer!.Stop();
            NoteStore.Save(_notes);
        };

        // Notes live inside explorer's desktop, so an explorer restart destroys
        // every one of them. Watch for the new desktop layer and rebuild.
        _watchdog = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _watchdog.Tick += Watchdog_Tick;
        _watchdog.Start();

        ScheduleStartupChecks();

        SessionEnding += (_, _) => NoteStore.Save(_notes);
    }

    // ---- notes -------------------------------------------------------------

    private Note NewNoteModel()
    {
        double scale = DesktopPin.SystemScale();
        int width = (int)(300 * scale);
        int height = (int)(280 * scale);
        Rectangle area = Forms.Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);

        int step = (int)(34 * scale);
        int slot = _notes.Count % 8;
        int x = Math.Min(area.Left + (int)(150 * scale) + step * slot, area.Right - width - 10);
        int y = Math.Min(area.Top + (int)(120 * scale) + step * slot, area.Bottom - height - 10);

        return new Note
        {
            X = Math.Max(area.Left, x),
            Y = Math.Max(area.Top, y),
            Width = width,
            Height = height,
            Color = _settings.DefaultNoteColor,
        };
    }

    private void AddNote()
    {
        if (IsFull()) return;

        Note note = NewNoteModel();
        _notes.Add(note);
        OpenWindow(note)?.FocusEditor();
        ScheduleSave();
    }

    /// <summary>
    /// The notes that belong on the desktop. Archived ones are skipped here *and*
    /// in the watchdog - miss either one and the watchdog puts an archived note
    /// back on screen two seconds later.
    /// </summary>
    private IEnumerable<Note> OnDesktop() => _notes.Where(n => !n.Archived);

    /// <summary>
    /// Getting a note out of the way, from the note itself or from a board card.
    /// Both ask the same question, so the asking lives here rather than in either
    /// window.
    /// </summary>
    private void CloseNote(Note note)
    {
        // An empty note holds nothing to lose, so it just goes.
        if (string.IsNullOrWhiteSpace(note.Text))
        {
            DeleteNote(note);
            return;
        }

        switch (CloseNoteDialog.Ask(note))
        {
            case CloseNoteChoice.Delete:
                DeleteNote(note);
                break;
            case CloseNoteChoice.Archive:
                ArchiveNote(note);
                break;
        }
    }

    private void DeleteNote(Note note)
    {
        _notes.RemoveAll(n => n.Id == note.Id);
        CloseWindowFor(note);
        NoteStore.Save(_notes);
        RefreshViews();
    }

    /// <summary>Takes the note off the desktop but keeps it: the storage bin.</summary>
    private void ArchiveNote(Note note)
    {
        note.Archived = true;
        note.ArchivedAt = DateTime.UtcNow;
        CloseWindowFor(note);
        NoteStore.Save(_notes);
        RefreshViews();
    }

    private void RestoreNote(Note note)
    {
        note.Archived = false;
        note.ArchivedAt = null;
        // Its stored position may be off a display that has since gone; SetBounds
        // clamps it back into the desktop layer.
        OpenWindow(note);
        NoteStore.Save(_notes);
        RefreshViews();
    }

    /// <summary>The board and the bin both read the note list, so they refresh together.</summary>
    private void RefreshViews()
    {
        _binWindow?.Refresh();
        _boardWindow?.Refresh();
    }

    /// <summary>Says so, and tells the user, when there is no room for another note.</summary>
    private bool IsFull()
    {
        if (_notes.Count < MaxNotes) return false;

        MessageBox.Show(
            $"메모는 보관함에 있는 것까지 합쳐 최대 {MaxNotes}개까지만 만들 수 있습니다."
            + Environment.NewLine
            + "쓰지 않는 메모를 삭제한 뒤 다시 시도해 주세요.",
            "메모 개수 제한",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
        return true;
    }

    private void CloseWindowFor(Note note)
    {
        if (_windows.Remove(note.Id, out NoteWindow? window)) TryClose(window);
    }

    private NoteWindow? OpenWindow(Note note)
    {
        if (_layer == IntPtr.Zero) return null;

        var window = new NoteWindow(note, _layer);
        window.NewNoteRequested += (_, _) => AddNote();
        window.CloseRequested += (_, _) => CloseNote(note);
        window.NoteChanged += (_, _) => ScheduleSave();
        window.Closed += (_, _) =>
        {
            if (_windows.TryGetValue(note.Id, out NoteWindow? current) && ReferenceEquals(current, window))
                _windows.Remove(note.Id);
        };

        _windows[note.Id] = window;
        window.Show();
        return window;
    }

    private void Watchdog_Tick(object? sender, EventArgs e)
    {
        IntPtr layer = DesktopPin.FindDesktopLayer();
        if (layer == IntPtr.Zero) return;   // explorer is still coming back up

        if (layer != _layer)
        {
            _layer = layer;
            _layerBounds = DesktopPin.LayerBounds(layer);
            foreach (NoteWindow window in _windows.Values.ToList()) TryClose(window);
            _windows.Clear();
            foreach (Note note in OnDesktop()) OpenWindow(note);
            return;
        }

        // A monitor was unplugged or the resolution changed. Notes outside the new
        // desktop would be clipped away and unreachable, so place them all again -
        // their stored positions are untouched, so the old layout comes back with
        // the old display.
        var bounds = DesktopPin.LayerBounds(layer);
        if (bounds != _layerBounds)
        {
            _layerBounds = bounds;
            foreach (NoteWindow window in _windows.Values) window.ReapplyBounds();
        }

        foreach (Note note in OnDesktop())
            if (!_windows.TryGetValue(note.Id, out NoteWindow? window) || !window.IsAlive)
            {
                if (window is not null) TryClose(window);
                _windows.Remove(note.Id);
                OpenWindow(note);
            }
    }

    private static void TryClose(NoteWindow window)
    {
        try { window.Close(); }
        catch (InvalidOperationException) { }   // its handle died with explorer
    }

    private void ScheduleSave()
    {
        _saveTimer?.Stop();
        _saveTimer?.Start();
    }

    // ---- tray --------------------------------------------------------------

    private void BuildTray()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("새 메모", null, (_, _) => AddNote());
        Forms.ToolStripItem bin = menu.Items.Add("보관함", null, (_, _) => OpenStorageBin());
        menu.Items.Add("설정", null, (_, _) => OpenSettings());
        menu.Opening += (_, _) => bin.Text = $"보관함 ({_notes.Count(n => n.Archived)})";
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("종료", null, (_, _) => ExitApp());

        _tray = new Forms.NotifyIcon
        {
            Icon = BuildTrayIcon(),
            // Which build is running is otherwise only visible from inside the
            // settings window, and the tray icon is the one part of this app that is
            // always there to point at.
            Text = $"StickyNoteIt v{Updater.CurrentLabel}",
            Visible = true,
            ContextMenuStrip = menu,
        };

        // Left click opens the board; the right button belongs to the menu above.
        _tray.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left) OpenBoard();
        };
    }

    private void OpenBoard()
    {
        if (_boardWindow is not null)
        {
            _boardWindow.Refresh();
            DesktopPin.BringToFront(new WindowInteropHelper(_boardWindow).Handle);
            return;
        }

        var window = new BoardWindow(_notes);
        window.NoteActivated += (_, note) =>
        {
            window.Close();
            if (_windows.TryGetValue(note.Id, out NoteWindow? note_window)) note_window.FocusEditor();
        };
        window.NoteCloseRequested += (_, note) => CloseNote(note);
        // Dropping on the bin is already the user saying "keep this", so it archives
        // straight away rather than asking again.
        window.NoteArchiveRequested += (_, note) => ArchiveNote(note);
        window.BinActivated += (_, _) => OpenStorageBin();
        window.Closed += (_, _) => _boardWindow = null;
        _boardWindow = window;
        window.Show();
    }

    private void OpenStorageBin()
    {
        if (_binWindow is not null)
        {
            _binWindow.Refresh();
            DesktopPin.BringToFront(new WindowInteropHelper(_binWindow).Handle);
            return;
        }

        var window = new StorageBinWindow(_notes);
        window.RestoreRequested += (_, note) => RestoreNote(note);
        window.PurgeRequested += (_, note) => DeleteNote(note);
        window.Closed += (_, _) => _binWindow = null;
        _binWindow = window;
        window.Show();
    }

    private void OpenSettings()
    {
        if (_settingsWindow is not null)
        {
            DesktopPin.BringToFront(new WindowInteropHelper(_settingsWindow).Handle);
            return;
        }

        var window = new SettingsWindow(_settings, _hotKeyHeld);
        window.SettingsChanged += (_, _) =>
        {
            SettingsStore.Save(_settings);
            AutoStart.SetEnabled(_settings.RunAtStartup);
            ApplyHotKey();
            window.ShowHotKeyState(_hotKeyHeld);
        };
        window.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow = window;
        window.Show();
    }

    /// <summary>
    /// Puts the board shortcut into effect. Windows gives a combination to whichever
    /// program asked first, so registering is allowed to fail - the settings window
    /// says so, rather than leaving a shortcut that quietly does nothing.
    /// </summary>
    private void ApplyHotKey()
    {
        if (_hotKey is null) return;

        if (!_settings.BoardHotKeyEnabled)
        {
            _hotKey.Release();
            _hotKeyHeld = false;
            return;
        }

        _hotKeyHeld = _hotKey.Register(HotKeyChoices.Get(_settings.BoardHotKey));
    }

    // ---- updating ----------------------------------------------------------

    /// <summary>
    /// The things worth doing once, a few seconds after startup rather than during
    /// it. The notes are what the user is waiting for, and the network is the one
    /// part of this app that can take seconds to answer or never answer at all.
    /// </summary>
    private void ScheduleStartupChecks()
    {
        _startupTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        _startupTimer.Tick += async (_, _) =>
        {
            _startupTimer!.Stop();
            OfferToSettlePeekClash();
            if (_settings.AutoUpdateCheck) await CheckForUpdate(askedByUser: false);
        };
        _startupTimer.Start();
    }

    /// <summary>
    /// PowerToys' file preview can be set to open on a bare Space whenever the
    /// desktop is in front - and a note being typed into *is* the desktop, as far as
    /// Windows is concerned. The result is a file opening and closing by itself while
    /// the user writes. <see cref="PeekConflict"/> explains why this app cannot
    /// defend against it and can only offer to turn that one option off.
    ///
    /// Asked once. Someone who says no has decided, and being asked again at every
    /// login would be worse than the clash.
    /// </summary>
    private void OfferToSettlePeekClash()
    {
        if (_settings.PeekWarningDismissed || !PeekConflict.IsActive()) return;

        bool agreed = AskInFront(
            "PowerToys의 \"파일 미리 보기\"가 스페이스바로도 열리도록 설정되어 있습니다."
            + Environment.NewLine + Environment.NewLine
            + "이 앱의 메모는 바탕화면 안에 붙어 있어서, 메모에 타이핑하는 동안에도 Windows는"
            + " 바탕화면이 앞에 있다고 봅니다. 그래서 메모에 스페이스를 칠 때마다 바탕화면에서"
            + " 선택된 파일의 미리보기가 열립니다."
            + Environment.NewLine + Environment.NewLine
            + "PowerToys에서 그 \"스페이스바\" 옵션만 꺼 드릴까요?"
            + " Ctrl+Space 단축키는 그대로 두므로 탐색기에서 쓰시던 미리보기는 그대로 남습니다.",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question) == MessageBoxResult.Yes;

        if (!agreed)
        {
            _settings.PeekWarningDismissed = true;
            SettingsStore.Save(_settings);
            return;
        }

        if (PeekConflict.Disable())
        {
            AskInFront(
                "껐습니다. 바로 반영되지 않으면 PowerToys를 다시 시작해 주세요.",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        // Nothing was changed, so saying so and not asking again is all that is left -
        // the setting is PowerToys' to fix, and its own window is where to do it.
        AskInFront(
            "설정을 바꾸지 못했습니다."
            + Environment.NewLine
            + "PowerToys 설정 → 파일 미리 보기 → 활성화 방법에서 \"스페이스바\"를 꺼 주세요.",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);

        _settings.PeekWarningDismissed = true;
        SettingsStore.Save(_settings);
    }

    /// <summary>
    /// Looks in the release folder and, if the user says so, replaces this build with
    /// what it finds. Returns a line for the settings window to show; empty when
    /// there is nothing worth saying, which is what an unattended check wants.
    ///
    /// Downloading and restarting is never done without asking. "Update itself" and
    /// "close itself while a sentence is half typed" are different things, and only
    /// the person at the keyboard knows whether now is a good time.
    /// </summary>
    internal async Task<string> CheckForUpdate(bool askedByUser)
    {
        if (_checkingUpdate) return "";
        _checkingUpdate = true;

        try
        {
            UpdateLookup lookup = await Updater.LookUpAsync();

            switch (lookup.State)
            {
                case UpdateState.UpToDate:
                    return askedByUser ? $"최신 버전입니다 ({Updater.CurrentLabel})." : "";

                case UpdateState.Unreachable:
                    return askedByUser ? "업데이트 폴더에 연결하지 못했습니다." : "";

                case UpdateState.ReadOnlyFolder:
                    return askedByUser
                        ? "프로그램 폴더에 쓸 수 없어 자동 업데이트를 할 수 없습니다."
                        : "";
            }

            Release release = lookup.Release!;
            if (AskInFront(
                    $"새 버전 {release.Label}이(가) 있습니다. (지금은 {Updater.CurrentLabel})"
                    + Environment.NewLine
                    + "지금 내려받아 설치할까요? 설치가 끝나면 프로그램이 다시 시작됩니다."
                    + Environment.NewLine + Environment.NewLine
                    + "메모는 그대로 남습니다.",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question) != MessageBoxResult.Yes)
            {
                return $"새 버전 {release.Label}이(가) 있습니다.";
            }

            byte[] zip = await Updater.DownloadAsync(release);
            NoteStore.Save(_notes);           // the swap script restarts us; save first
            Updater.Apply(zip);
            ExitApp();
            return "";
        }
        catch (UpdateFailed ex)
        {
            AskInFront(ex.Message, MessageBoxButton.OK, MessageBoxImage.Warning);
            return ex.Message;
        }
        finally
        {
            _checkingUpdate = false;
        }
    }

    /// <summary>
    /// A question the user will actually see. This app's windows live inside
    /// explorer's desktop, so the process is rarely the foreground one and a plain
    /// message box can open *behind* whatever the user is working in - the trap the
    /// board and the bin fell into until 1.1. The startup check is the worst case:
    /// nobody is looking at this app when it asks.
    ///
    /// So the box is given a top-most owner, which carries it to the front. The owner
    /// is one pixel at the middle of the screen because a message box centres itself
    /// on its owner, and an owner parked off-screen would take the box with it.
    /// </summary>
    private static MessageBoxResult AskInFront(string text, MessageBoxButton buttons, MessageBoxImage icon)
    {
        var owner = new Window
        {
            Width = 1,
            Height = 1,
            Left = SystemParameters.PrimaryScreenWidth / 2,
            Top = SystemParameters.PrimaryScreenHeight / 2,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            ShowActivated = false,
            Topmost = true,
        };

        owner.Show();
        try
        {
            DesktopPin.BringToFront(new WindowInteropHelper(owner).Handle);
            return MessageBox.Show(owner, text, "StickyNoteIt 업데이트", buttons, icon);
        }
        finally
        {
            owner.Close();
        }
    }

    /// <summary>
    /// The app icon, at the size the notification area asked for. The .ico carries
    /// a frame per size and <see cref="Icon(Stream, Size)"/> picks the nearest one;
    /// handing over the 256 and letting Windows shrink it leaves the mascot a smudge.
    /// </summary>
    private static Icon BuildTrayIcon()
    {
        var at = new Uri("pack://application:,,,/assets/app.ico");
        using var stream = GetResourceStream(at)!.Stream;
        return new Icon(stream, Forms.SystemInformation.SmallIconSize);
    }

    private void ExitApp()
    {
        _watchdog?.Stop();
        _startupTimer?.Stop();
        _hotKey?.Dispose();
        NoteStore.Save(_notes);
        if (_tray is not null)
        {
            _tray.Visible = false;
            _tray.Dispose();
        }
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}
