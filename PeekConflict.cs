using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace StickyNoteIt;

/// <summary>
/// One known clash with PowerToys, and the offer to settle it.
///
/// PowerToys' "파일 미리 보기" (Peek) has an option to open on a bare **Space**, and
/// that option is worded "when File Explorer or the desktop has focus". A note is a
/// child of the desktop's icon layer, so the desktop is the foreground window the
/// whole time the user is typing into one - there is no arrangement of this app that
/// changes that, it is the same fact that makes the notes survive Win+D.
///
/// So every space typed into a note reads, to PowerToys, as "preview the file
/// selected on the desktop". The preview opens; the next Enter opens that file in its
/// real application; the next space closes it again. What the user sees is a file
/// opening and closing by itself while they write.
///
/// This is not something the app can defend against - Peek acts on a global keyboard
/// hook, before focus is consulted at all. What it can do is recognise the setting
/// and offer to turn that one option off, leaving Peek and its Ctrl+Space shortcut
/// alone. Nothing here is done without asking: it is another program's configuration.
/// </summary>
internal static class PeekConflict
{
    private static string Folder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Microsoft", "PowerToys");

    /// <summary>Which PowerToys modules are switched on.</summary>
    private static string ModuleFile => Path.Combine(Folder, "settings.json");

    /// <summary>Peek's own options.</summary>
    private static string PeekFile => Path.Combine(Folder, "Peek", "settings.json");

    private const string SpaceOption = "EnableSpaceToActivate";

    /// <summary>
    /// True only when Peek is switched on *and* set to open on a bare Space. Either
    /// one alone is harmless, so both are checked - there is no reason to bother
    /// someone who has already turned the module off.
    /// </summary>
    internal static bool IsActive() => ModuleEnabled() == true && SpaceActivation() == true;

    private static bool? ModuleEnabled() => ReadFlag(ModuleFile, root => root["enabled"]?["Peek"]);

    private static bool? SpaceActivation() =>
        ReadFlag(PeekFile, root => root["properties"]?[SpaceOption]?["value"]);

    private static bool? ReadFlag(string file, Func<JsonNode, JsonNode?> pick)
    {
        try
        {
            if (!File.Exists(file)) return null;
            if (JsonNode.Parse(File.ReadAllText(file)) is not JsonNode root) return null;
            return pick(root) is JsonValue value && value.TryGetValue(out bool flag) ? flag : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Turns off just the Space option, leaving every other Peek setting as it was.
    /// The file is re-serialised from the tree it was parsed into, so options this
    /// app has never heard of survive, and it is replaced in one move so a failure
    /// half way cannot leave PowerToys with a truncated file.
    /// </summary>
    internal static bool Disable()
    {
        try
        {
            if (JsonNode.Parse(File.ReadAllText(PeekFile)) is not JsonNode root) return false;
            if (root["properties"]?[SpaceOption] is not JsonObject option) return false;

            option["value"] = false;

            string temp = PeekFile + ".stickynoteit-tmp";
            File.WriteAllText(temp, root.ToJsonString());
            File.Move(temp, PeekFile, overwrite: true);
            return SpaceActivation() == false;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
