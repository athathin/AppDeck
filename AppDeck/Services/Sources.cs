using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace AppDeck.Services;

/// <summary>What an app's project holds: its version (the .csproj's &lt;Version&gt;, the Gradle versionName) and when its code last
/// changed (the newest source file: commits made after a build don't count, edits do). Cached, so a check every 2 s costs
/// almost nothing.</summary>
internal static partial class Sources
{
    private static readonly ConcurrentDictionary<(string, DateTime), object?> Cache = new();

    public static (string? Version, DateTime? Changed) Read(AppInfo a)
    {
        if (a.Source is not { } source) return (null, null);
        if (a.Kind == Kind.Phone)
        {
            var gradle = Path.Combine(source, "app", "build.gradle.kts");
            return (Gradle(gradle)?.Name, CodeChanged(Path.Combine(source, "app")));
        }
        return (CsprojVersion(source), CodeChanged(Path.GetDirectoryName(source)!));
    }

    private static readonly HashSet<string> CodeFiles = new(StringComparer.OrdinalIgnoreCase)
        { ".cs", ".xaml", ".csproj", ".kt", ".kts", ".java", ".xml", ".json", ".png", ".ico", ".svg", ".webp", ".ttf", ".props", ".manifest" };
    private static readonly HashSet<string> NotCode = new(StringComparer.OrdinalIgnoreCase) { "bin", "obj", "build", ".gradle", ".git", ".vs", ".idea", "test", "androidTest" };
    private static readonly ConcurrentDictionary<string, (DateTime Read, DateTime? Newest)> Changed = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The newest write time of the code in a folder (not bin/obj/build output, not tests), looked at again every 20 s.</summary>
    public static DateTime? CodeChanged(string folder)
    {
        if (Changed.TryGetValue(folder, out var c) && DateTime.UtcNow - c.Read < TimeSpan.FromSeconds(20)) return c.Newest;
        DateTime? newest = null;
        try
        {
            var todo = new Stack<DirectoryInfo>();
            todo.Push(new DirectoryInfo(folder));
            while (todo.Count > 0)
            {
                var dir = todo.Pop();
                if (!dir.Exists) continue;
                foreach (var f in dir.EnumerateFiles())
                    if (CodeFiles.Contains(f.Extension) && (newest is null || f.LastWriteTimeUtc > newest)) newest = f.LastWriteTimeUtc;
                foreach (var d in dir.EnumerateDirectories())
                    if (!NotCode.Contains(d.Name) && !d.Name.EndsWith(".Tests", StringComparison.OrdinalIgnoreCase)) todo.Push(d);
            }
        }
        catch (Exception e) { Log.Write(e, "Code scan " + folder); }
        Changed[folder] = (DateTime.UtcNow, newest);
        return newest;
    }

    public static string? CsprojVersion(string csproj) => Cached(csproj, () =>
    {
        // the first, unconditional <Version> (a beta block may not set one, but be safe)
        var m = VersionTag().Match(File.ReadAllText(csproj));
        return m.Success ? m.Groups[1].Value.Trim() : null;
    }) as string;

    public sealed record ApkInfo(string? Name, long Code, string? Package);

    /// <summary>versionName / versionCode / applicationId from app\build.gradle.kts (the literal ones: GameDeck's test overrides
    /// are "x ?: 7" with the real value last on the line).</summary>
    public static ApkInfo? Gradle(string gradleFile) => Cached(gradleFile, () =>
    {
        var text = File.ReadAllText(gradleFile);
        string? name = null, package = null;
        long code = 0;
        foreach (var line in text.Split('\n'))
        {
            var t = line.Trim();
            if (name is null && t.StartsWith("versionName") && Quoted().Matches(t) is { Count: > 0 } q) name = q[^1].Groups[1].Value;
            else if (code == 0 && t.StartsWith("versionCode") && Number().Matches(t) is { Count: > 0 } n) code = long.Parse(n[^1].Value);
            else if (package is null && t.StartsWith("applicationId ") && Quoted().Match(t) is { Success: true } p) package = p.Groups[1].Value;
            else if (package is null && t.StartsWith("applicationId=") && Quoted().Match(t) is { Success: true } p2) package = p2.Groups[1].Value;
        }
        return new ApkInfo(name, code, package);
    }) as ApkInfo;

