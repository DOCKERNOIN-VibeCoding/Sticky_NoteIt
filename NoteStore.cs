using System.IO;
using System.Text.Json;

namespace StickyNoteIt;

/// <summary>Loads and saves the notes file in %APPDATA%\StickyNoteIt.</summary>
internal static class NoteStore
{
    private static readonly string Folder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StickyNoteIt");

    private static readonly string FilePath = Path.Combine(Folder, "notes.json");

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    internal static List<Note> Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new List<Note>();
            return JsonSerializer.Deserialize<List<Note>>(File.ReadAllText(FilePath)) ?? new List<Note>();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // A corrupt or unreadable file must not cost the user the app; keep the
            // bad copy aside so nothing is silently thrown away.
            TryBackupBadFile();
            return new List<Note>();
        }
    }

    internal static void Save(IEnumerable<Note> notes)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            string temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(notes, Options));
            File.Move(temp, FilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // nothing useful to do here - the next save will try again
        }
    }

    private static void TryBackupBadFile()
    {
        try
        {
            if (File.Exists(FilePath))
                File.Move(FilePath, FilePath + ".corrupt-" + DateTime.Now.ToString("yyyyMMddHHmmss"), overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
