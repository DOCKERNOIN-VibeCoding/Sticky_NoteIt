using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace StickyNoteIt;

/// <param name="Modifiers">MOD_* flags in the form RegisterHotKey wants them.</param>
/// <param name="Key">Virtual-key code.</param>
internal sealed record HotKeyChoice(string Id, string Name, uint Modifiers, uint Key);

/// <summary>
/// The shortcuts on offer for opening the board.
///
/// A short list rather than a key-capture box on purpose. Capturing any
/// combination brings along validation, conflict reporting and a way to display
/// what was captured, and all it buys is a combination nobody asked for. What the
/// setting has to provide is a way *out* of a clash, and five choices provide it.
///
/// What is deliberately absent: Ctrl+Shift chords, which browsers and editors take
/// for new private windows and the like; bare Win chords, which the shell keeps a
/// growing number of for itself; and anything using Space, which sits too close to
/// the Korean IME's own keys.
/// </summary>
internal static class HotKeyChoices
{
    private const uint Alt = 0x0001, Control = 0x0002, Shift = 0x0004, Windows = 0x0008;

    internal const string DefaultId = "ctrl-alt-n";

    internal static readonly IReadOnlyList<HotKeyChoice> All = new[]
    {
        new HotKeyChoice("ctrl-alt-n", "Ctrl + Alt + N", Control | Alt, 'N'),
        new HotKeyChoice("ctrl-alt-b", "Ctrl + Alt + B", Control | Alt, 'B'),
        new HotKeyChoice("ctrl-alt-m", "Ctrl + Alt + M", Control | Alt, 'M'),
        new HotKeyChoice("alt-shift-n", "Alt + Shift + N", Alt | Shift, 'N'),
        new HotKeyChoice("win-alt-n", "Win + Alt + N", Windows | Alt, 'N'),
    };

    internal static HotKeyChoice Get(string? id) => All.FirstOrDefault(c => c.Id == id) ?? All[0];

    internal static int IndexOf(string? id)
    {
        int at = All.ToList().FindIndex(c => c.Id == id);
        return at < 0 ? 0 : at;
    }
}

/// <summary>
/// One system-wide shortcut, so the board can be opened from inside a full-screen
/// program - and without hunting for a tray icon that Windows may have tucked away
/// in the hidden-icons overflow.
///
/// Registration is allowed to fail. Windows gives a combination to whichever
/// program asked for it first, so another program may already hold it; the caller
/// reports that rather than leaving a shortcut that silently does nothing.
/// </summary>
internal sealed class HotKey : IDisposable
{
    private const int WM_HOTKEY = 0x0312;
    private const int HotKeyId = 0xB0A2;

    /// <summary>Without this, holding the keys down opens the board over and over.</summary>
    private const uint MOD_NOREPEAT = 0x4000;

    /// <summary>Parent for a window that exists only as an address for messages.</summary>
    private static readonly IntPtr HWND_MESSAGE = new(-3);

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);

    private readonly HwndSource _sink;
    private bool _held;

    /// <summary>The shortcut was pressed.</summary>
    internal event EventHandler? Pressed;

    internal HotKey()
    {
        // WM_HOTKEY has to be delivered somewhere and this app has no main window,
        // so it gets a message-only one: never shown, never in the taskbar.
        _sink = new HwndSource(new HwndSourceParameters("StickyNoteIt.HotKey")
        {
            ParentWindow = HWND_MESSAGE,
            Width = 1,
            Height = 1,
        });
        _sink.AddHook(OnMessage);
    }

    /// <summary>Takes the shortcut, dropping any held before it. False if Windows refused.</summary>
    internal bool Register(HotKeyChoice choice)
    {
        Release();
        _held = RegisterHotKey(_sink.Handle, HotKeyId, choice.Modifiers | MOD_NOREPEAT, choice.Key);
        return _held;
    }

    internal void Release()
    {
        if (!_held) return;
        UnregisterHotKey(_sink.Handle, HotKeyId);
        _held = false;
    }

    private IntPtr OnMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WM_HOTKEY || (int)wParam != HotKeyId) return IntPtr.Zero;

        handled = true;
        Pressed?.Invoke(this, EventArgs.Empty);
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        Release();
        _sink.Dispose();
    }
}
