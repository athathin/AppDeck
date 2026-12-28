using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;

namespace AppDeck.Services;

internal enum Section { Apps, Phone }

/// <summary>How Open behaves while the app runs.</summary>
internal enum Kind
{
    /// <summary>A tray app: starting it again brings its window up (its own single-instance handling).</summary>
    Tray,
    /// <summary>A normal window: while it runs, Open brings that window to the front.</summary>
    Window,
    /// <summary>A phone app (APK): built here, installed on the phone over USB.</summary>
    Phone
}

internal sealed record AppInfo(
    string Id,
    string Name,
    string Tagline,
    string Description,
    string Path,
    string? Project,
    Section Section,
    Kind Kind,
    string? OpenArgs = null,
    /// <summary>Arguments that ask the running copy to exit (e.g. "--quit"); null = no clean way from outside.</summary>
    string? QuitArgs = null,
    /// <summary>Arguments that make it undo what it set outside its folder, before it is removed.</summary>
    string? CleanUpArgs = null,
    /// <summary>The exe's FileVersion means the app's version.</summary>
    bool ShowVersion = true,
    /// <summary>The name of a logon task that starts it with Windows (SenseDeck runs elevated that way).</summary>
    string? LogonTask = null,
    bool Discovered = false,
    /// <summary>Another file whose icon this app shows (a phone app: its PC app's exe).</summary>
    string? IconFrom = null,
    /// <summary>PC: the .csproj AppDeck publishes into the exe's folder. Phone: the Gradle project folder.</summary>
    string? Source = null,
    /// <summary>Its settings and data (%AppData%\Name): offered for removal on uninstall.</summary>
    string? DataDir = null,
    /// <summary>It updates itself (GameDeck, from its GitHub releases): AppDeck doesn't build or remove it.</summary>
    bool SelfUpdating = false,
    /// <summary>Arguments for starting it again after an update, out of sight ("--tray").</summary>
    string? TrayArgs = null,
    /// <summary>It runs as admin: AppDeck can't close its window from outside.</summary>
    bool Admin = false,
    /// <summary>Phone: the Android package name.</summary>
    string? Package = null,
    /// <summary>Phone: the Gradle task that builds the APK and where the APK comes out (relative to Source).</summary>
    string GradleTask = "assembleRelease",
    string ApkOut = @"app\build\outputs\apk\release\app-release.apk",
    /// <summary>Its GitHub repo (github.com/athathin/Repo): releases to install from, README for the details page.</summary>
    string? Repo = null,
    /// <summary>It's somewhere AppDeck didn't put it (AppState.LocatedPath): the folder around it isn't its own.</summary>
    bool Located = false)
{
    /// <summary>The release file that is this app: "&lt;Repo&gt;-win-x64.exe" for a PC app, "&lt;Name&gt;.apk" for a phone app.</summary>
    public string? AssetName => Repo is null ? null : Kind == Kind.Phone ? System.IO.Path.GetFileName(Path) : $"{Repo}-win-x64.exe";
}

/// <summary>What AppDeck last read about an app: whether its exe is there, its build time and version, its icon, autostart,
/// and what its project has (the version and when its code last changed), for "update ready".</summary>
internal sealed record AppFacts(bool Exists, DateTime? Written, string? Version, string IconFile, DateTime? IconWritten, bool StartsWithWindows,
    string? SourceVersion = null, DateTime? SourceChanged = null, bool DriveAway = false)
{
    /// <summary>The project holds newer code than the installed build: a higher version, or code edited after the build.</summary>
    public bool UpdateReady => Exists && SourceVersion is not null &&
        (Catalog.Newer(SourceVersion, Version) || (SourceChanged is { } c && Written is { } w && c > w.AddSeconds(5)));
}

/// <summary>The user's app suite: the Deck apps and their phone apps, plus any new *Deck app found in the Apps folder.</summary>
internal static class Catalog
{
    private static readonly string DesktopProjects = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Claude Work Backup", "Projects");
    private static readonly string ProjectsRoot =
        FindProjects(Environment.GetEnvironmentVariable("APPDECK_APPS"), Environment.ProcessPath, DesktopProjects) ?? DesktopProjects;
    private const string GameDeckExe = @"C:\Programs\GameDeck-win-x64.exe";

