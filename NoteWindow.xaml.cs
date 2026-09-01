using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace StickyNoteIt;

public partial class NoteWindow : Window
{
    private readonly Note _note;
    private IntPtr _layer;
    private IntPtr _handle;

    private bool _dragging;
    private bool _resizing;
    private DesktopPin.POINT _grabCursor;
    private (int X, int Y, int Width, int Height) _grabBounds;
    private bool _loadingText;

    private readonly int _minWidth;
    private readonly int _minHeight;

    public event EventHandler? NewNoteRequested;
    public event EventHandler? DeleteRequested;
    public event EventHandler? NoteChanged;

    public Note Note => _note;

    public NoteWindow(Note note, IntPtr layer)
    {
        InitializeComponent();
        _note = note;
        _layer = layer;

        double scale = DesktopPin.SystemScale();
        _minWidth = (int)(170 * scale);
        _minHeight = (int)(120 * scale);

        _loadingText = true;
        Editor.Text = note.Text;
        _loadingText = false;

        ApplyColor();
        Header.ContextMenu = BuildColorMenu();

        // A window living inside explorer's desktop is never the foreground window,
        // so every click has to hand keyboard focus over explicitly.
        PreviewMouseDown += (_, _) => DesktopPin.ForceFocus(_handle);
    }

    // ---- colour ------------------------------------------------------------

    private void ApplyColor()
    {
        NoteColor color = NotePalette.Get(_note.Color);
        Background = NotePalette.Brush(color.Body);
        Header.Background = NotePalette.Brush(color.Header);
        Edge.BorderBrush = NotePalette.Brush(color.Edge);
        GripLines.Stroke = NotePalette.Brush(color.Edge);
    }

    private ContextMenu BuildColorMenu()
    {
        var menu = new ContextMenu();
        foreach (NoteColor color in NotePalette.Colors)
        {
            NoteColor choice = color;
            var item = new MenuItem
            {
                Header = choice.Name,
                IsChecked = choice.Id == _note.Color,
                Icon = new Border
                {
                    Width = 14,
                    Height = 14,
                    CornerRadius = new CornerRadius(2),
                    Background = NotePalette.Brush(choice.Body),
                    BorderBrush = NotePalette.Brush(choice.Edge),
                    BorderThickness = new Thickness(1),
                },
            };
            item.Click += (_, _) => ChangeColor(choice.Id);
            menu.Items.Add(item);
        }
        return menu;
    }

    private void ChangeColor(string id)
    {
        if (_note.Color == id) return;
        _note.Color = id;
        _note.UpdatedAt = DateTime.UtcNow;
        ApplyColor();
        Header.ContextMenu = BuildColorMenu();   // rebuild so the tick follows the choice
        NoteChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>False once explorer has torn the desktop layer down.</summary>
    public bool IsAlive => DesktopPin.IsAlive(_handle);

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _handle = new WindowInteropHelper(this).Handle;
        DesktopPin.Pin(_handle, _layer);
        DesktopPin.SetBounds(_handle, _layer, _note.X, _note.Y, _note.Width, _note.Height);
    }

    /// <summary>
    /// Re-places the window from its stored position. Called when the desktop
    /// resizes, so a note that would now fall outside is pulled back into view.
    /// </summary>
    public void ReapplyBounds() =>
        DesktopPin.SetBounds(_handle, _layer, _note.X, _note.Y, _note.Width, _note.Height);

    public void FocusEditor()
    {
        DesktopPin.ForceFocus(_handle);
        Editor.Focus();
        Editor.CaretIndex = Editor.Text.Length;
    }

    private void Editor_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (_loadingText) return;
        _note.Text = Editor.Text;
        _note.UpdatedAt = DateTime.UtcNow;
        NoteChanged?.Invoke(this, EventArgs.Empty);
    }

    private void NewButton_Click(object sender, RoutedEventArgs e) => NewNoteRequested?.Invoke(this, EventArgs.Empty);

    private void DeleteButton_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_note.Text))
        {
            var answer = MessageBox.Show(
                "이 메모를 삭제할까요? 되돌릴 수 없습니다.",
                "메모 삭제",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Warning);
            if (answer != MessageBoxResult.OK) return;
        }
        DeleteRequested?.Invoke(this, EventArgs.Empty);
    }

    // ---- dragging by the title bar ----------------------------------------
    // The note is a child of explorer's desktop, so WPF's DragMove does not
    // apply; the move is done in raw screen pixels instead.

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragging = true;
        _grabCursor = DesktopPin.CursorPosition();
        _grabBounds = DesktopPin.GetBounds(_handle);
        Header.CaptureMouse();
    }

    private void Header_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragging) return;
        var cursor = DesktopPin.CursorPosition();
        DesktopPin.SetBounds(
            _handle, _layer,
            _grabBounds.X + (cursor.X - _grabCursor.X),
            _grabBounds.Y + (cursor.Y - _grabCursor.Y),
            _grabBounds.Width, _grabBounds.Height);
    }

    private void Header_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        Header.ReleaseMouseCapture();
        StoreGeometry();
    }

    // ---- resizing by the corner grip --------------------------------------

    private void Grip_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _resizing = true;
        _grabCursor = DesktopPin.CursorPosition();
        _grabBounds = DesktopPin.GetBounds(_handle);
        Grip.CaptureMouse();
        e.Handled = true;
    }

    private void Grip_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_resizing) return;
        var cursor = DesktopPin.CursorPosition();
        DesktopPin.SetBounds(
            _handle, _layer,
            _grabBounds.X, _grabBounds.Y,
            Math.Max(_minWidth, _grabBounds.Width + (cursor.X - _grabCursor.X)),
            Math.Max(_minHeight, _grabBounds.Height + (cursor.Y - _grabCursor.Y)));
    }

    private void Grip_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_resizing) return;
        _resizing = false;
        Grip.ReleaseMouseCapture();
        StoreGeometry();
    }

    private void StoreGeometry()
    {
        var bounds = DesktopPin.GetBounds(_handle);
        if (bounds.Width == 0) return;
        (_note.X, _note.Y, _note.Width, _note.Height) = bounds;
        NoteChanged?.Invoke(this, EventArgs.Empty);
    }
}
