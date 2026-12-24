using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AppDeck.Services;

/// <summary>A file of a release ("ChatDeck-win-x64.exe", "TapDeck.apk").</summary>
internal sealed record Asset(string Name, long Size, string Url, string? Sha256);

/// <summary>One GitHub release of an app.</summary>
internal sealed record Release(string Tag, string Version, DateTimeOffset? Date, string? Notes, List<Asset> Assets);

/// <summary>A row of the README's "Show, Don't Tell" table: a screenshot with its title and words.</summary>
internal sealed record Shot(string Title, string Text, string Image);

/// <summary>A line of the README's "Everything it does" list.</summary>
internal sealed record Feature(string? Title, string Text);

/// <summary>What AppDeck knows about an app from its GitHub repo: its releases (newest first) and its README's words and pictures.</summary>
internal sealed class StoreInfo
{
    public string Repo { get; set; } = "";
    public List<Release> Releases { get; set; } = [];
    public string? Tagline { get; set; }
    public List<string> About { get; set; } = [];
    public List<Shot> Shots { get; set; } = [];
    public List<Feature> Features { get; set; } = [];
    public string? ReleasesETag { get; set; }
    public DateTime Fetched { get; set; }
}

/// <summary>
/// The apps' GitHub repos (github.com/athathin/&lt;Repo&gt;), read for installing from releases and for the details page:
/// the releases list from the API (with an ETag, so an unchanged list doesn't count against GitHub's hourly limit) and the
/// README from raw.githubusercontent.com. Once the limit is used up, the latest release comes from GitHub's normal pages. Everything is kept in the data folder (online\), so it shows offline too.
/// Only github.com and its download hosts are reached.
/// </summary>
internal static class Store
{
    public const string Owner = "athathin";
    private static readonly HttpClient Http = CreateClient();
    private static readonly Dictionary<string, StoreInfo> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(30);
    /// <summary>GitHub said "too many requests": its API isn't asked until then (its pages, which have no such limit, are).</summary>
    private static DateTime _pausedUntil;

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("AppDeck");
        return c;
    }

    private static string Folder => Path.Combine(Paths.Data, "online");

    public static string RepoUrl(string repo) => $"https://github.com/{Owner}/{repo}";
    public static string ReleasesUrl(string repo) => RepoUrl(repo) + "/releases";

    /// <summary>What's known about the repo (from memory, else from the data folder); null = never read.</summary>
    public static StoreInfo? Get(string? repo)
    {
        if (repo is null) return null;
        lock (Gate)
        {
            if (Cache.TryGetValue(repo, out var info)) return info;
            try
            {
                var file = Path.Combine(Folder, repo + ".json");
                if (File.Exists(file) && JsonSerializer.Deserialize<StoreInfo>(File.ReadAllText(file)) is { } saved)
                    return Cache[repo] = saved;
            }
            catch (Exception e) { Log.Write(e, "Store load " + repo); }
            return null;
        }
    }

    private static void Save(StoreInfo info)
    {
        lock (Gate) Cache[info.Repo] = info;
        try
        {
            Directory.CreateDirectory(Folder);
            var file = Path.Combine(Folder, info.Repo + ".json");
            File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(info, Json));
            File.Move(file + ".tmp", file, overwrite: true);
        }
        catch (Exception e) { Log.Write(e, "Store save " + info.Repo); }
    }

    /// <summary>Reads every repo that wasn't read in the last half hour (all of them when forced). True when anything changed.</summary>
    public static async Task<bool> RefreshAsync(IEnumerable<string> repos, bool force = false)
    {
        var changed = false;
        // a few at a time: 16 repos one after the other took several seconds
        await Parallel.ForEachAsync(repos.Distinct(StringComparer.OrdinalIgnoreCase), new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (repo, _) =>
        {
            var known = Get(repo);
            try
            {
                var any = force || known is null || DateTime.UtcNow - known.Fetched >= Fresh ? await ReadAsync(repo, known) : false;
                // its icon, for when it isn't installed (raw.githubusercontent.com: no API limit)
                if (IconFile(repo) is null && Get(repo) is { Releases.Count: > 0 } && await ImageAsync(repo, IconPath(repo)) is not null) any = true;
                if (any) changed = true;
            }
            catch (Exception e) { Log.Write(e, "Store read " + repo); }
        });
        return changed;
    }

    /// <summary>Reads one repo now (Install, when nothing is known about it yet).</summary>
    public static async Task<StoreInfo?> EnsureAsync(string? repo)
    {
        if (repo is null) return null;
        if (Get(repo) is { Releases.Count: > 0 } known) return known;
        try { await ReadAsync(repo, Get(repo)); } catch (Exception e) { Log.Write(e, "Store read " + repo); }
        return Get(repo);
    }

    /// <summary>Reads the repo's releases again right now (before a download: a saved list can name files GitHub no longer has,
    /// since each new release removes the files of the older ones). False when GitHub couldn't be read.</summary>
    public static async Task<bool> FreshAsync(string? repo)
    {
        if (repo is null) return false;
        try { await ReadAsync(repo, Get(repo)); return true; }
        catch (Exception e) { Log.Write(e, "Store read " + repo); return false; }
    }

    /// <summary>The file of the repo's latest release as GitHub has it right now (whatever the version); null when there's no release.</summary>
    public static async Task<Asset?> LatestAssetAsync(string repo, string assetName) =>
        TagFrom(await LatestPageAsync(repo)) is { } tag ? new Asset(assetName, 0, FileUrl(repo, tag, assetName), null) : null;

    private static string FileUrl(string repo, string tag, string assetName) => $"{ReleasesUrl(repo)}/download/{Uri.EscapeDataString(tag)}/{assetName}";

    /// <summary>The address of the latest release's page; null when there's no release. Throws when GitHub can't be reached.</summary>
    private static async Task<string?> LatestPageAsync(string repo)
    {
        using var request = new HttpRequestMessage(HttpMethod.Head, ReleasesUrl(repo) + "/latest");
        using var response = await Http.SendAsync(request);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        return response.RequestMessage?.RequestUri?.AbsoluteUri;
    }

    private static string? TagFrom(string? page)
    {
        const string part = "/releases/tag/";
        var at = page?.LastIndexOf(part, StringComparison.OrdinalIgnoreCase) ?? -1;
        return at < 0 ? null : Uri.UnescapeDataString(page![(at + part.Length)..]);
    }

    /// <summary>The file with its checksum (one read without the API gets it from the release's page), once the developer's signature
    /// for it is checked. Throws when GitHub gives no checksum, when the signature isn't there or is for something else, or when the address isn't one of the repo's own release files (a saved list that was changed): nothing is installed unchecked.</summary>
    public static async Task<Asset> CheckableAsync(string repo, Asset asset)
    {
        if (TagOf(repo, asset) is not { } tag) throw new WorkFailed($"{asset.Url} isn't a release file of {repo}: not downloaded.");
        using var limit = new CancellationTokenSource(StallTimeout);
        var sha = asset.Sha256 ?? await DeckUpdates.Updater.PageDigestAsync($"{Owner}/{repo}", tag, asset.Name, limit.Token)
            ?? throw new WorkFailed($"GitHub gave no checksum for {asset.Name}, so it wasn't downloaded: try again later.");
        if (!DeckUpdates.Signing.IsValid(repo, tag, asset.Name, sha, await DeckUpdates.Updater.SignatureAsync(asset.Url, limit.Token)))
            throw new WorkFailed($"{asset.Name} {tag} doesn't have the developer's signature, so it wasn't downloaded.");
        return asset with { Sha256 = sha };
    }

    /// <summary>The release tag in the file's address; null when that isn't exactly github.com/athathin/repo/releases/download/tag/name.</summary>
    internal static string? TagOf(string repo, Asset asset)
    {
        var start = ReleasesUrl(repo) + "/download/";
        if (!asset.Url.StartsWith(start, StringComparison.OrdinalIgnoreCase)) return null;
        var parts = asset.Url[start.Length..].Split('/');
        return parts.Length == 2 && parts[0] is not ("" or "." or "..") && parts[1] == asset.Name ? Uri.UnescapeDataString(parts[0]) : null;
    }

    private static async Task<bool> ReadAsync(string repo, StoreInfo? known)
    {
        var info = new StoreInfo
        {
            Repo = repo, Releases = known?.Releases ?? [], ReleasesETag = known?.ReleasesETag, Tagline = known?.Tagline,
            About = known?.About ?? [], Shots = known?.Shots ?? [], Features = known?.Features ?? []
        };
        var changed = false;

        if (DateTime.UtcNow < _pausedUntil) changed = await ReadLatestPageAsync(info);
        else
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Owner}/{repo}/releases?per_page=30");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            if (info.ReleasesETag is { } etag && info.Releases.Count > 0) request.Headers.TryAddWithoutValidation("If-None-Match", etag);
            using var response = await Http.SendAsync(request);
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            {
                _pausedUntil = DateTime.UtcNow.AddMinutes(15);
                Log.Write($"GitHub limit reached while reading {repo}: using its pages for 15 minutes");
                changed = await ReadLatestPageAsync(info);
            }
            else if (response.StatusCode == HttpStatusCode.OK)
            {
                var text = await response.Content.ReadAsStringAsync();
                info.Releases = ParseReleases(text, repo);
                info.ReleasesETag = response.Headers.ETag?.Tag;
                changed = true;
            }
            else if (response.StatusCode == HttpStatusCode.NotFound) { info.Releases = []; changed = known?.Releases.Count > 0; }
        }

        try
        {
            using var readme = await Http.GetAsync($"https://raw.githubusercontent.com/{Owner}/{repo}/main/README.md");
            if (readme.IsSuccessStatusCode)
            {
                var md = await readme.Content.ReadAsStringAsync();
                var (tagline, about, shots, features) = ParseReadme(md);
                changed |= tagline != info.Tagline || !about.SequenceEqual(info.About) || !shots.SequenceEqual(info.Shots) || !features.SequenceEqual(info.Features);
                (info.Tagline, info.About, info.Shots, info.Features) = (tagline, about, shots, features);
            }
        }
        catch (Exception e) { Log.Write(e, "README " + repo); }

        info.Fetched = DateTime.UtcNow;
        Save(info);
        return changed;
    }

    /// <summary>Without the API: the tag that github.com/…/releases/latest leads to, put first in the list when it's a new one (its
    /// size, checksum and notes come with the next reading of the API). True when it was new; throws when GitHub can't be reached.</summary>
    private static async Task<bool> ReadLatestPageAsync(StoreInfo info) => AddLatest(info, await LatestPageAsync(info.Repo));

    internal static bool AddLatest(StoreInfo info, string? page)
    {
        if (TagFrom(page) is not { } tag) return false;   // (no release yet)
        if (info.Releases.Any(r => r.Tag == tag)) return false;
        var file = Catalog.Known.FirstOrDefault(a => a.Repo == info.Repo)?.AssetName ?? $"{info.Repo}-win-x64.exe";
        info.Releases = [new Release(tag, tag.TrimStart('v', 'V'), null, null, [new Asset(file, 0, FileUrl(info.Repo, tag, file), null)]), .. info.Releases];
        return true;
    }

    /// <summary>The API's releases list: published ones (no drafts, no pre-releases), newest first, only files from the repo itself.</summary>
    internal static List<Release> ParseReleases(string json, string repo)
    {
        var list = new List<Release>();
        using var doc = JsonDocument.Parse(json);
        foreach (var r in doc.RootElement.EnumerateArray())
        {
            if (Bool(r, "draft") || Bool(r, "prerelease")) continue;
            var tag = r.GetProperty("tag_name").GetString() ?? "";
            var assets = new List<Asset>();
            foreach (var a in r.GetProperty("assets").EnumerateArray())
            {
                var url = a.GetProperty("browser_download_url").GetString();
                if (url is null || !url.StartsWith($"https://github.com/{Owner}/{repo}/", StringComparison.OrdinalIgnoreCase)) continue;
                string? sha = a.TryGetProperty("digest", out var d) && d.GetString() is { } s && s.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? s[7..] : null;
                assets.Add(new Asset(a.GetProperty("name").GetString() ?? "", a.GetProperty("size").GetInt64(), url, sha));
            }
            DateTimeOffset? date = r.TryGetProperty("published_at", out var at) && at.ValueKind == JsonValueKind.String &&
                DateTimeOffset.TryParse(at.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dt) ? dt : null;
            list.Add(new Release(tag, tag.TrimStart('v', 'V'), date, r.TryGetProperty("body", out var b) ? b.GetString() : null, assets));
        }
        return list.OrderByDescending(r => System.Version.TryParse(r.Version, out var v) ? v : new System.Version(0, 0)).ThenByDescending(r => r.Date).ToList();
    }

    private static bool Bool(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    // ---------- the README ----------

    /// <summary>The Deck READMEs' parts: the bold tagline, the words before the first heading, the "Show, Don't Tell" table and the
    /// "Everything it does" (or "What it does") list.</summary>
    internal static (string? Tagline, List<string> About, List<Shot> Shots, List<Feature> Features) ParseReadme(string md)
    {
        var lines = md.Replace("\r\n", "\n").Split('\n');
        string? tagline = Regex.Match(md, @"<p align=""center""><b>(.+?)</b></p>") is { Success: true } m ? Clean(m.Groups[1].Value) : null;

        var about = new List<string>();
        var paragraph = new List<string>();
        void EndParagraph()
        {
            if (paragraph.Count > 0) about.Add(Clean(string.Join(" ", paragraph)));
            paragraph.Clear();
        }
        var firstHeading = Array.FindIndex(lines, l => l.StartsWith("## "));
        for (var i = 0; i < (firstHeading < 0 ? lines.Length : firstHeading); i++)
        {
            var l = lines[i].Trim();
            if (l.Length == 0 || l.StartsWith('<') || l.StartsWith('!') || l.StartsWith("[!") || l.StartsWith('#')) { EndParagraph(); continue; }
            paragraph.Add(l);
        }
        EndParagraph();
        // GameDeck's README has no tagline line: its first sentence is the next best thing
        if (tagline is null && about.Count > 0) tagline = FirstSentence(about[0]);

        var shots = new List<Shot>();
        foreach (var l in Section(lines, "## Show, Don"))
        {
            var row = Regex.Match(l, @"^\|\s*\*\*(.+?)\*\*(?:<br>)?(.*?)\|.*?<img src=""([^""]+)""");
            if (row.Success) shots.Add(new Shot(Clean(row.Groups[1].Value), Clean(row.Groups[2].Value), row.Groups[3].Value.Trim()));
        }

        var features = new List<Feature>();
        var list = Section(lines, "## Everything it does").ToList();
        if (list.Count == 0) list = Section(lines, "## What it does").ToList();
        foreach (var l in list)
        {
            if (!l.StartsWith("- ")) continue;
            var text = l[2..].Trim();
            var bold = Regex.Match(text, @"^\*\*(.+?)\*\*[:\s]*(.*)$");
            if (bold.Success)
            {
                var rest = Clean(bold.Groups[2].Value).TrimStart(';', ',', ':', '.', ' ');
                features.Add(new Feature(Clean(bold.Groups[1].Value).TrimEnd(':', '.'), rest.Length > 0 ? char.ToUpperInvariant(rest[0]) + rest[1..] : ""));
            }
            else features.Add(new Feature(null, Clean(text)));
            if (features.Count == 10) break;
        }
        return (tagline, about, shots, features);
    }

    /// <summary>The lines under a heading, up to the next one (a list item's wrapped lines joined to it).</summary>
    private static IEnumerable<string> Section(string[] lines, string heading)
    {
        var start = Array.FindIndex(lines, l => l.StartsWith(heading, StringComparison.OrdinalIgnoreCase));
        if (start < 0) yield break;
        string? item = null;
        for (var i = start + 1; i < lines.Length && !lines[i].StartsWith("## "); i++)
        {
            var l = lines[i];
            if (l.StartsWith("  ") && item is not null && l.Trim().Length > 0 && !l.TrimStart().StartsWith("- ")) { item += " " + l.Trim(); continue; }
            if (item is not null) yield return item;
            item = l.Trim().Length == 0 || l.StartsWith("**") ? null : l.TrimStart();
        }
        if (item is not null) yield return item;
    }

    private static string FirstSentence(string text)
    {
        var end = text.IndexOfAny(['.', ':']);
        var s = end > 0 ? text[..end] : text;
        return s.Length > 90 ? s[..s.LastIndexOf(' ', 90)] + "…" : s;
    }

    /// <summary>Markdown/HTML to plain words: links keep their text, bold/italics/code marks and tags go.</summary>
    internal static string Clean(string s)
    {
        s = Regex.Replace(s, @"!\[[^\]]*\]\([^)]*\)", "");
        s = Regex.Replace(s, @"\[([^\]]*)\]\([^)]*\)", "$1");
        s = Regex.Replace(s, "<br\\s*/?>", " ");
        s = Regex.Replace(s, "<[^>]+>", "");
        s = s.Replace("**", "").Replace("`", "").Replace("&amp;", "&").Replace("&nbsp;", " ");
        s = Regex.Replace(s, @"(?<![\w*])\*(?!\s)([^*]+?)\*(?!\w)", "$1");
        return Regex.Replace(s, @"\s+", " ").Trim();
    }

    // ---------- pictures ----------

    /// <summary>The app's icon in its repo (the README's top picture).</summary>
    private static string IconPath(string repo) => repo.Equals("GameDeck", StringComparison.OrdinalIgnoreCase) ? "GameDeck/Assets/icon.png" : "docs/icon.png";

    /// <summary>AppDeck's copy of the app's icon from GitHub (for an app that isn't installed yet), or null.</summary>
    public static string? IconFile(string? repo)
    {
        if (repo is null) return null;
        var file = Path.Combine(Folder, repo, IconPath(repo).Replace('/', '\\'));
        return File.Exists(file) ? file : null;
    }

    private static readonly Dictionary<string, System.Windows.Media.Imaging.BitmapImage?> Icons = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The icon from GitHub as a picture (read once); null when there's no copy yet.</summary>
    public static System.Windows.Media.Imaging.BitmapImage? Icon(string? repo)
    {
        if (IconFile(repo) is not { } file) return null;
        if (Icons.TryGetValue(file, out var known)) return known;
        try
        {
            var b = new System.Windows.Media.Imaging.BitmapImage();
            b.BeginInit();
            b.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            b.DecodePixelWidth = 256;
            b.UriSource = new Uri(file);
            b.EndInit();
            b.Freeze();
            return Icons[file] = b;
        }
        catch (Exception e) { Log.Write(e, "Icon " + repo); return Icons[file] = null; }
    }

    /// <summary>A README picture (docs/screenshots/x.png), downloaded once into online\&lt;Repo&gt;\. Null when it can't be had.</summary>
    public static async Task<string?> ImageAsync(string repo, string path)
    {
        if (path.StartsWith("http", StringComparison.OrdinalIgnoreCase) || path.Contains("..")) return null;
        var file = Path.Combine(Folder, repo, path.Replace('/', '\\'));
        if (File.Exists(file)) return file;
        try
        {
            using var response = await Http.GetAsync($"https://raw.githubusercontent.com/{Owner}/{repo}/main/{path}");
            if (!response.IsSuccessStatusCode) return null;
            var bytes = await response.Content.ReadAsByteArrayAsync();
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllBytesAsync(file + ".tmp", bytes);
            File.Move(file + ".tmp", file, overwrite: true);
            return file;
        }
        catch (Exception e) { Log.Write(e, $"Picture {repo}/{path}"); return null; }
    }

    // ---------- downloading a release file ----------

    /// <summary>A download that goes quiet this long gives up (the client's own timeout ends with the headers).</summary>
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Downloads a release file to <paramref name="target"/> (through a .download file, its size and SHA-256 checked),
    /// replacing what's there only when the whole file arrived.</summary>
    public static async Task Download(Asset asset, string target, Action<double> progress)
    {
        if (asset.Sha256 is null) throw new WorkFailed($"There's no checksum for {asset.Name}: not downloaded.");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temp = target + ".download";
        long expected = asset.Size;
        try
        {
            using var stall = new CancellationTokenSource(StallTimeout);
            using (var response = await Http.GetAsync(asset.Url, HttpCompletionOption.ResponseHeadersRead, stall.Token))
            {
                if (response.StatusCode == HttpStatusCode.NotFound) throw new FileGone(asset.Name);
                if (!response.IsSuccessStatusCode) throw new WorkFailed($"GitHub answered {(int)response.StatusCode} {response.ReasonPhrase} for {asset.Name}.");
                // Size 0 = not known (the latest release's address): GitHub's own length is checked then
                expected = asset.Size > 0 ? asset.Size : response.Content.Headers.ContentLength ?? 0;
                await using var source = await response.Content.ReadAsStreamAsync(stall.Token);
                await using var file = File.Create(temp);
                var buffer = new byte[256 * 1024];
                long done = 0;
                int read;
                var last = DateTime.MinValue;
                while ((read = await source.ReadAsync(buffer, stall.Token)) > 0)
                {
                    stall.CancelAfter(StallTimeout);
                    await file.WriteAsync(buffer.AsMemory(0, read));
                    done += read;
                    if (expected > 0 && DateTime.UtcNow - last > TimeSpan.FromMilliseconds(250))
                    {
                        last = DateTime.UtcNow;
                        progress((double)done / expected);
                    }
                }
            }
            if (expected > 0 && new FileInfo(temp).Length != expected) throw new WorkFailed("The download is incomplete: try again.");
            {
                await using var check = File.OpenRead(temp);
                var hash = Convert.ToHexString(await SHA256.HashDataAsync(check));
                if (!hash.Equals(asset.Sha256, StringComparison.OrdinalIgnoreCase)) throw new WorkFailed("The download doesn't match the release (SHA-256 differs): not installed.");
            }
            File.Move(temp, target, overwrite: true);
        }
        catch (OperationCanceledException) { throw new WorkFailed("The download stopped coming: check the internet connection and try again."); }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
        }
    }

    public static string Size(long bytes) =>
        bytes <= 0 ? "size not known yet" : bytes >= 1024 * 1024 ? $"{bytes / 1024d / 1024d:0.#} MB" : bytes >= 1024 ? $"{bytes / 1024d:0} KB" : $"{bytes} bytes";
}

/// <summary>GitHub has no such file (404): the release's files were removed when a newer release came out.</summary>
internal sealed class FileGone(string name) : Exception($"GitHub has no {name} in that release any more.");
