using System.Windows;

namespace StickyNoteIt;

internal enum CloseNoteChoice { Cancel, Delete, Archive }

/// <summary>
/// Asked before a note with text is closed. MessageBox only offers fixed button
/// sets, and this needs a third way out - archive - so it is its own window.
/// </summary>
public partial class CloseNoteDialog : Window
{
    private CloseNoteChoice _choice = CloseNoteChoice.Cancel;

    private CloseNoteDialog(Note note)
    {
        InitializeComponent();

        NoteColor color = NotePalette.Get(note.Color);
        PreviewBox.Background = NotePalette.Brush(color.Body);
        PreviewBox.BorderBrush = NotePalette.Brush(color.Edge);

        string text = note.Text.Trim();
        PreviewText.Text = text.Length > 200 ? text[..200] + "…" : text;
    }

    /// <summary>Shows the dialog and returns what the user picked.</summary>
    internal static CloseNoteChoice Ask(Note note)
    {
        var dialog = new CloseNoteDialog(note);
        dialog.Loaded += (_, _) => dialog.Activate();
        dialog.ShowDialog();
        return dialog._choice;
    }

    private void Delete_Click(object sender, RoutedEventArgs e) => Finish(CloseNoteChoice.Delete);

    private void Archive_Click(object sender, RoutedEventArgs e) => Finish(CloseNoteChoice.Archive);

    private void Cancel_Click(object sender, RoutedEventArgs e) => Finish(CloseNoteChoice.Cancel);

    private void Finish(CloseNoteChoice choice)
    {
        _choice = choice;
        Close();
    }
}
