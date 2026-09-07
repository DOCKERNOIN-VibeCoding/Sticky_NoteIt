using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace StickyNoteIt;

/// <summary>One build sitting in the release folder.</summary>
/// <param name="Label">The version as the file name spells it, e.g. "1.2".</param>
internal sealed record Release(Version Version, string Label, string FileId, string FileName);

internal enum UpdateState
{
    /// <summary>Nothing in the folder is newer than what is running.</summary>
    UpToDate,

    /// <summary>A newer build is there, in <see cref="UpdateLookup.Release"/>.</summary>
    Available,

    /// <summary>The folder could not be read: no network, or Google changed the page.</summary>
    Unreachable,

    /// <summary>The app cannot replace itself because its own folder is read-only.</summary>
    ReadOnlyFolder,
}

internal sealed record UpdateLookup(UpdateState State, Release? Release);

/// <summary>
/// Self-update from a public Google Drive folder.
///
/// Releasing is a person dropping a zip in a folder, so this reads the folder the
/// way a person would: it takes the *file names*, and a name of the form
/// <c>Sticky_NoteIt_v1.2.zip</c> is a build claiming to be version 1.2. Nothing else
/// has to be kept in step - no manifest to update, no id to register, no second
/// place to forget.
///
/// Drive has no public listing API without a key, so the folder is read through
/// <c>embeddedfolderview</c>, the page Drive serves for embedding a public folder in
/// a web page. That is scraping, and scraping stops working when Google changes the
/// page. Two things keep that from becoming a silent failure: the reader is
/// deliberately loose - it pairs any <c>...v&lt;version&gt;.zip</c> name with the
/// nearest file id before it, which holds on both pages Drive serves - and the
/// settings window has a button that says out loud what happened.
/// </summary>
internal static class Updater
{
    /// <summary>The Drive folder new builds are dropped into. Must stay link-readable.</summary>
    private const string FolderId = "1T506MKk8PviQ-cSH5BZIQcJsD7nytdH8";

    /// <summary>
    /// Where the folder is read from. The embed page is small and regular; the
    /// ordinary folder page is the fallback for the day the embed one stops working,
    /// and the same reader handles both.
    /// </summary>
    private static readonly string[] ListingUrls =
    {
        $"https://drive.google.com/embeddedfolderview?id={FolderId}#list",
        $"https://drive.google.com/drive/folders/{FolderId}",
    };

    /// <summary>A release: any name ending in v&lt;version&gt;.zip.</summary>
    private static readonly Regex ReleaseRx = new(
        @"(?<name>[A-Za-z0-9_.\- ]{0,60}[vV](?<ver>\d+(?:\.\d+){0,3}))\.zip",
        RegexOptions.Compiled);

    /// <summary>
    /// A Drive file id, searched *backwards* from a name: on both pages the id comes
    /// before the name it belongs to - as <c>id="entry-&lt;id&gt;"</c>, inside a
    /// <c>/file/d/&lt;id&gt;/</c> link, or as a quoted field.
    ///
    /// The lookahead earns its place. A right-to-left search grows the id leftwards
    /// as far as it can, and "entry-" is made of characters an id may contain, so
    /// without it <c>id="entry-1AbC..."</c> yields the id with "entry-" stuck on the
    /// front - an id that downloads nothing.
    /// </summary>
    private static readonly Regex FileIdRx = new(
        @"(?:entry-|/d/|"")(?!entry-)(?<id>[A-Za-z0-9_\-]{25,64})",
        RegexOptions.Compiled | RegexOptions.RightToLeft);

    /// <summary>How far back from a name its id may be.</summary>
    private const int IdSearchWindow = 600;

    /// <summary>A release zip of this app is a few hundred KB; anything near this is not one.</summary>
    private const long MaxDownloadBytes = 64L * 1024 * 1024;

    private static readonly HttpClient Http = CreateClient();

