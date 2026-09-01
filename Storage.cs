using System.IO;

namespace StickyNoteIt;

/// <summary>
/// Decides where the app keeps its data. StickyNoteIt is portable: everything
/// lives beside the executable, so the whole folder can be copied to a USB stick
/// or a synced folder and carry its data along.
///
///     StickyNoteIt.exe
///     settings.json          app settings
///     memo\notes.json        the notes themselves
///
/// If the app folder turns out to be read-only (dropped into Program Files, say)
/// it falls back to %APPDATA% rather than silently losing every edit.
/// </summary>
internal static class Storage
{
    private const string MemoFolderName = "memo";

    private static string? _baseFolder;

    internal static string BaseFolder => _baseFolder ??= Resolve();

    /// <summary>Where notes.json lives.</summary>
    internal static string MemoFolder => Path.Combine(BaseFolder, MemoFolderName);

    internal static string NotesFile => Path.Combine(MemoFolder, "notes.json");

    internal static string SettingsFile => Path.Combine(BaseFolder, "settings.json");

    /// <summary>True when data sits beside the executable, as a portable app should.</summary>
    internal static bool IsPortable => string.Equals(
        Path.TrimEndingDirectorySeparator(BaseFolder),
        Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory),
        StringComparison.OrdinalIgnoreCase);

    internal static void EnsureMemoFolder()
    {
        try { Directory.CreateDirectory(MemoFolder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static string Resolve()
    {
        string appFolder = AppContext.BaseDirectory;
        string folder = IsWritable(appFolder)
            ? appFolder
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StickyNoteIt");

        try { Directory.CreateDirectory(Path.Combine(folder, MemoFolderName)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

        MigrateNotes(folder);
        return folder;
    }

    private static bool IsWritable(string folder)
    {
        try
        {
            string probe = Path.Combine(folder, ".write-probe-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Bring notes forward from where older builds kept them: first a loose
    /// notes.json beside the exe, otherwise the old %APPDATA% copy. The source is
    /// parked under a .migrated name so nothing is destroyed and nothing is reused.
    /// </summary>
    private static void MigrateNotes(string folder)
    {
        string target = Path.Combine(folder, MemoFolderName, "notes.json");

        try
        {
            if (File.Exists(target)) return;

            string besideExe = Path.Combine(folder, "notes.json");
            if (File.Exists(besideExe))
            {
                File.Move(besideExe, target);
                return;
            }

            string roaming = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "StickyNoteIt", "notes.json");
            if (!File.Exists(roaming)) return;

            File.Copy(roaming, target);
            File.Move(roaming, roaming + ".migrated", overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
