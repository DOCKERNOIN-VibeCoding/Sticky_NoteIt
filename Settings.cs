using System.IO;
using System.Text.Json;

namespace StickyNoteIt;

public sealed class Settings
{
    public bool RunAtStartup { get; set; }

    /// <summary>Palette id applied to newly created notes.</summary>
    public string DefaultNoteColor { get; set; } = NotePalette.DefaultId;

    /// <summary>Whether the system-wide shortcut that opens the board is taken.</summary>
    public bool BoardHotKeyEnabled { get; set; } = true;

    /// <summary>Which shortcut, by <see cref="HotKeyChoices"/> id.</summary>
    public string BoardHotKey { get; set; } = HotKeyChoices.DefaultId;

    /// <summary>Whether to look in the release folder for a newer build at startup.</summary>
    public bool AutoUpdateCheck { get; set; } = true;

    /// <summary>
    /// Set once the user has been told about PowerToys' Space-to-preview option and
    /// declined to change it. Their answer is kept so the app asks once, not at every
    /// login. See <see cref="PeekConflict"/>.
    /// </summary>
    public bool PeekWarningDismissed { get; set; }
}

internal static class SettingsStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    private static string FilePath => Storage.SettingsFile;

    internal static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? FirstRun();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }

        return FirstRun();
    }

    /// <summary>
    /// With no settings file yet, adopt whatever the Run key already says so an
    /// upgrade does not silently flip the user's earlier choice.
    /// </summary>
    private static Settings FirstRun() => new() { RunAtStartup = AutoStart.IsEnabled };

    internal static void Save(Settings settings)
    {
        try
        {
            Directory.CreateDirectory(Storage.BaseFolder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(settings, Options));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
