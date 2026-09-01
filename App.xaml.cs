using System.Drawing;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace StickyNoteIt;

public partial class App : Application
{
    private readonly List<Note> _notes = new();
    private readonly Dictionary<string, NoteWindow> _windows = new();

    private Forms.NotifyIcon? _tray;
    private SettingsWindow? _settingsWindow;
    private Settings _settings = new();
    private DispatcherTimer? _watchdog;
    private DispatcherTimer? _saveTimer;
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

        _layer = DesktopPin.FindDesktopLayer();
        _layerBounds = DesktopPin.LayerBounds(_layer);
        foreach (Note note in _notes) OpenWindow(note);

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
        Note note = NewNoteModel();
        _notes.Add(note);
        OpenWindow(note)?.FocusEditor();
        ScheduleSave();
    }

    private void DeleteNote(Note note)
    {
        _notes.RemoveAll(n => n.Id == note.Id);
        if (_windows.Remove(note.Id, out NoteWindow? window)) TryClose(window);
        NoteStore.Save(_notes);
    }

    private NoteWindow? OpenWindow(Note note)
    {
        if (_layer == IntPtr.Zero) return null;

        var window = new NoteWindow(note, _layer);
        window.NewNoteRequested += (_, _) => AddNote();
        window.DeleteRequested += (_, _) => DeleteNote(note);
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
            foreach (Note note in _notes) OpenWindow(note);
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

        foreach (Note note in _notes)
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
        menu.Items.Add("설정", null, (_, _) => OpenSettings());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("종료", null, (_, _) => ExitApp());

        _tray = new Forms.NotifyIcon
        {
            Icon = BuildTrayIcon(),
            Text = "StickyNoteIt",
            Visible = true,
            ContextMenuStrip = menu,
        };
    }

    private void OpenSettings()
    {
        if (_settingsWindow is not null)
        {
            DesktopPin.BringToFront(new WindowInteropHelper(_settingsWindow).Handle);
            return;
        }

        var window = new SettingsWindow(_settings);
        window.SettingsChanged += (_, _) =>
        {
            SettingsStore.Save(_settings);
            AutoStart.SetEnabled(_settings.RunAtStartup);
        };
        window.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow = window;
        window.Show();
    }

    private static Icon BuildTrayIcon()
    {
        using var bitmap = new Bitmap(32, 32);
        using (Graphics g = Graphics.FromImage(bitmap))
        {
            g.Clear(Color.Transparent);
            using var body = new SolidBrush(Color.FromArgb(247, 227, 107));
            using var edge = new Pen(Color.FromArgb(150, 130, 40));
            using var rule = new Pen(Color.FromArgb(120, 105, 35));
            g.FillRectangle(body, 3, 4, 26, 25);
            g.DrawRectangle(edge, 3, 4, 26, 25);
            g.DrawLine(rule, 8, 13, 24, 13);
            g.DrawLine(rule, 8, 18, 24, 18);
            g.DrawLine(rule, 8, 23, 19, 23);
        }
        return Icon.FromHandle(bitmap.GetHicon());
    }

    private void ExitApp()
    {
        _watchdog?.Stop();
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