    /// <summary>The folder with all the projects: the first one at or above <paramref name="places"/> that holds both Apps and DeckKit
    /// (an Apps folder alone is on any PC). Null on a PC the apps aren't made on.</summary>
    internal static string? FindProjects(params string?[] places)
    {
        foreach (var place in places)
        {
            if (!System.IO.Path.IsPathFullyQualified(place ?? "")) continue;
            for (var dir = place; dir is not null; dir = System.IO.Path.GetDirectoryName(dir))
                if (Directory.Exists(System.IO.Path.Combine(dir, "Apps")) && Directory.Exists(System.IO.Path.Combine(dir, "DeckKit"))) return dir;
        }
        return null;
    }

    /// <summary>Where the apps are: the Projects\Apps folder on the PC they're made on, else %LocalAppData%\Programs\Deck apps
    /// (no admin needed). The install dialog can put an app somewhere else (remembered per app: AppState.InstallPath).</summary>
    public static string AppsRoot { get; set; } = Environment.GetEnvironmentVariable("APPDECK_APPS") ??
        (Directory.Exists(System.IO.Path.Combine(ProjectsRoot, "Apps")) ? System.IO.Path.Combine(ProjectsRoot, "Apps")
            : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Deck apps"));

    /// <summary>Where a fresh install goes inside <paramref name="root"/>: its usual folder name (TapDeck PC) and file name.</summary>
    public static string InstallTarget(AppInfo a, string root)
    {
        var parent = System.IO.Path.GetDirectoryName(a.Path) ?? "";
        var folder = string.Equals(System.IO.Path.GetDirectoryName(parent), AppsRoot, StringComparison.OrdinalIgnoreCase) || parent.Length == 0
            ? System.IO.Path.GetFileName(parent) : a.Name;
        if (string.IsNullOrEmpty(folder)) folder = a.Name;
        return System.IO.Path.Combine(root, folder, System.IO.Path.GetFileName(a.Path));
    }

    /// <summary>A remembered place is one the install dialog makes (picked folder\its folder\its exe). Uninstall removes that folder,
    /// so a state.json that says anything else isn't followed.</summary>
    internal static bool IsInstallTarget(AppInfo a, string path)
    {
        try
        {
            return System.IO.Path.IsPathFullyQualified(path) && System.IO.Path.GetFullPath(path) is var full &&
                System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(full)) is { } root &&
                string.Equals(InstallTarget(a, root), full, StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException) { return false; }
    }

    /// <summary>The app as it is before anything remembered moves it: its usual folder and file name.</summary>
    internal static AppInfo Usual(AppInfo a) => Known.FirstOrDefault(k => k.Id == a.Id) ?? a;

    /// <summary>Uses the app at this place from now on (saving and loading again is the caller's).</summary>
    internal static void Remember(AppInfo a, string path)
    {
        var s = State.For(a.Id);
        var usual = string.Equals(path, Usual(a).Path, StringComparison.OrdinalIgnoreCase);
        if (usual) s.InstallPath = null;
        s.LocatedPath = usual || string.Equals(path, s.InstallPath, StringComparison.OrdinalIgnoreCase) ? null : path;
    }

    /// <summary>The drive (or network share) it is on isn't connected.</summary>
    internal static bool DriveAway(string path) => System.IO.Path.GetPathRoot(path) is { Length: > 0 } root && !Directory.Exists(root);

    /// <summary>A remembered place still counts: that app is there, or its drive isn't connected right now.</summary>
    private static bool StillThere(AppInfo a, string path) =>
        System.IO.Path.IsPathFullyQualified(path) && (File.Exists(path) ? Locator.Is(a, path) : DriveAway(path));

    /// <summary>Changes where an app is, and with it the icon its phone app shows.</summary>
    private static void Move(List<AppInfo> all, int app, string path)
    {
        var old = all[app].Path;
        for (var i = 0; i < all.Count; i++)
            if (string.Equals(all[i].IconFrom, old, StringComparison.OrdinalIgnoreCase)) all[i] = all[i] with { IconFrom = path };
        all[app] = all[app] with { Path = path };
    }

    private static string Apps(string rest) => System.IO.Path.Combine(AppsRoot, rest);
    private static string Project(string name) => System.IO.Path.Combine(ProjectsRoot, name);
    private static string Data(string name) => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), name);

    /// <summary>A Deck app built from Projects\Name\Name\Name.csproj into Apps\folder\Name.exe, data in %AppData%\Name.</summary>
    private static AppInfo Deck(string name, string tagline, string description, Kind kind = Kind.Tray, string? folder = null,
        bool quit = true, bool tray = true, bool admin = false, string? logonTask = null) =>
        new(name.ToLowerInvariant(), name, tagline, description, Apps($@"{folder ?? name}\{name}.exe"), Project(name), Section.Apps, kind,
            QuitArgs: quit ? "--quit" : null, LogonTask: logonTask, Source: Project($@"{name}\{name}\{name}.csproj"), DataDir: Data(name),
            TrayArgs: tray ? "--tray" : null, Admin: admin, Repo: name);

    /// <summary>A phone app: Projects\Name-Android, its APK in Apps\Android\Name.apk, wearing its PC app's icon.</summary>
    private static AppInfo Phone(string name, string tagline, string description, string package, string iconFrom,
        string gradleTask = "assembleRelease", string apkOut = @"app\build\outputs\apk\release\app-release.apk") =>
        new(name.ToLowerInvariant() + "-android", name + " for Android", tagline, description, Apps($@"Android\{name}.apk"),
            Project(name + "-Android"), Section.Phone, Kind.Phone, IconFrom: iconFrom, Source: Project(name + "-Android"),
            Package: package, GradleTask: gradleTask, ApkOut: apkOut, Repo: name + "-Android");

    public static IReadOnlyList<AppInfo> Known =>
    [
        new("gamedeck", "GameDeck", "Your game library",
            "Every game from Steam, Epic, GOG and the rest in one library, with playtime, Big Picture mode and your phone as a remote. Updates itself from its GitHub releases.",
            GameDeckExe, Project("GameDeck"), Section.Apps, Kind.Tray, DataDir: Data("GameDeck"), SelfUpdating: true, Repo: "GameDeck"),
        new("bardeck", "BarDeck", "Your taskbar, rebuilt",
            "A floating bar in place of the taskbar, with its own Start and search, Alt+Tab, quick settings, clipboard list and notifications. Quitting it brings the taskbar back.",
            Apps(@"BarDeck\bardeck.exe"), Project("BarDeck"), Section.Apps, Kind.Tray, QuitArgs: "--quit", CleanUpArgs: "--clean-up", Repo: "BarDeck",
            DataDir: System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BarDeck")),
        Deck("ChatDeck", "Offline AI chat",
            "Chats with local models on Ollama, a Code mode, files to ask about, and a Memory it keeps. Can use the PC when you allow it."),
        Deck("CleanDeck", "Uninstall, without leftovers",
            "Removes programs and what they leave behind, with a backup of everything removed, a startup manager and restore points.",
            Kind.Window, quit: false, tray: false, admin: true),
        Deck("DiskDeck", "What fills your drives",
            "Shows a drive or folder as a map of blocks, with filters, file types, the biggest files, snapshots, clean-up and duplicates.",
            Kind.Window, quit: false, tray: false),
        Deck("FileDeck", "Your files, quickly",
            "A file manager with tabs, two folders side by side, fast copies that go on where they stopped, colours, archives and search.",
            tray: false),
        Deck("MusicDeck", "Your music, and streams",
            "Your songs and playlists, lyrics, equalizer and smart playlists, plus YouTube, SoundCloud and Bandcamp without saving them."),
        Deck("NetDeck", "Your network, watched",
            "Scans the network, names devices, warns about new ones, wakes PCs and keeps ping and uptime history."),
        Deck("PackDeck", "Archives, from the right-click menu",
            "Opens, makes and changes .zip, .7z, .rar and the rest, with passwords, previews, tests and self-extracting files.",
            Kind.Window, quit: false, tray: false),
        Deck("PlanDeck", "Notes, tasks and calendar",
            "Notes and desktop stickies, tasks, a calendar with reminders and a Today popup in the tray."),
        Deck("SenseDeck", "Your hardware, measured",
            "Temperatures, loads, fans and battery health, with graphs, alerts, game sessions and a weekly summary.",
            admin: true, logonTask: "SenseDeck"),
        Deck("SpecDeck", "What's in this PC",
            "Every part of the PC on one page each, with temperatures, upgrade advice, snapshots to compare and reports to share.",
            Kind.Window, quit: false, tray: false),
        Deck("SyncDeck", "PC and phone, in step",
            "Keeps folders the same on the PC and the phone over Wi-Fi, backs up the camera, and brings phone notifications and calls to the PC."),
        Deck("TapDeck", "Your phone as a Stream Deck",
            "Buttons on your phone that launch apps and games on this PC. Set the deck up here, press it there.",
            folder: "TapDeck PC", quit: false),
        Deck("TidyDeck", "Boxes on the desktop",
            "Sorts the desktop into boxes, with folder portals, layouts, tabs, undo and a junk clean-up."),

        Phone("GameDeck", "Your library on the phone", "Your PC's GameDeck library on the phone, and launching games from it.",
            "com.athathin.gamedeck", GameDeckExe, "assembleOfficialRelease", @"app\build\outputs\apk\official\release\app-official-release.apk"),
        Phone("MusicDeck", "Your music on the phone", "The same playlists, streaming, lyrics and Android Auto, with the PC as a remote.",
            "com.athathin.musicdeck", Apps(@"MusicDeck\MusicDeck.exe")),
        Phone("PlanDeck", "Your plan on the phone", "Tasks, notes and reminders with widgets, on its own or in step with the PC.",
            "com.athathin.plandeck", Apps(@"PlanDeck\PlanDeck.exe")),
        Phone("SyncDeck", "The phone side of SyncDeck", "Syncs folders and camera backups with the PC and sends notifications and calls to it.",
            "com.athathin.syncdeck", Apps(@"SyncDeck\SyncDeck.exe")),
        Phone("TapDeck", "The deck you press", "The phone side of TapDeck: shows your buttons and presses them on the PC.",
            "com.athathin.tapdeck", Apps(@"TapDeck PC\TapDeck.exe")),
    ];

    /// <summary>Apps in the Apps folder that aren't part of this suite (the user left them out).</summary>
    private static readonly HashSet<string> NotInSuite = new(StringComparer.OrdinalIgnoreCase) { "HomeDeck", "GameDeckBeta", "AppDeck", "AppDeckBeta" };

    /// <summary>The known apps plus new *Deck exes in Apps\&lt;folder&gt;\ and new *Deck APKs in Apps\Android.</summary>
    public static List<AppInfo> Load()
    {
        var all = Known.ToList();
        for (var i = 0; i < all.Count; i++)
        {
            if (!State.Current.Apps.TryGetValue(all[i].Id, out var st)) continue;
            // found or pointed at somewhere else (no builds there: they'd put their files into a folder that isn't the app's)
            if (st.LocatedPath is { Length: > 0 } located && all[i].Kind != Kind.Phone && StillThere(all[i], located))
            {
                Move(all, i, located);
                all[i] = all[i] with { Located = true, Source = null };
            }
            // installed somewhere else than its usual place (picked in the install dialog)
            else if (st.InstallPath is { Length: > 0 } moved && moved != all[i].Path && IsInstallTarget(all[i], moved)) Move(all, i, moved);
        }
        // another copy of a located app isn't a second app
        var locatedNames = Known.Where(k => all.Any(a => a.Located && a.Id == k.Id)).Select(k => System.IO.Path.GetFileName(k.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var paths = new HashSet<string>(all.Select(a => a.Path), StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!Directory.Exists(AppsRoot)) return all;
            foreach (var dir in Directory.EnumerateDirectories(AppsRoot))
            {
                var folder = System.IO.Path.GetFileName(dir);
                if (folder.Equals("Share", StringComparison.OrdinalIgnoreCase)) continue;
                var phone = folder.Equals("Android", StringComparison.OrdinalIgnoreCase);
                foreach (var file in Directory.EnumerateFiles(dir, phone ? "*Deck.apk" : "*Deck.exe"))
                {
                    if (paths.Contains(file) || IsHelper(file) || NotInSuite.Contains(System.IO.Path.GetFileNameWithoutExtension(file))) continue;
                    if (locatedNames.Contains(System.IO.Path.GetFileName(file))) continue;
                    // A known app whose exe moved (its old path is gone): follow it rather than show it twice.
                    var moved = all.FindIndex(a => !a.Discovered && !a.Located && !File.Exists(a.Path) &&
                        System.IO.Path.GetFileName(a.Path).Equals(System.IO.Path.GetFileName(file), StringComparison.OrdinalIgnoreCase) &&
                        (a.Kind == Kind.Phone) == phone);
                    if (moved >= 0)
                    {
                        Move(all, moved, file);
                        paths.Add(file);
                        continue;
                    }
                    all.Add(Discovered(file, folder, phone));
                }
            }
        }
        catch (Exception e) { Log.Write(e, "Catalog scan"); }
        return all;
    }

    /// <summary>Exes that sit next to an app but aren't one (portable copies, updaters, uninstallers, crash handlers).</summary>
    internal static bool IsHelper(string file)
    {
        var name = System.IO.Path.GetFileNameWithoutExtension(file).ToLowerInvariant();
        return name == "appdeck" || name == "appdeckbeta" || name.Contains("portable") || name.Contains("unins") || name.Contains("update") || name.Contains("crash") || name.Contains("helper");
    }

    private static AppInfo Discovered(string file, string folder, bool phone)
    {
        var name = System.IO.Path.GetFileNameWithoutExtension(file);
        if (!phone)
        {
            try
            {
                var v = FileVersionInfo.GetVersionInfo(file);
                // its product name when that names it ("NetDeck Pro"), not a vendor's line ("Microsoft® Windows®")
                if (v.ProductName?.Trim() is { Length: > 0 } product && product.Contains(name, StringComparison.OrdinalIgnoreCase)) name = product;
            }
            catch { }
        }
        var exeName = System.IO.Path.GetFileNameWithoutExtension(file);
        var project = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(AppsRoot) ?? AppsRoot, phone ? exeName + "-Android" : folder);
        var hasProject = Directory.Exists(project);
        // a Deck app laid out like the others (Projects\Name\Name\Name.csproj) can be updated from AppDeck too
        var csproj = System.IO.Path.Combine(project, exeName, exeName + ".csproj");
        string? source = !hasProject ? null : phone ? (File.Exists(System.IO.Path.Combine(project, "gradlew.bat")) ? project : null)
            : File.Exists(csproj) ? csproj : null;
        return new AppInfo("found:" + file.ToLowerInvariant(), phone ? name + " for Android" : name, "",
            $"Found in {folder}.", file, hasProject ? project : null,
            phone ? Section.Phone : Section.Apps, phone ? Kind.Phone : Kind.Tray, Discovered: true, Source: source,
            Package: phone && source is not null ? Sources.GradlePackage(source) : null);
    }

    private static readonly ConcurrentDictionary<(string Path, DateTime Written), string?> Versions = new();

    /// <summary>The app's version for the card: its FileVersion as major.minor.patch, or null. Read once per build.</summary>
    public static string? Version(AppInfo a, DateTime? written)
    {
        if (!a.ShowVersion || written is not { } w) return null;
        return Versions.GetOrAdd((a.Path.ToLowerInvariant(), w), _ =>
        {
            if (a.Kind == Kind.Phone) return Sources.ApkVersion(a.Path)?.Name;
            try
            {
                var v = FileVersionInfo.GetVersionInfo(a.Path);
                if (v.FileMajorPart == 0 && v.FileMinorPart == 0 && v.FileBuildPart == 0) return null;
                return $"{v.FileMajorPart}.{v.FileMinorPart}.{v.FileBuildPart}";
            }
            catch { return null; }
        });
    }

    public static DateTime? Written(AppInfo a) => Written(a.Path);

    public static DateTime? Written(string path)
    {
        try { return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : null; }
        catch { return null; }
    }

    /// <summary>Everything the cards show from disk and the registry, read in one go (off the UI thread).</summary>
    public static Dictionary<string, AppFacts> Look(IEnumerable<AppInfo> apps, IReadOnlySet<string> tasks)
    {
        var run = Procs.RunCommands();
        var facts = new Dictionary<string, AppFacts>();
        foreach (var a in apps) facts[a.Id] = Look(a, tasks, run);
        return facts;
    }

    public static AppFacts Look(AppInfo a, IReadOnlySet<string> tasks, IReadOnlyList<string> run)
    {
        var written = Written(a.Path);
        var exists = written is not null || File.Exists(a.Path);
        // a phone app wears its PC app's icon (an APK's own is just a file icon)
        var iconFile = a.IconFrom is { } other && File.Exists(other) ? other : a.Path;
        var (sourceVersion, sourceChanged) = a.SelfUpdating ? (null, null) : Sources.Read(a);
        return new AppFacts(exists, written, Version(a, written), iconFile, iconFile == a.Path ? written : Written(iconFile),
            exists && a.Kind != Kind.Phone && Procs.StartsWithWindows(a, tasks, run), sourceVersion, sourceChanged,
            !exists && a.Located && DriveAway(a.Path));
    }

    /// <summary>Whether version a is higher than b ("0.3.0" &gt; "0.2.9"); false when either can't be read.</summary>
    public static bool Newer(string? a, string? b) =>
        System.Version.TryParse(a, out var x) && System.Version.TryParse(b, out var y) && x > y;

    /// <summary>Search words: name, tagline and description (case-insensitive, every word must match somewhere).</summary>
    public static bool Matches(AppInfo a, string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;
        var text = $"{a.Name} {a.Tagline} {a.Description}";
        return query.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(w => text.Contains(w, StringComparison.CurrentCultureIgnoreCase));
    }
}
