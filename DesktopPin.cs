using System.Runtime.InteropServices;

namespace StickyNoteIt;

/// <summary>
/// Pins a window into the desktop's icon layer (SHELLDLL_DefView).
///
/// Why this layer: "show desktop" (Win+D) hides or minimises every ordinary
/// top-level window, including borderless ones. A window parented into the
/// desktop's own icon view is part of the desktop, so show-desktop leaves it
/// alone - and unlike the Progman layer, it still paints and takes keyboard
/// input. The catch is that the layer belongs to explorer.exe: when explorer
/// restarts, the layer and every window inside it is destroyed, so the caller
/// must watch <see cref="FindDesktopLayer"/> and re-pin.
/// </summary>
internal static class DesktopPin
{
    private const int GWL_STYLE = -16;
    private const int WS_CHILD = 0x40000000;
    private const int WS_POPUP = unchecked((int)0x80000000);
    private static readonly IntPtr HWND_TOP = IntPtr.Zero;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? cls, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? cls, string? title);
    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr param);
    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr param);
    [DllImport("user32.dll")] private static extern IntPtr SetParent(IntPtr child, IntPtr parent);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint from, uint to, bool attach);
    [DllImport("user32.dll")] private static extern IntPtr SetFocus(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr SetActiveWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern uint GetDpiForSystem();

    /// <summary>Screen scale factor, e.g. 1.75 for a 175% display.</summary>
    internal static double SystemScale() => GetDpiForSystem() / 96.0;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct POINT { public int X, Y; }

    /// <summary>The desktop icon layer, or IntPtr.Zero if the shell is between restarts.</summary>
    internal static IntPtr FindDesktopLayer()
    {
        // Normally SHELLDLL_DefView sits under Progman...
        IntPtr progman = FindWindow("Progman", null);
        IntPtr defView = FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
        if (defView != IntPtr.Zero) return defView;

        // ...but once a wallpaper transition has run, the shell moves it under a WorkerW.
        IntPtr found = IntPtr.Zero;
        EnumWindows((hwnd, _) =>
        {
            IntPtr child = FindWindowEx(hwnd, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (child == IntPtr.Zero) return true;
            found = child;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    internal static bool IsAlive(IntPtr hwnd) => hwnd != IntPtr.Zero && IsWindow(hwnd);

    /// <summary>Moves the window into the desktop layer. Returns false if the layer is gone.</summary>
    internal static bool Pin(IntPtr hwnd, IntPtr layer)
    {
        if (!IsAlive(layer) || !IsAlive(hwnd)) return false;

        int style = GetWindowLong(hwnd, GWL_STYLE);
        SetWindowLong(hwnd, GWL_STYLE, (style & ~WS_POPUP) | WS_CHILD);
        SetParent(hwnd, layer);
        BringWindowToTop(hwnd);
        return true;
    }

    /// <summary>
    /// Places a pinned window using screen coordinates, kept inside the desktop layer.
    /// </summary>
    internal static void SetBounds(IntPtr hwnd, IntPtr layer, int screenX, int screenY, int width, int height)
    {
        if (!IsAlive(hwnd)) return;
        (screenX, screenY, width, height) = ClampToLayer(layer, screenX, screenY, width, height);
        (int ox, int oy) = LayerOrigin(layer);
        SetWindowPos(hwnd, HWND_TOP, screenX - ox, screenY - oy, width, height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }

    /// <summary>Screen rectangle of the desktop layer itself.</summary>
    internal static (int X, int Y, int Width, int Height) LayerBounds(IntPtr layer)
    {
        if (IsAlive(layer) && GetWindowRect(layer, out RECT r))
            return (r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        return (0, 0, 0, 0);
    }

    /// <summary>
    /// Holds a note inside the desktop layer.
    ///
    /// The layer is a window and a note is its child, so anything outside it is
    /// clipped away - a note left at coordinates from a wider desktop (a second
    /// monitor that has since been unplugged) is not merely off to one side, it is
    /// invisible and impossible to grab, resize or close.
    ///
    /// Clamping happens when a note is *placed*, never when it is saved, so the
    /// stored position survives: plug the wide desktop back in and the note returns
    /// to where it was left.
    /// </summary>
    internal static (int X, int Y, int Width, int Height) ClampToLayer(
        IntPtr layer, int x, int y, int width, int height)
    {
        (int lx, int ly, int lw, int lh) = LayerBounds(layer);
        if (lw <= 0 || lh <= 0) return (x, y, width, height);

        const int margin = 8;
        width = Math.Min(width, Math.Max(80, lw - margin * 2));
        height = Math.Min(height, Math.Max(60, lh - margin * 2));

        int minX = lx + margin;
        int minY = ly + margin;
        int maxX = Math.Max(minX, lx + lw - width - margin);
        int maxY = Math.Max(minY, ly + lh - height - margin);

        return (Math.Clamp(x, minX, maxX), Math.Clamp(y, minY, maxY), width, height);
    }

    /// <summary>Screen rectangle of a pinned window.</summary>
    internal static (int X, int Y, int Width, int Height) GetBounds(IntPtr hwnd)
    {
        if (IsAlive(hwnd) && GetWindowRect(hwnd, out RECT r))
            return (r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        return (0, 0, 0, 0);
    }

    private static (int X, int Y) LayerOrigin(IntPtr layer)
    {
        if (IsAlive(layer) && GetWindowRect(layer, out RECT r)) return (r.Left, r.Top);
        return (0, 0);
    }

    internal static POINT CursorPosition()
    {
        GetCursorPos(out POINT p);
        return p;
    }

    /// <summary>
    /// Hands keyboard focus to a pinned window. A child of explorer's desktop is not
    /// the foreground window, so focus has to be taken through explorer's input queue.
    /// </summary>
    internal static void ForceFocus(IntPtr hwnd)
    {
        if (!IsAlive(hwnd)) return;

        uint foreignThread = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        uint ownThread = GetCurrentThreadId();
        bool attached = foreignThread != ownThread && AttachThreadInput(foreignThread, ownThread, true);
        SetActiveWindow(hwnd);
        SetFocus(hwnd);
        if (attached) AttachThreadInput(foreignThread, ownThread, false);
    }

    /// <summary>
    /// Raises an ordinary top-level window of this app to the front. The app's own
    /// windows live inside the desktop, so this process is rarely the foreground
    /// one and a plain Activate() can leave the window buried.
    /// </summary>
    internal static void BringToFront(IntPtr hwnd)
    {
        if (!IsAlive(hwnd)) return;

        uint foreignThread = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        uint ownThread = GetCurrentThreadId();
        bool attached = foreignThread != ownThread && AttachThreadInput(foreignThread, ownThread, true);
        BringWindowToTop(hwnd);
        SetForegroundWindow(hwnd);
        SetActiveWindow(hwnd);
        SetFocus(hwnd);
        if (attached) AttachThreadInput(foreignThread, ownThread, false);
    }
}
