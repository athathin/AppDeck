using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace AppDeck.Services;

/// <summary>Which apps run, and opening / closing them.</summary>
internal static class Procs
{
    /// <summary>The running processes of these apps, by exe path. Works for elevated ones too (SenseDeck, CleanDeck): it only asks for
    /// each process's image name, which Windows allows across elevation.</summary>
    public static Dictionary<string, List<int>> Running(IEnumerable<AppInfo> apps)
    {
        var wanted = apps.Where(a => a.Kind != Kind.Phone)
            .GroupBy(a => Path.GetFileNameWithoutExtension(a.Path), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(a => a.Path).ToList(), StringComparer.OrdinalIgnoreCase);
        // an app that starts with Windows as administrator does so from its copy in Program Files: that's the app running too
        var copies = apps.Where(a => a.LogonTask is not null)
            .ToDictionary(a => DeckUpdates.Admin.ProtectedExe(a.LogonTask!), a => a.Path, StringComparer.OrdinalIgnoreCase);
        var result = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                if (!wanted.ContainsKey(p.ProcessName)) continue;
                if (ImagePath(p.Id) is not { } path) continue;
                if (copies.TryGetValue(path, out var home)) path = home;
                if (!result.TryGetValue(path, out var ids)) result[path] = ids = [];
                ids.Add(p.Id);
            }
        }
        return result;
    }

    public static string? ImagePath(int pid)
    {
        var h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            var size = sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString(0, size) : null;
        }
        finally { CloseHandle(h); }
    }

    /// <summary>Opens the app: starts it (a tray app shows its window when it already runs), brings a running window to the front,
    /// or shows a phone app's file in Explorer.</summary>
    public static void Open(AppInfo a, IReadOnlyList<int>? running)
    {
        if (a.Kind == Kind.Phone)
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{a.Path}\"") { UseShellExecute = true });
            return;
        }
        if (a.Kind == Kind.Window && running is { Count: > 0 } && Focus(running)) return;
        Process.Start(new ProcessStartInfo(a.Path, a.OpenArgs ?? "")
        {
            UseShellExecute = true,
            WorkingDirectory = Path.GetDirectoryName(a.Path) ?? ""
        });
    }

    /// <summary>Whether AppDeck can close it: its own quit switch, or a plain window. Tray apps without a quit switch only hide
    /// when their window is closed, so there's no honest Close for them.</summary>
    public static bool CanClose(AppInfo a) => a.QuitArgs is not null || (a.Kind == Kind.Window && !a.Admin);

    /// <summary>Asks the app to exit and waits (up to 20 s) until it's gone.</summary>
    public static async Task CloseAsync(AppInfo a, IReadOnlyList<int> running)
    {
        if (a.QuitArgs is { } quit)
        {
            using var p = Process.Start(new ProcessStartInfo(a.Path, quit) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(a.Path) ?? "" });
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            try { if (p is not null) await p.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { }
        }
        else
        {
            foreach (var id in running)
            {
                try { using var p = Process.GetProcessById(id); p.CloseMainWindow(); } catch { }
            }
        }
        var until = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < until && running.Any(Alive)) await Task.Delay(250);
    }

    private static bool Alive(int id)
    {
        try { using var p = Process.GetProcessById(id); return !p.HasExited; }
        catch { return false; }
    }

    private static bool Focus(IEnumerable<int> ids)
    {
        foreach (var id in ids)
        {
            try
            {
                using var p = Process.GetProcessById(id);
                var w = p.MainWindowHandle;
                if (w == IntPtr.Zero) continue;
                if (IsIconic(w)) ShowWindow(w, 9 /* SW_RESTORE */);
                SetForegroundWindow(w);
                return true;
            }
            catch { }
        }
        return false;
    }

    // ---------- starts with Windows ----------

    /// <summary>A Run entry (this user's or the machine's) that starts this exe, or its logon task.</summary>
    public static bool StartsWithWindows(AppInfo a, IReadOnlySet<string> tasks, IReadOnlyList<string> runCommands) =>
        (a.LogonTask is { } t && tasks.Contains(t)) || runCommands.Any(cmd => cmd.Contains(a.Path, StringComparison.OrdinalIgnoreCase));

    /// <summary>The command lines in this user's and the machine's Run keys.</summary>
    public static List<string> RunCommands()
    {
        var commands = new List<string>();
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using var key = hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
                if (key is null) continue;
                foreach (var name in key.GetValueNames())
                    if (key.GetValue(name) is string cmd) commands.Add(cmd);
            }
            catch { }
        }
        return commands;
    }

    /// <summary>Which of these scheduled tasks exist (schtasks, so it's slow: call once, off the UI thread).</summary>
    public static HashSet<string> Tasks(IEnumerable<string> names)
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in names)
        {
            try
            {
                using var p = Process.Start(new ProcessStartInfo("schtasks.exe", $"/Query /TN \"{n}\"")
                {
                    CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
                })!;
                p.StandardOutput.ReadToEnd();
                p.StandardError.ReadToEnd();
                if (p.WaitForExit(5000) && p.ExitCode == 0) found.Add(n);
            }
            catch { }
        }
        return found;
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr w);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr w, int cmd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr w);
}
