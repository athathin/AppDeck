using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace AppDeck.Services;

/// <summary>
/// Uninstalling a PC app: everything it put on the PC that points at its exe (Start with Windows, right-click menus, its
/// notification name, shortcuts, its logon task), then its folder and, if asked, its data. Nothing is destroyed: registry keys
/// are exported to .reg files first (double-click one to put it back), files and folders go to the Recycle Bin. A README in
/// the backup folder lists it all.
/// </summary>
internal static class Cleanup
{
    /// <summary>HKCU\Software\Classes branches that are huge and never hold these apps' entries.</summary>
    private static readonly HashSet<string> SkipBranches = new(StringComparer.OrdinalIgnoreCase)
        { "CLSID", "Interface", "TypeLib", "WOW6432Node", "Local Settings", "Extensions", "ActivatableClasses", "PackagedCom" };

    private const string ExplorerButton = @"CLSID\{52205fd8-5dfb-447d-801a-d0b52f2e83e1}";

    public static async Task Uninstall(Job job, bool deleteData, bool mayEnd)
    {
        var a = job.App;
        var exe = a.Path;
        var remove = ToRemove(a, State.For(a.Id).InstallPath);   // (first: when it may not be removed, nothing is touched)
        await Work.Stop(job, mayEnd);

        var backup = Path.Combine(Paths.Data, "Uninstalled", $"{a.Name} {DateTime.Now:yyyy-MM-dd HHmmss}");
        Directory.CreateDirectory(backup);
        var notes = new List<string>();
        var regFile = 0;
        string Export(string key)
        {
            var file = Path.Combine(backup, $"{++regFile:00}.reg");
            var (code, _) = Tools.Run("reg.exe", ["export", key, file, "/y"], TimeSpan.FromSeconds(30));
            if (code != 0) throw new WorkFailed($"Couldn't back up {key}, so nothing was removed from the registry.");
            return file;
        }

        if (a.CleanUpArgs is not null) job.Say($"{a.Name} cleans up after itself…");
        if (CleansUp(a) is { } cleaned) notes.Add(cleaned);

        // Start with Windows (this user's Run key)
        job.Say("Removing Start with Windows…");
        using (var run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true))
        {
            var names = run?.GetValueNames().Where(n => run.GetValue(n) is string cmd && cmd.Contains(exe, StringComparison.OrdinalIgnoreCase)).ToList() ?? [];
            if (names.Count > 0)
            {
                var file = Export(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Run");
                foreach (var n in names)
                {
                    try { run!.DeleteValue(n, false); } catch (Exception e) { job.Line($"Run value {n}: {e.Message}"); }
                    // security software can refuse this (or pretend it worked): look again
                    using var check = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
                    notes.Add(check?.GetValue(n) is null
                        ? $"Start with Windows value \"{n}\" (whole Run key saved in {Path.GetFileName(file)})"
                        : $"Start with Windows value \"{n}\" could NOT be removed (something on this PC blocks it): turn it off in Task Manager › Startup apps.");
                }
            }
        }

        // right-click menus, "Send to phone", toast names, …
        job.Say("Removing its right-click menus and other registry entries…");
        var found = Find(exe, a.Name);
        foreach (var (key, value) in found)
        {
            var full = @"HKCU\Software\Classes\" + key;
            var file = Export(full);
            if (value is null)
            {
                try { Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\" + key, throwOnMissingSubKey: false); }
                catch (Exception e) { job.Line($"{full}: {e.Message}"); }
                using var check = Registry.CurrentUser.OpenSubKey(@"Software\Classes\" + key);
                notes.Add(check is null ? $"{full} (saved in {Path.GetFileName(file)})" : $"{full} could NOT be removed.");
            }
            else
            {
                using var k = Registry.CurrentUser.OpenSubKey(@"Software\Classes\" + key, writable: true);
                k?.DeleteValue(value, false);
                notes.Add($"{full} › {(value.Length == 0 ? "(Default)" : value)} (key saved in {Path.GetFileName(file)})");
            }
            job.Line("Removed " + full);
        }
        if (found.Count > 0) SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, IntPtr.Zero, IntPtr.Zero);

        // shortcuts to it: Start menu, desktop, Startup folder
        job.Say("Removing its shortcuts…");
        foreach (var root in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
                     Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
                 })
        {
            foreach (var lnk in LinksIn(root, root.EndsWith("Desktop", StringComparison.OrdinalIgnoreCase) ? SearchOption.TopDirectoryOnly : SearchOption.AllDirectories))
            {
                if (!string.Equals(DeckUpdates.Shortcuts.Target(lnk), exe, StringComparison.OrdinalIgnoreCase)) continue;
                if (Recycle(lnk)) { notes.Add($"Shortcut {lnk} (in the Recycle Bin)"); job.Line("Removed " + lnk); }
            }
        }

        // a logon task (SenseDeck starts as admin through one): removing it needs admin, so Windows asks
        // (with it goes the copy in Program Files that the task starts)
        if (a.LogonTask is { } task && (Procs.Tasks([task]).Count > 0 || Directory.Exists(DeckUpdates.Admin.ProtectedFolder(task))))
        {
            job.Say("Removing its logon task (Windows asks for admin)…");
            var copy = DeckUpdates.Admin.ProtectedFolder(task);
            var xml = Path.Combine(backup, task + ".task.xml");
            var (code, output) = Tools.Run("schtasks.exe", ["/Query", "/TN", task, "/XML"], TimeSpan.FromSeconds(20));
            if (code == 0) File.WriteAllText(xml, output, Encoding.Unicode);
            try
            {
                using var p = Process.Start(new ProcessStartInfo(DeckUpdates.Admin.SystemExe("cmd.exe"),
                    $"/d /s /c \"\"{DeckUpdates.Admin.SystemExe("schtasks.exe")}\" /Delete /TN \"{task}\" /F & rmdir /s /q \"{copy}\"\"") { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
                p?.WaitForExit(30000);
                notes.Add(Procs.Tasks([task]).Count == 0
                    ? $"Logon task \"{task}\" (saved as {Path.GetFileName(xml)}: schtasks /Create /TN \"{task}\" /XML \"{xml}\" as admin puts it back)"
                    : $"Logon task \"{task}\" could NOT be removed: delete it in Task Scheduler.");
                if (Directory.Exists(copy)) notes.Add($"{copy} could NOT be removed: delete it yourself.");
            }
            catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1223)
            {
                notes.Add($"Logon task \"{task}\" was kept (the admin prompt was cancelled): delete it in Task Scheduler.");
            }
        }

        job.Say(a.Located ? "Moving it to the Recycle Bin…" : "Moving its folder to the Recycle Bin…");
        if (!Recycle(remove)) throw new WorkFailed($"Couldn't move {remove} to the Recycle Bin (is {(a.Located ? "it" : "a file in it")} open?).");
        notes.Add($"{(a.Located ? "Program" : "Folder")} {remove} (in the Recycle Bin)");

        if (deleteData && a.DataDir is { } data && Directory.Exists(data))
        {
            job.Say("Moving its data to the Recycle Bin…");
            if (IsOwnData(data) && Recycle(data))
                notes.Add($"Data {data} (in the Recycle Bin)");
            else notes.Add($"Data {data} could NOT be removed.");
        }

        File.WriteAllText(Path.Combine(backup, "README.txt"),
            $"{a.Name} was uninstalled by {Brand.Name} on {DateTime.Now:yyyy-MM-dd HH:mm}.{Environment.NewLine}{Environment.NewLine}" +
            "Removed:" + Environment.NewLine + string.Join(Environment.NewLine, notes.Select(n => "- " + n)) + Environment.NewLine + Environment.NewLine +
            $"To put it back: restore the {(a.Located ? "program" : "folder")} from the Recycle Bin (or install it again from AppDeck) and double-click the .reg files here." +
            Environment.NewLine);
        foreach (var n in notes) job.Line("- " + n);
        job.Line("Backup: " + backup);
    }

    /// <summary>Lets the app undo what only it knows of (BarDeck: Claude Code's status line). What it did, for the notes; null when it has nothing like that.</summary>
    internal static string? CleansUp(AppInfo a)
    {
        if (a.CleanUpArgs is not { } args) return null;
        try { if (Tools.Run(a.Path, args.Split(' '), TimeSpan.FromSeconds(30)).Code == 0) return $"What {a.Name} had set in other programs (undone by itself)"; }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException) { }
        return $"What {a.Name} had set in other programs could NOT be undone.";
    }

    /// <summary>What goes to the Recycle Bin: its folder, when that is one of its own inside Apps (never Apps itself, Android or Share) or
    /// the one AppDeck made for it in the folder picked when installing it. Of a located app only its exe: the folder around it can
    /// hold anything (GameDeck in the root of a drive).</summary>
    internal static string ToRemove(AppInfo a, string? installPath)
    {
        if (a.Located) return a.Path;
        var folder = Path.GetDirectoryName(a.Path)!;
        var chosen = string.Equals(installPath, a.Path, StringComparison.OrdinalIgnoreCase)
                     && Path.GetDirectoryName(folder) is { } placedRoot && IsOwnFolder(folder, placedRoot);
        return chosen || IsOwnFolder(folder, Catalog.AppsRoot) ? folder
            : throw new WorkFailed($"{folder} isn't an app folder inside {Catalog.AppsRoot}: not removed.");
    }

    /// <summary>A folder directly inside the given root, not one of the shared ones.</summary>
    internal static bool IsOwnFolder(string folder, string root)
    {
        var full = Path.GetFullPath(folder).TrimEnd('\\');
        var parent = Path.GetDirectoryName(full);
        var name = Path.GetFileName(full);
        return parent is not null && string.Equals(parent, Path.GetFullPath(root).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
               && !string.Equals(name, "Android", StringComparison.OrdinalIgnoreCase) && !string.Equals(name, "Share", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A data folder of its own in %AppData% or %LocalAppData%.</summary>
    internal static bool IsOwnData(string data) => IsOwnFolder(data, Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData))
        || IsOwnFolder(data, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    /// <summary>The keys (and lone values) under HKCU\Software\Classes that belong to this exe: (key, null) = remove the key,
    /// (key, value) = remove only that value.</summary>
    public static List<(string Key, string? Value)> Find(string exe, string appName, string root = @"Software\Classes")
    {
        var hits = new List<(string Key, string? Value)>();
        using var classes = Registry.CurrentUser.OpenSubKey(root);
        if (classes is null) return hits;
        Walk(classes, "", 0, exe, hits);
        // (of the skipped branches, only the entry behind File Explorer's taskbar button can be an app's: FileDeck's)
        using (var button = classes.OpenSubKey(ExplorerButton)) if (button is not null) Walk(button, ExplorerButton, 1, exe, hits);
        return Owners(hits, appName);
    }

    private static void Walk(RegistryKey key, string path, int depth, string exe, List<(string, string?)> hits)
    {
        try
        {
            foreach (var name in key.GetValueNames())
                if (key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string s && s.Contains(exe, StringComparison.OrdinalIgnoreCase))
                    hits.Add((path, name));
            if (depth >= 8) return;
            foreach (var sub in key.GetSubKeyNames())
            {
                if (depth == 0 && SkipBranches.Contains(sub)) continue;
                using var child = key.OpenSubKey(sub);
                if (child is not null) Walk(child, path.Length == 0 ? sub : path + "\\" + sub, depth + 1, exe, hits);
            }
        }
        catch { }
    }

    /// <summary>What to remove for each place the exe was found: the menu entry (the first "shell\Verb" in the path, so a
    /// cascading menu goes as a whole), the app's notification name (AppUserModelId\X), its own top-level key (one named after
    /// the app, like "PackDeck.zip"), else only the value.</summary>
    internal static List<(string Key, string? Value)> Owners(IEnumerable<(string Key, string? Value)> hits, string appName)
    {
        var result = new List<(string Key, string? Value)>();
        foreach (var (key, value) in hits)
        {
            var parts = key.Split('\\');
            string? owner = null;
            var shell = Array.FindIndex(parts, p => p.Equals("shell", StringComparison.OrdinalIgnoreCase));
            if (shell >= 0 && shell + 1 < parts.Length) owner = string.Join('\\', parts[..(shell + 2)]);
            else if (parts.Length >= 2 && parts[0].Equals("AppUserModelId", StringComparison.OrdinalIgnoreCase)) owner = string.Join('\\', parts[..2]);
            else if (parts[0].Contains(appName, StringComparison.OrdinalIgnoreCase)) owner = parts[0];
            else if (parts.Length >= 2 && parts[0].Equals("Applications", StringComparison.OrdinalIgnoreCase)) owner = string.Join('\\', parts[..2]);
            result.Add(owner is not null ? (owner, null) : (key, value));
        }
        // a key inside another one that goes anyway isn't listed again
        var keys = result.Where(r => r.Value is null).Select(r => r.Key).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return result.Distinct()
            .Where(r => !keys.Any(k => !string.Equals(k, r.Key, StringComparison.OrdinalIgnoreCase) && r.Key.StartsWith(k + "\\", StringComparison.OrdinalIgnoreCase))
                        && !(r.Value is not null && keys.Contains(r.Key, StringComparer.OrdinalIgnoreCase)))
            .ToList();
    }

    private static IEnumerable<string> LinksIn(string root, SearchOption depth)
    {
        try { return Directory.Exists(root) ? Directory.EnumerateFiles(root, "*.lnk", depth).ToList() : []; }
        catch { return []; }
    }

    /// <summary>Moves a file or folder to the Recycle Bin (silently). False if it's still there afterwards.</summary>
    public static bool Recycle(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return true;
        var op = new SHFILEOPSTRUCT
        {
            wFunc = 3, // FO_DELETE
            pFrom = path + "\0\0",
            fFlags = 0x0040 | 0x0010 | 0x0004 | 0x0400 | 0x4000 // ALLOWUNDO | NOCONFIRMATION | SILENT | NOERRORUI | WANTNUKEWARNING (asks before deleting for good)
        };
        var result = SHFileOperation(ref op);
        return result == 0 && !op.fAnyOperationsAborted && !File.Exists(path) && !Directory.Exists(path);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHFileOperation(ref SHFILEOPSTRUCT op);
    [DllImport("shell32.dll")] private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
}
