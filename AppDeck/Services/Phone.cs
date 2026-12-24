using System.Text.RegularExpressions;

namespace AppDeck.Services;

internal sealed record Device(string Serial, string Model, bool Ready);

/// <summary>What one phone has of an app: its version there (null = not installed).</summary>
internal sealed record OnPhone(string? Name, long Code);

/// <summary>The phone over USB (adb): which one is connected, which of the suite's apps it has and at which version,
/// installing and removing APKs.</summary>
internal static partial class Phone
{
    /// <summary>The connected devices ("unauthorized" ones too: the phone is asking to allow USB debugging).</summary>
    public static List<Device> Devices()
    {
        var list = new List<Device>();
        if (Tools.Adb is not { } adb) return list;
        var (code, output) = Tools.Run(adb, ["devices", "-l"], TimeSpan.FromSeconds(15));
        if (code != 0) return list;
        foreach (var line in output.Split('\n').Skip(1))
        {
            var parts = line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;
            var model = parts.FirstOrDefault(p => p.StartsWith("model:"))?[6..].Replace('_', ' ') ?? parts[0];
            list.Add(new Device(parts[0], model, parts[1] == "device"));
        }
        return list;
    }

    /// <summary>The installed version of each package on the phone, in one adb call.</summary>
    public static Dictionary<string, OnPhone> Installed(string serial, IEnumerable<string> packages)
    {
        var result = new Dictionary<string, OnPhone>(StringComparer.Ordinal);
        var list = packages.Distinct().Where(IsPackage).ToList();
        if (Tools.Adb is not { } adb || list.Count == 0) return result;
        var script = string.Join("; ", list.Select(p => $"echo @{p}; dumpsys package {p} | grep -E 'versionCode=|versionName='"));
        var (code, output) = Tools.Run(adb, ["-s", serial, "shell", script], TimeSpan.FromSeconds(20));
        if (code != 0) return result;
        return ParseInstalled(output);
    }

    /// <summary>Reads the "@package" + dumpsys lines; the first versionCode/versionName after each marker is the installed one.</summary>
    internal static Dictionary<string, OnPhone> ParseInstalled(string output)
    {
        var result = new Dictionary<string, OnPhone>(StringComparer.Ordinal);
        string? current = null;
        string? name = null;
        long code = 0;
        void Flush()
        {
            if (current is not null && (name is not null || code > 0)) result[current] = new OnPhone(name, code);
        }
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith('@')) { Flush(); current = line[1..]; name = null; code = 0; continue; }
            if (current is null) continue;
            if (code == 0 && CodeRx().Match(line) is { Success: true } c) code = long.Parse(c.Groups[1].Value);
            if (name is null && NameRx().Match(line) is { Success: true } n) name = n.Groups[1].Value;
        }
        Flush();
        return result;
    }

    /// <summary>adb install -r. Returns null when it worked, else what went wrong in words.</summary>
    public static string? Install(string serial, string apk, Action<string> line)
    {
        if (Tools.Adb is not { } adb) return "adb isn't installed (Android SDK platform-tools).";
        var (code, output) = Tools.Run(adb, ["-s", serial, "install", "-r", apk], TimeSpan.FromMinutes(5));
        foreach (var l in output.Split('\n', StringSplitOptions.RemoveEmptyEntries)) line(l.TrimEnd());
        if (code == 0 && output.Contains("Success")) return null;
        if (output.Contains("INSTALL_FAILED_UPDATE_INCOMPATIBLE"))
            return "The phone has a copy signed with another key. Remove it from the phone first (its data on the phone goes with it), then install.";
        if (output.Contains("INSTALL_FAILED_VERSION_DOWNGRADE"))
            return "The phone has a newer version than this APK.";
        if (code == -1) return "adb took too long. Is the phone unlocked and still connected?";
        return "adb install failed: " + (output.Split('\n').LastOrDefault(l => l.Trim().Length > 0)?.Trim() ?? $"exit code {code}");
    }

    public static string? Uninstall(string serial, string package, Action<string> line)
    {
        if (!IsPackage(package)) return $"\"{package}\" isn't an Android package name.";
        if (Tools.Adb is not { } adb) return "adb isn't installed (Android SDK platform-tools).";
        var (code, output) = Tools.Run(adb, ["-s", serial, "uninstall", package], TimeSpan.FromMinutes(2));
        foreach (var l in output.Split('\n', StringSplitOptions.RemoveEmptyEntries)) line(l.TrimEnd());
        return code == 0 && output.Contains("Success") ? null : "adb uninstall failed: " + output.Trim();
    }

    /// <summary>An Android package name ("com.athathin.tapdeck"). The phone's shell reads it as part of a command, and a new app's
    /// comes from its project's files, so anything else is left out.</summary>
    internal static bool IsPackage(string name) => PackageRx().IsMatch(name);

    [GeneratedRegex(@"\A[A-Za-z][A-Za-z0-9_]*(\.[A-Za-z][A-Za-z0-9_]*)+\z")] private static partial Regex PackageRx();
    [GeneratedRegex(@"versionCode=(\d+)")] private static partial Regex CodeRx();
    [GeneratedRegex(@"versionName=(\S+)")] private static partial Regex NameRx();
}