    public static string? GradlePackage(string project) => Gradle(Path.Combine(project, "app", "build.gradle.kts"))?.Package;

    /// <summary>The APK's own versionName / versionCode / package, from the SDK's aapt2 ("dump badging"). Cached per build.</summary>
    public static ApkInfo? ApkVersion(string apk) => Cached(apk, () =>
    {
        if (Tools.Aapt2 is not { } aapt) return null;
        var (code, output) = Tools.Run(aapt, ["dump", "badging", apk], TimeSpan.FromSeconds(20));
        if (code != 0) return null;
        var m = Badging().Match(output);
        return m.Success ? new ApkInfo(m.Groups["name"].Value, long.Parse(m.Groups["code"].Value), m.Groups["pkg"].Value) : null;
    }) as ApkInfo;

    private static object? Cached(string file, Func<object?> read)
    {
        try
        {
            if (!File.Exists(file)) return null;
            var key = (file.ToLowerInvariant(), File.GetLastWriteTimeUtc(file));
            return Cache.GetOrAdd(key, _ =>
            {
                try { return read(); }
                catch (Exception e) { Log.Write(e, "Read " + file); return null; }
            });
        }
        catch { return null; }
    }

    [GeneratedRegex(@"<Version>([^<]+)</Version>")] private static partial Regex VersionTag();
    [GeneratedRegex("\"([^\"]+)\"")] private static partial Regex Quoted();
    [GeneratedRegex(@"\b\d+\b")] private static partial Regex Number();
    [GeneratedRegex(@"package: name='(?<pkg>[^']+)' versionCode='(?<code>\d+)' versionName='(?<name>[^']*)'")] private static partial Regex Badging();
}

/// <summary>The outside programs AppDeck uses: dotnet (to publish), the Android SDK's adb and aapt2, and the JDK for Gradle.</summary>
internal static class Tools
{
    private static readonly string Sdk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Android", "Sdk");

    public static string? Dotnet => First(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe"));
    public static string? Adb => First(Path.Combine(Sdk, "platform-tools", "adb.exe"));

    /// <summary>aapt2 from the newest build-tools.</summary>
    public static string? Aapt2 { get; } = Newest(Path.Combine(Sdk, "build-tools"), "aapt2.exe");

    /// <summary>The JDK Gradle builds with: JAVA_HOME if set, else the newest Eclipse Adoptium JDK.</summary>
    public static string? JavaHome
    {
        get
        {
            if (Environment.GetEnvironmentVariable("JAVA_HOME") is { Length: > 0 } j && Directory.Exists(j)) return j;
            var adoptium = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Eclipse Adoptium");
            if (!Directory.Exists(adoptium)) return null;
            return Directory.EnumerateDirectories(adoptium, "jdk-*").OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault(d => File.Exists(Path.Combine(d, "bin", "java.exe")));
        }
    }

    private static string? First(string path) => File.Exists(path) ? path : null;

    private static string? Newest(string root, string file)
    {
        try
        {
            if (!Directory.Exists(root)) return null;
            return Directory.EnumerateDirectories(root)
                .Select(d => (Dir: d, V: System.Version.TryParse(Path.GetFileName(d), out var v) ? v : new System.Version()))
                .OrderByDescending(x => x.V).Select(x => Path.Combine(x.Dir, file)).FirstOrDefault(File.Exists);
        }
        catch { return null; }
    }

    /// <summary>Runs a tool with no window and returns its exit code and output (stdout + stderr). -1 on timeout.</summary>
    public static (int Code, string Output) Run(string exe, IEnumerable<string> args, TimeSpan timeout)
    {
        // (an argument list: .NET quotes each one, so nothing in a path or name can turn into another argument)
        using var p = Process.Start(new ProcessStartInfo(exe, args)
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8
        })!;
        var err = p.StandardError.ReadToEndAsync();
        var output = p.StandardOutput.ReadToEndAsync();
        if (!p.WaitForExit((int)timeout.TotalMilliseconds))
        {
            try { p.Kill(entireProcessTree: true); } catch { }
            return (-1, "");
        }
        return (p.ExitCode, output.Result + err.Result);
    }
}
