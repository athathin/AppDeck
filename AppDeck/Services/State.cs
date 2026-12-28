using System.IO;
using System.Text.Json;

namespace AppDeck.Services;

internal enum SortBy { Name, Updated, Opened }

internal sealed class AppState
{
    /// <summary>When it was last opened from AppDeck.</summary>
    public DateTime? LastOpened { get; set; }
    /// <summary>The exe's write time the user has seen (opened, or first found): a newer one shows "New build".</summary>
    public DateTime? SeenWrite { get; set; }
    /// <summary>Installed somewhere else than its usual place (the install dialog's folder): the exe's full path.</summary>
    public string? InstallPath { get; set; }
    /// <summary>Found, or pointed at by the user, somewhere AppDeck didn't put it (Locate…): the exe's full path. Apart from
    /// InstallPath, because Uninstall removes the whole folder of that one.</summary>
    public string? LocatedPath { get; set; }
    /// <summary>Shown first, before the others ("Pin to top").</summary>
    public bool Pinned { get; set; }
    /// <summary>Left out of the list ("Hide app"); the footer's "Hidden apps" brings it back.</summary>
    public bool Hidden { get; set; }
    /// <summary>Extra command-line arguments for Open ("Launch options…").</summary>
    public string? LaunchArgs { get; set; }
}

internal sealed class Saved
{
    public Dictionary<string, AppState> Apps { get; set; } = [];
    public SortBy Sort { get; set; } = SortBy.Name;
    /// <summary>The phone picked when more than one is connected (adb serial).</summary>
    public string? PhoneSerial { get; set; }
    /// <summary>The folder new installs go into (the install dialog's choice); null = Catalog.AppsRoot.</summary>
    public string? InstallRoot { get; set; }
}

/// <summary>What AppDeck remembers (state.json in its data folder): sort order, and per app when it was opened and which build was seen.</summary>
internal static class State
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static Saved? _saved;

    public static Saved Current => _saved ??= Load();

    private static Saved Load()
    {
        try
        {
            if (File.Exists(Paths.State)) return DeckUpdates.SafeFile.Load(Paths.State, f => JsonSerializer.Deserialize<Saved>(File.ReadAllText(f), Json)) ?? new();
        }
        catch (Exception e)
        {
            Log.Write(e, "State load");
        }
        return new();
    }

    public static void Save()
    {
        try
        {
            var temp = Paths.State + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(Current, Json));
            File.Move(temp, Paths.State, overwrite: true);
        }
        catch (Exception e) { Log.Write(e, "State save"); }
    }

    public static AppState For(string id)
    {
        if (!Current.Apps.TryGetValue(id, out var s)) Current.Apps[id] = s = new AppState();
        return s;
    }

    /// <summary>
    /// A build newer than the one seen. The first time an app is seen its build counts as seen (nothing is "new" on day one).
    /// Returns whether the state changed (to save).
    /// </summary>
    public static bool IsNewBuild(AppState s, DateTime? written, out bool changed)
    {
        changed = false;
        if (written is not { } w) return false;
        if (s.SeenWrite is null) { s.SeenWrite = w; changed = true; return false; }
        return w > s.SeenWrite.Value.AddSeconds(1);
    }
}

internal static class Paths
{
    public static string Data { get; } = Init();

    private static string Init()
    {
        var dir = Environment.GetEnvironmentVariable("APPDECK_DATA") is { Length: > 0 } d ? d
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Brand.Name);
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static string State => Path.Combine(Data, "state.json");
    public static string ErrorLog => Path.Combine(Data, "error.log");
    public static string QuitRequest => Path.Combine(Data, "quit.request");
    /// <summary>"AppDeck.exe --uninstall Name" (an app's own Uninstall button) for the AppDeck already running.</summary>
    public static string UninstallRequest => Path.Combine(Data, "uninstall.request");
}

internal static class Log
{
    private static readonly object Gate = new();

    public static void Write(string line)
    {
        try
        {
            lock (Gate)
            {
                var info = new FileInfo(Paths.ErrorLog);
                if (info.Exists && info.Length > 512 * 1024) File.Delete(Paths.ErrorLog);
                File.AppendAllText(Paths.ErrorLog, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {line}{Environment.NewLine}");
            }
        }
        catch { }
    }

    public static void Write(Exception e, string where) => Write($"{where}: {e.GetType().Name}: {e.Message}");
}