    /// <summary>The running build, always four parts so "1.2" and "1.2.0.0" compare equal.</summary>
    internal static Version Current { get; } =
        Normalize(Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0));

    /// <summary>The running version as the release file names spell it.</summary>
    internal static string CurrentLabel =>
        Current.Build == 0 && Current.Revision == 0
            ? $"{Current.Major}.{Current.Minor}"
            : Current.ToString();

    private static HttpClient CreateClient()
    {
        // Drive hands out its "this file could not be scanned" page with a cookie and
        // wants it back on the confirming request.
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = true,
            CookieContainer = new CookieContainer(),
            UseCookies = true,
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(2) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("StickyNoteIt-Updater/1.0");
        return client;
    }

    // ---- looking -----------------------------------------------------------

    /// <summary>Reads the release folder and says whether anything there is newer.</summary>
    internal static async Task<UpdateLookup> LookUpAsync(CancellationToken ct = default)
    {
        if (!Storage.IsPortable) return new UpdateLookup(UpdateState.ReadOnlyFolder, null);

        var releases = new List<Release>();
        foreach (string url in ListingUrls)
        {
            string? page = await TryGetStringAsync(url, ct);
            if (page is null) continue;

            releases = ReadReleases(page);
            if (releases.Count > 0) break;
        }

        // Reading nothing is not "the folder is empty". The folder always holds at
        // least the build that is running, so nothing read means nothing was read:
        // no network, or Google changed the markup this reader leans on. A page that
        // answers 200 and parses to nothing is exactly how the scraping breaks, and
        // answering "up to date" there would be the silent failure this design set
        // out to avoid - so an empty read is reported as an unreachable folder.
        if (releases.Count == 0) return new UpdateLookup(UpdateState.Unreachable, null);

        Release newest = releases.OrderByDescending(r => r.Version).First();
        return newest.Version > Current
            ? new UpdateLookup(UpdateState.Available, newest)
            : new UpdateLookup(UpdateState.UpToDate, null);
    }

    /// <summary>
    /// Pulls (id, name, version) out of a Drive listing page. Every name is paired
    /// with the nearest file id before it, and one entry is kept per id - the folder
    /// page mentions each file more than once.
    /// </summary>
    internal static List<Release> ReadReleases(string page)
    {
        var found = new Dictionary<string, Release>();

        foreach (Match match in ReleaseRx.Matches(page))
        {
            string text = match.Groups["ver"].Value;
            if (!text.Contains('.')) text += ".0";        // "v2" is version 2.0
            if (!Version.TryParse(text, out Version? version)) continue;

            int from = Math.Max(0, match.Index - IdSearchWindow);
            string? fileId = FindFileId(page, from, match.Index - from);
            if (fileId is null || found.ContainsKey(fileId)) continue;

            found[fileId] = new Release(
                Normalize(version),
                match.Groups["ver"].Value,
                fileId,
                match.Groups["name"].Value + ".zip");
        }

        return found.Values.ToList();
    }

    /// <summary>
    /// The Drive id a name belongs to: the nearest one before it that is not the
    /// release folder itself. Skipping the folder is what makes the ordinary folder
    /// page readable, because there each file is listed with its parent folder's id
    /// sitting between the file's own id and its name.
    /// </summary>
    private static string? FindFileId(string page, int from, int length)
    {
        for (Match m = FileIdRx.Match(page, from, length); m.Success; m = m.NextMatch())
        {
            string id = m.Groups["id"].Value;
            if (id != FolderId) return id;
        }
        return null;
    }

    /// <summary>
    /// Four parts always. Without this "1.2" reads as older than "1.2.0", because
    /// <see cref="Version"/> treats an absent part as -1 rather than as 0.
    /// </summary>
    private static Version Normalize(Version v) =>
        new(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));

    private static async Task<string?> TryGetStringAsync(string url, CancellationToken ct)
    {
        try
        {
            using HttpResponseMessage response = await Http.GetAsync(url, ct);
            if (!response.IsSuccessStatusCode) return null;
            return await response.Content.ReadAsStringAsync(ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            return null;
        }
    }

    // ---- fetching ----------------------------------------------------------

    /// <summary>Downloads a release zip. Throws <see cref="UpdateFailed"/> if it cannot.</summary>
    internal static async Task<byte[]> DownloadAsync(Release release, CancellationToken ct = default)
    {
        string url = $"https://drive.usercontent.google.com/download?id={release.FileId}&export=download";

        byte[] payload = await FetchAsync(url + "&confirm=t", ct);
        if (IsZip(payload)) return payload;

        // Not a zip, so Drive answered with a page instead - normally the one saying
        // it could not scan the file for viruses. That page carries the token that
        // gets the file itself, so ask again with it.
        string form = Encoding.UTF8.GetString(payload);
        string query = string.Concat(
            Field(form, "confirm") is { } confirm ? "&confirm=" + confirm : "",
            Field(form, "uuid") is { } uuid ? "&uuid=" + uuid : "");

        if (query.Length == 0) throw new UpdateFailed("구글 드라이브가 파일 대신 다른 응답을 보냈습니다.");

        payload = await FetchAsync(url + query, ct);
        if (!IsZip(payload)) throw new UpdateFailed("내려받은 파일이 zip이 아닙니다.");
        return payload;
    }

    private static async Task<byte[]> FetchAsync(string url, CancellationToken ct)
    {
        try
        {
            using HttpResponseMessage response =
                await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();

            if (response.Content.Headers.ContentLength > MaxDownloadBytes)
                throw new UpdateFailed("업데이트 파일이 너무 큽니다.");

            return await response.Content.ReadAsByteArrayAsync(ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            throw new UpdateFailed("업데이트 파일을 내려받지 못했습니다.", ex);
        }
    }

    /// <summary>Value of a hidden form field on Drive's confirmation page.</summary>
    private static string? Field(string html, string name)
    {
        Match m = Regex.Match(html, $@"name=""{name}""\s+value=""(?<v>[^""]*)""");
        return m.Success && m.Groups["v"].Value.Length > 0 ? m.Groups["v"].Value : null;
    }

    private static bool IsZip(byte[] data) => data.Length > 4 && data[0] == 'P' && data[1] == 'K';

    // ---- applying ----------------------------------------------------------

    /// <summary>
    /// Unpacks the new build and hands the swap itself to a script, because a running
    /// exe cannot overwrite itself. The script waits for this process to go, copies
    /// the new files over the app folder, starts the app again and deletes itself.
    ///
    /// The caller must shut the app down as soon as this returns.
    /// </summary>
    internal static void Apply(byte[] zip)
    {
        string work = Path.Combine(Path.GetTempPath(), "StickyNoteIt.update");
        string unpacked = Path.Combine(work, "new");

        try
        {
            if (Directory.Exists(work)) Directory.Delete(work, recursive: true);
            Directory.CreateDirectory(work);

            string archive = Path.Combine(work, "release.zip");
            File.WriteAllBytes(archive, zip);
            ZipFile.ExtractToDirectory(archive, unpacked);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            throw new UpdateFailed("업데이트 파일을 풀지 못했습니다.", ex);
        }

        string root = Flatten(unpacked);

        if (!File.Exists(Path.Combine(root, "StickyNoteIt.exe")))
            throw new UpdateFailed("zip 안에 StickyNoteIt.exe가 없습니다.");

        DropUserData(root);

        string script = Path.Combine(Path.GetTempPath(), "StickyNoteIt.update.cmd");
        WriteScript(script, root, AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar), work);

        try
        {
            Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"{script}\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                WorkingDirectory = Path.GetTempPath(),
            });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            throw new UpdateFailed("업데이트를 시작하지 못했습니다.", ex);
        }
    }

    /// <summary>
    /// Zipping a folder puts everything one level down; zipping its contents does
    /// not. Both are things a person does, and a lone folder at the top is the first
    /// case, so step into it.
    /// </summary>
    private static string Flatten(string folder)
    {
        string[] files = Directory.GetFiles(folder);
        string[] folders = Directory.GetDirectories(folder);
        return files.Length == 0 && folders.Length == 1 ? folders[0] : folder;
    }

    /// <summary>
    /// Throws away anything in the zip that is the user's rather than the program's.
    /// A build zipped from a folder the app has been run in carries that folder's
    /// notes and settings, and copying those over would replace the user's own.
    /// </summary>
    private static void DropUserData(string root)
    {
        try
        {
            string settings = Path.Combine(root, "settings.json");
            if (File.Exists(settings)) File.Delete(settings);

            string memo = Path.Combine(root, "memo");
            if (Directory.Exists(memo)) Directory.Delete(memo, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// The swap, as a batch file: wait for this process to end, copy, restart, clean
    /// up. Written without a BOM - cmd would try to run the BOM as a command - and
    /// with the code page set to UTF-8 before any path appears, so a Korean folder
    /// name survives.
    /// </summary>
    private static void WriteScript(string path, string source, string destination, string work)
    {
        string exe = Path.Combine(destination, "StickyNoteIt.exe");

        string script = string.Join("\r\n", new[]
        {
            "@echo off",
            "chcp 65001 >nul",
            $"set \"PID={Environment.ProcessId}\"",
            "",
            "rem the exe cannot be replaced while it is still running",
            "for /l %%i in (1,1,60) do (",
            "  tasklist /fi \"PID eq %PID%\" /nh 2>nul | find /i \"StickyNoteIt\" >nul || goto swap",
            "  ping -n 2 127.0.0.1 >nul",
            ")",
            "",
            "rem still running after the wait: copying now would write over a",
            "rem locked exe and leave the folder half replaced, so the installed",
            "rem build is left exactly as it is - and left running, so there is",
            "rem nothing to restart",
            "goto done",
            "",
            ":swap",
            $"xcopy \"{source}\\*\" \"{destination}\\\" /e /i /y >nul",
            $"start \"\" \"{exe}\"",
            "",
            ":done",
            $"rd /s /q \"{work}\" 2>nul",
            "del \"%~f0\"",
            "",
        });

        File.WriteAllText(path, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }
}

/// <summary>An update that could not be carried out, with something to show the user.</summary>
internal sealed class UpdateFailed : Exception
{
    internal UpdateFailed(string message, Exception? inner = null) : base(message, inner) { }
}
