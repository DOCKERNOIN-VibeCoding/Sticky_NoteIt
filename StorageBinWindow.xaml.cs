using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace StickyNoteIt;

/// <summary>
/// The storage bin: every archived note, with a way back to the desktop and a way
/// out for good. It reads the app's live note list and asks the app to act, so the
/// app stays the one place that owns notes and windows.
/// </summary>
public partial class StorageBinWindow : Window
{
    private readonly IReadOnlyList<Note> _notes;

    /// <summary>Put the note back on the desktop.</summary>
    public event EventHandler<Note>? RestoreRequested;

    /// <summary>Throw the note away for good.</summary>
    public event EventHandler<Note>? PurgeRequested;

    internal StorageBinWindow(IReadOnlyList<Note> notes)
    {
        InitializeComponent();
        _notes = notes;
        Refresh();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        // the app's note windows live inside explorer's desktop, so this process is
        // rarely the foreground one - push the bin to the front explicitly
        DesktopPin.BringToFront(new WindowInteropHelper(this).Handle);
    }

    /// <summary>Rebuilds the list from the note collection.</summary>
    public void Refresh()
    {
        List<Row> rows = _notes
            .Where(n => n.Archived)
            .OrderByDescending(n => n.ArchivedAt ?? n.UpdatedAt)
            .Select(Row.From)
            .ToList();

        ItemList.ItemsSource = rows;
        CountText.Text = $"보관함 · {rows.Count}개";
        EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ListScroller.Visibility = rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Restore_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is not Note note) return;
        RestoreRequested?.Invoke(this, note);
        Refresh();
    }

    private void Purge_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is not Note note) return;

        var answer = MessageBox.Show(
            this,
            "이 메모를 영구히 삭제할까요? 되돌릴 수 없습니다.",
            "영구 삭제",
            MessageBoxButton.OKCancel,
            MessageBoxImage.Warning);
        if (answer != MessageBoxResult.OK) return;

        PurgeRequested?.Invoke(this, note);
        Refresh();
    }

    /// <summary>
    /// One row of the list. Public because the XAML template binds to it, and WPF
    /// bindings reflect only over accessible members.
    /// </summary>
    public sealed class Row
    {
        public required Note Note { get; init; }
        public required string Preview { get; init; }
        public required string ArchivedText { get; init; }
        public required Brush Body { get; init; }
        public required Brush Edge { get; init; }

        public static Row From(Note note)
        {
            NoteColor color = NotePalette.Get(note.Color);
            string text = note.Text.Trim().ReplaceLineEndings(" ");
            DateTime when = (note.ArchivedAt ?? note.UpdatedAt).ToLocalTime();

            return new Row
            {
                Note = note,
                Preview = text.Length > 120 ? text[..120] + "…" : (text.Length == 0 ? "(빈 메모)" : text),
                ArchivedText = "보관 " + when.ToString("yyyy-MM-dd HH:mm"),
                Body = NotePalette.Brush(color.Body),
                Edge = NotePalette.Brush(color.Edge),
            };
        }
    }
}
