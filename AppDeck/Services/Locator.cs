using System.Diagnostics;
using System.IO;
using System.IO.Enumeration;
using System.Text.RegularExpressions;

namespace AppDeck.Services;

/// <summary>A copy of an app somewhere on this PC.</summary>
internal sealed record Found(string Path, string? Version, DateTime Written);

/// <summary>
/// Finds apps that aren't where AppDeck puts them: quickly, from what Windows knows (Clues: running programs, Start with Windows,
/// shortcuts), or by going through every drive (Search, only when asked for).
/// </summary>
internal static class Locator
{
    private static readonly string Temp = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
    private static readonly string Windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    /// <summary>Folders the search doesn't go into: nothing the user put there, or far too many files.</summary>
    private static readonly HashSet<string> NotInto = new(StringComparer.OrdinalIgnoreCase)
        { "$Recycle.Bin", "System Volume Information", "Windows.old", "node_modules", ".git" };
    /// <summary>What a build leaves behind (.NET, Rust).</summary>
    private static readonly string[] BuildOutput = [@"\bin\Debug\", @"\bin\Release\", @"\obj\", @"\target\debug\", @"\target\release\"];

    /// <summary>Whether the file is named like the app: "GameDeck.exe", or as its release is downloaded ("GameDeck-win-x64 (1).exe").</summary>
    public static bool NameFits(AppInfo a, string file) =>
        Path.GetFileName(file) is var name && name.StartsWith(a.Name, StringComparison.OrdinalIgnoreCase)
        && Regex.IsMatch(name[a.Name.Length..], @"^(-win-x(64|86))?( \(\d+\))?\.exe$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Whether the file really is the app, by the product name in it (its file name doesn't matter).</summary>
    public static bool Is(AppInfo a, string file)
    {
        try { return File.Exists(file) && string.Equals(FileVersionInfo.GetVersionInfo(file).ProductName?.Trim(), a.Name, StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    /// <summary>The program a command line starts, or null.</summary>
    public static string? ExeIn(string command)
    {
        command = Environment.ExpandEnvironmentVariables(command.Trim());
        if (command.StartsWith('"')) return command.IndexOf('"', 1) is > 1 and var end ? command[1..end] : null;
        return Regex.Match(command, @"^.+?\.exe(?=\s|$)", RegexOptions.IgnoreCase) is { Success: true } m ? m.Value : null;
    }

    /// <summary>Places that hold a copy of an app rather than the app: the Recycle Bin, backups, build output, Windows' own folders.</summary>
    public static bool LeftOut(string file) =>
        Path.GetDirectoryName(file) is not { } folder
        || folder.Split('\\').Any(part => NotInto.Contains(part) || part.Contains("backup", StringComparison.OrdinalIgnoreCase))
        || BuildOutput.Any(b => file.Contains(b, StringComparison.OrdinalIgnoreCase))
        || Inside(folder, Windows) || Inside(folder, Temp);

    private static bool Inside(string folder, string parent) =>
        folder.StartsWith(parent, StringComparison.OrdinalIgnoreCase) && (folder.Length == parent.Length || folder[parent.Length] == '\\');

    /// <summary>Which of these files are which app, each place once, the highest version first. Apps that aren't among them are left out.</summary>
    public static Dictionary<string, List<Found>> Match(IEnumerable<AppInfo> apps, IEnumerable<string> files)
    {
        var all = files.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var result = new Dictionary<string, List<Found>>();
        foreach (var a in apps)
        {
            if (a.Kind == Kind.Phone) continue;
            var found = Sorted(all.Where(f => NameFits(a, f)).Select(f => Check(a, f)).OfType<Found>());
            if (found.Count > 0) result[a.Id] = found;
        }
        return result;
    }

    private static List<Found> Sorted(IEnumerable<Found> found) =>
        found.OrderByDescending(f => System.Version.TryParse(f.Version, out var v) ? v : new Version()).ThenByDescending(f => f.Written).ToList();

    /// <summary>The copy at this place when it is the app; null for anything else.</summary>
    private static Found? Check(AppInfo a, string file) => LeftOut(file) || IsAdminCopy(a, file) || !Is(a, file) ? null : At(a, file);

    /// <summary>What AppDeck shows about a file that is the app.</summary>
    public static Found At(AppInfo a, string file)
    {
        var written = Catalog.Written(file);
        return new Found(file, Catalog.Version(a with { Path = file }, written), written ?? default);
    }

    /// <summary>The copy in Program Files that starts with Windows as administrator (SenseDeck): made by the app, not the app.</summary>
    private static bool IsAdminCopy(AppInfo a, string file) =>
        a.LogonTask is { } task && string.Equals(file, DeckUpdates.Admin.ProtectedExe(task), StringComparison.OrdinalIgnoreCase);

    // ---------- quickly ----------

    /// <summary>The copies of these apps that Windows knows of, by app id (a moment's work, off the UI thread).</summary>
    public static Dictionary<string, List<Found>> Clues(IReadOnlyList<AppInfo> apps)
    {
        var files = new List<string>();
        void Try(string what, Action look) { try { look(); } catch (Exception e) { Log.Write(e, "Locate: " + what); } }
        Try("running programs", () => files.AddRange(RunningExes(apps)));
        Try("Start with Windows", () => files.AddRange(Procs.RunCommands().Select(ExeIn).OfType<string>()));
        Try("admin copies", () => files.AddRange(apps.Select(a => a.LogonTask).OfType<string>().Select(MadeFrom).OfType<string>()));
        foreach (var (folder, deep) in ShortcutFolders()) Try("shortcuts", () => files.AddRange(ShortcutTargets(folder, deep)));
        return Match(apps, files);
    }

    /// <summary>Where the app lies whose copy in Program Files starts with Windows (the app writes it down next to the copy).</summary>
    private static string? MadeFrom(string task)
    {
        var note = Path.Combine(DeckUpdates.Admin.ProtectedFolder(task), "installed-from.txt");
        return File.Exists(note) ? File.ReadAllText(note).Trim() : null;
    }

    private static IEnumerable<string> RunningExes(IReadOnlyList<AppInfo> apps)
    {
        foreach (var p in Process.GetProcesses())
            using (p)
                if (apps.Any(a => NameFits(a, p.ProcessName + ".exe")) && Procs.ImagePath(p.Id) is { } path) yield return path;
    }

    private static IEnumerable<(string Folder, bool Deep)> ShortcutFolders()
    {
        static string At(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
        yield return (At(Environment.SpecialFolder.DesktopDirectory), false);
        yield return (At(Environment.SpecialFolder.CommonDesktopDirectory), false);
        yield return (At(Environment.SpecialFolder.StartMenu), true);
        yield return (At(Environment.SpecialFolder.CommonStartMenu), true);
        yield return (Path.Combine(At(Environment.SpecialFolder.ApplicationData), @"Microsoft\Internet Explorer\Quick Launch\User Pinned"), true);   // the taskbar's
    }

    private static IEnumerable<string> ShortcutTargets(string folder, bool deep) =>
        !Directory.Exists(folder) ? []
            : Directory.EnumerateFiles(folder, "*.lnk", new EnumerationOptions { RecurseSubdirectories = deep, IgnoreInaccessible = true })
                .Select(DeckUpdates.Shortcuts.Target).OfType<string>();

    // ---------- thoroughly ----------

    /// <summary>The drives a search goes through: the ones in the PC and USB ones, not network drives.</summary>
    public static List<string> Drives() =>
        DriveInfo.GetDrives().Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable && d.IsReady).Select(d => d.Name).ToList();

    /// <summary>
    /// Goes through these folders, all at the same time (each its own drive), for copies of the app. Tells of each folder it goes into and
    /// each copy as it finds it (from several threads). Cancelled: what was found until then.
    /// </summary>
    public static List<Found> Search(AppInfo app, IEnumerable<string> roots, Action<string> onFolder, Action<Found> onFound, CancellationToken cancel)
    {
        var all = new List<Found>();
        Parallel.ForEach(roots.Where(Directory.Exists), root =>
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            var files = new FileSystemEnumerable<string>(root, (ref FileSystemEntry e) => e.ToFullPath(), options)
            {
                ShouldIncludePredicate = (ref FileSystemEntry e) =>
                    !e.IsDirectory && e.FileName.StartsWith(app.Name, StringComparison.OrdinalIgnoreCase) && e.FileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase),
                ShouldRecursePredicate = (ref FileSystemEntry e) =>
                {
                    cancel.ThrowIfCancellationRequested();
                    var folder = e.ToFullPath();
                    if (NotInto.Contains(Path.GetFileName(folder)) || Inside(folder, Windows) || Inside(folder, Temp)) return false;
                    onFolder(folder);
                    return true;
                }
            };
            try
            {
                foreach (var file in files)
                {
                    if (!NameFits(app, file) || Check(app, file) is not { } found) continue;
                    lock (all) all.Add(found);
                    onFound(found);
                }
            }
            catch (OperationCanceledException) { }
            catch (IOException e) { Log.Write(e, "Locate: " + root); }   // a drive taken out halfway
        });
        return Sorted(all);
    }
}
