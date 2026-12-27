using System.Diagnostics;
using System.IO;
using System.Text;

namespace AppDeck.Services;

/// <summary>One thing AppDeck is doing for an app (building, installing, removing), with everything the tools printed.</summary>
internal sealed class Job(AppInfo app, string what)
{
    private readonly StringBuilder _log = new();
    private readonly object _gate = new();

    public AppInfo App { get; } = app;
    /// <summary>"Updating", "Installing on the phone", …</summary>
    public string What { get; } = what;
    public string Step { get; private set; } = "Waiting for the job before it…";
    public bool Done { get; private set; }
    public string? Error { get; private set; }
    public DateTime Started { get; } = DateTime.Now;
    public string? LogFile { get; private set; }

    /// <summary>Called (on any thread) when the step or the state changed.</summary>
    public event Action? Changed;

    public string Text { get { lock (_gate) return _log.ToString(); } }

    public void Say(string step)
    {
        Step = step;
        Line("» " + step);
        Changed?.Invoke();
    }

    public void Line(string line)
    {
        lock (_gate) _log.AppendLine(line);
    }

    public void Finish(string? error)
    {
        Error = error;
        Done = true;
        Line(error is null ? "» Done." : "» Failed: " + error);
        try
        {
            var dir = Path.Combine(Paths.Data, "logs");
            Directory.CreateDirectory(dir);
            foreach (var old in new DirectoryInfo(dir).GetFiles("*.log").OrderByDescending(f => f.LastWriteTimeUtc).Skip(40)) old.Delete();
            LogFile = Path.Combine(dir, $"{Started:yyyyMMdd-HHmmss} {App.Name} {What}.log");
            File.WriteAllText(LogFile, Text);
        }
        catch (Exception e) { Log.Write(e, "Job log"); }
        Changed?.Invoke();
    }
}

/// <summary>Builds, installs, updates and removes the apps: PC apps are published from their project into their folder,
/// phone apps are built with Gradle and put on the phone with adb. One job runs at a time (builds are heavy).</summary>
internal static class Work
{
    private static readonly SemaphoreSlim OneAtATime = new(1, 1);

    /// <summary>Runs the steps after the jobs queued before it. Never throws: a failure ends up in Job.Error.</summary>
    public static async Task Run(Job job, Func<Job, Task> steps)
    {
        await OneAtATime.WaitAsync();
        try
        {
            await Task.Run(() => steps(job));
            job.Finish(null);
        }
        catch (WorkFailed e) { job.Finish(e.Message); }
        catch (Exception e)
        {
            Log.Write(e, $"{job.What} {job.App.Name}");
            job.Finish(e.Message);
        }
        finally { OneAtATime.Release(); }
    }

    // ---------- PC apps ----------

    /// <summary>Whether AppDeck can stop the app by itself for an update (--quit, or a plain window it may close).
    /// TapDeck has neither: it can only be ended (asked first). An admin window (CleanDeck) the user must close.</summary>
    public static StopWay HowToStop(AppInfo a) =>
        a.QuitArgs is not null ? StopWay.Quit
        : a.Kind == Kind.Window && !a.Admin ? StopWay.CloseWindow
        : a.Kind == Kind.Window ? StopWay.UserMust
        : StopWay.End;

    /// <summary>Install or update a PC app: stop it if it runs, dotnet publish into its folder, start it again
    /// (out of sight if it was running, normally after a first install).</summary>
    public static async Task Publish(Job job, bool mayEnd)
    {
        var a = job.App;
        if (a.Source is not { } csproj || !File.Exists(csproj)) throw new WorkFailed($"Its project isn't there: {a.Source}");
        if (Tools.Dotnet is not { } dotnet) throw new WorkFailed("The .NET SDK isn't installed (dotnet.exe not found).");
        var folder = Path.GetDirectoryName(a.Path)!;
        var firstInstall = !File.Exists(a.Path);

        var wasRunning = await Stop(job, mayEnd);

        job.Say($"Building {a.Name} {Sources.CsprojVersion(csproj)}…");
        var code = 0;
        await OrStartAgain(job, a, wasRunning, async () => code = await Stream(job, dotnet,
            $"publish \"{csproj}\" -c Release -r win-x64 --self-contained false -o \"{folder}\" -nologo -nodeReuse:false",
            Path.GetDirectoryName(csproj)!, null, TimeSpan.FromMinutes(15)));
        if (code != 0)
        {
            if (wasRunning) TryStart(job, a, tray: true);
            throw new WorkFailed("The build failed (see the log).");
        }
        if (!File.Exists(a.Path)) throw new WorkFailed($"The build finished but {Path.GetFileName(a.Path)} isn't in {folder}.");

        if (wasRunning) TryStart(job, a, tray: true);
        else if (firstInstall) TryStart(job, a, tray: false);
    }

    /// <summary>Install, update, reinstall or change the version of a PC app from its GitHub release: stop it if it runs,
    /// download the release's exe as the app's exe (at <paramref name="target"/>), start it again (out of sight if it was
    /// running, normally after a first install).</summary>
    public static async Task InstallRelease(Job job, Release release, string target, bool mayEnd)
    {
        var a = job.App;
        var (r, asset, latest) = await WhatToGet(job, release);
        var firstInstall = !File.Exists(target);
        var wasRunning = !firstInstall && await Stop(job, mayEnd);
        job.Line($"To {target}");
        var started = a with { Path = target };
        await OrStartAgain(job, started, wasRunning, () => Get(job, r, asset, latest, target, $"{a.Name} {r.Version}"));
        if (wasRunning) TryStart(job, started, tray: true);
        else if (firstInstall) TryStart(job, started, tray: false);
    }

    /// <summary>Does the work on an app that was closed for it; when that fails, the app (still its old version) is started again.</summary>
    internal static async Task OrStartAgain(Job job, AppInfo a, bool wasRunning, Func<Task> work)
    {
        try { await work(); }
        catch when (wasRunning)
        {
            TryStart(job, a, tray: true);
            throw;
        }
    }

    /// <summary>Downloads a phone app's APK from its GitHub release into Apps\Android (to install on the phone from there).</summary>
    public static async Task DownloadApk(Job job, Release release)
    {
        var a = job.App;
        var (r, asset, latest) = await WhatToGet(job, release);
        await Get(job, r, asset, latest, a.Path, $"the {a.Name} APK {r.Version}");
        job.Line($"Saved as {a.Path}");
    }

    /// <summary>The release file to download, from GitHub's list as it is now: AppDeck's saved list can be old, and each new
    /// release removes the files of the ones before it. Asked for the latest release → the latest one now (which may be newer);
    /// asked for an older one (Choose version) → that one, if GitHub still has its file. <c>Latest</c> says the latest was asked for.</summary>
    private static async Task<(Release Release, Asset Asset, bool Latest)> WhatToGet(Job job, Release wanted)
    {
        var a = job.App;
        var latest = MainWindow.Latest(a) is not { } known || known.Tag == wanted.Tag;
        job.Say("Checking the release on GitHub…");
        if (!await Store.FreshAsync(a.Repo)) job.Line("GitHub's list of releases couldn't be read now: going by the saved one.");
        var release = latest
            ? MainWindow.Latest(a) ?? wanted
            : MainWindow.Releases(a).FirstOrDefault(r => r.Tag == wanted.Tag)
              ?? throw new WorkFailed($"{a.Name} {wanted.Version} can't be downloaded any more: GitHub keeps the files of the latest release only.");
        var asset = release.Assets.FirstOrDefault(x => x.Name.Equals(a.AssetName, StringComparison.OrdinalIgnoreCase))
                    ?? throw new WorkFailed($"Release {release.Tag} has no {a.AssetName}.");
        return (release, asset, latest);
    }

    /// <summary>Downloads the file; when GitHub no longer has it and the latest release was asked for, the file of the
    /// latest release (whatever its version) instead.</summary>
    private static async Task Get(Job job, Release release, Asset asset, bool latest, string target, string what)
    {
        if (job.App.Repo is not { } repo) throw new WorkFailed("It has no GitHub releases.");
        job.Say($"Downloading {what} ({Store.Size(asset.Size)})…");
        job.Line($"From {asset.Url}");
        try
        {
            await Store.Download(await Store.CheckableAsync(repo, asset), target, p => job.Say($"Downloading {what}… {p:0%}"));
        }
        catch (FileGone) when (latest)
        {
            job.Line($"GitHub no longer has {release.Tag}'s file: downloading the latest release's instead.");
            job.Say("Downloading the latest release…");
            var now = await Store.LatestAssetAsync(repo, asset.Name) ?? throw new WorkFailed($"{job.App.Name} has no release on GitHub.");
            job.Line($"From {now.Url}");
            try { await Store.Download(await Store.CheckableAsync(repo, now), target, p => job.Say($"Downloading the latest release… {p:0%}")); }
            catch (FileGone) { throw new WorkFailed($"GitHub has no {asset.Name} in the latest release."); }
        }
        catch (FileGone e) { throw new WorkFailed(e.Message); }
        job.Line("Size and SHA-256 checked.");
    }

    /// <summary>Stops the app if it runs and waits until no copy of it is left. Returns whether it was running.</summary>
    public static async Task<bool> Stop(Job job, bool mayEnd)
    {
        var a = job.App;
        var pids = RunningIds(a);
        if (pids.Count == 0) return false;
        job.Say($"Closing {a.Name}…");
        switch (HowToStop(a))
        {
            case StopWay.Quit:
                using (var p = Process.Start(new ProcessStartInfo(a.Path, a.QuitArgs!) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(a.Path) ?? "" }))
                using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
                    if (p is not null) await p.WaitForExitAsync(limit.Token).ContinueWith(_ => { });
                break;
            case StopWay.CloseWindow:
                foreach (var id in pids)
                    try { using var p = Process.GetProcessById(id); p.CloseMainWindow(); } catch { }
                break;
            case StopWay.End when mayEnd:
                foreach (var id in pids)
                    try { using var p = Process.GetProcessById(id); p.Kill(); } catch (Exception e) { job.Line("Couldn't end it: " + e.Message); }
                break;
            default:
                throw new WorkFailed($"{a.Name} is open: close it first, then try again.");
        }
        var until = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < until && RunningIds(a).Count > 0) await Task.Delay(300);
        if (RunningIds(a).Count > 0) throw new WorkFailed($"{a.Name} is still running: close it, then try again.");
        await Task.Delay(500);   // the exe's file handle goes a moment after the process
        // something else can hold the file a little longer (a virus scan of the new exe, the app's own updater swapping
        // files): a build or download then fails with "Unable to access file", so wait until it can be written
        var free = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < free && !CanWrite(a.Path)) await Task.Delay(500);
        if (!CanWrite(a.Path)) job.Line($"{Path.GetFileName(a.Path)} is still in use by something else: trying anyway.");
        return true;
    }

    /// <summary>Nothing has the file open (true when it isn't there, or only Windows' permissions are in the way).</summary>
    private static bool CanWrite(string path)
    {
        try
        {
            using var f = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return true;
        }
        catch (IOException) when (File.Exists(path)) { return false; }
        catch { return true; }
    }

    public static List<int> RunningIds(AppInfo a) =>
        Procs.Running([a]).TryGetValue(a.Path, out var ids) ? ids : [];

    private static void TryStart(Job job, AppInfo a, bool tray)
    {
        try
        {
            job.Say(tray ? $"Starting {a.Name} again…" : $"Starting {a.Name}…");
            Process.Start(new ProcessStartInfo(a.Path, tray ? a.TrayArgs ?? "" : a.OpenArgs ?? "")
            {
                UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(a.Path) ?? ""
            });
        }
        catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1223) { job.Line("The admin prompt was cancelled: start it yourself."); }
        catch (Exception e) { job.Line($"Couldn't start it: {e.Message}"); }
    }

    // ---------- phone apps ----------

    /// <summary>Builds the APK with Gradle (its release task) and copies it to Apps\Android.</summary>
    public static async Task BuildApk(Job job)
    {
        var a = job.App;
        if (a.Source is not { } project || !File.Exists(Path.Combine(project, "gradlew.bat"))) throw new WorkFailed($"Its project isn't there: {a.Source}");
        if (Tools.JavaHome is not { } java) throw new WorkFailed("No JDK found (JAVA_HOME, or Eclipse Adoptium in Program Files).");
        job.Say($"Building the {a.Name} APK (a few minutes)…");
        var code = await Stream(job, Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe",
            $"/d /s /c \"\"{Path.Combine(project, "gradlew.bat")}\" {a.GradleTask} --no-daemon --console=plain\"", project,
            new Dictionary<string, string> { ["JAVA_HOME"] = java }, TimeSpan.FromMinutes(30));
        if (code != 0) throw new WorkFailed("The Gradle build failed (see the log).");
        var built = Path.Combine(project, a.ApkOut);
        if (!File.Exists(built)) throw new WorkFailed($"The build finished but the APK isn't at {built}.");
        Directory.CreateDirectory(Path.GetDirectoryName(a.Path)!);
        File.Copy(built, a.Path, overwrite: true);
        job.Line($"Copied to {a.Path}");
    }

    public static Task InstallOnPhone(Job job, string serial)
    {
        if (!File.Exists(job.App.Path)) throw new WorkFailed("There's no APK yet: build it first.");
        job.Say("Installing on the phone (unlock it if it asks)…");
        if (Phone.Install(serial, job.App.Path, job.Line) is { } error) throw new WorkFailed(error);
        return Task.CompletedTask;
    }

    public static Task RemoveFromPhone(Job job, string serial)
    {
        job.Say("Removing it from the phone…");
        if (job.App.Package is not { } package) throw new WorkFailed("Its package name isn't known.");
        if (Phone.Uninstall(serial, package, job.Line) is { } error) throw new WorkFailed(error);
        return Task.CompletedTask;
    }

    // ---------- running tools ----------

    /// <summary>Runs a build tool with no window, every line into the job's log (the last one as its step). Returns the exit code.</summary>
    private static async Task<int> Stream(Job job, string exe, string args, string folder, Dictionary<string, string>? env, TimeSpan timeout)
    {
        job.Line($"> {Path.GetFileName(exe)} {args}");
        var info = new ProcessStartInfo(exe, args)
        {
            WorkingDirectory = folder, CreateNoWindow = true, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        info.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        info.Environment["DOTNET_NOLOGO"] = "1";
        if (env is not null) foreach (var (k, v) in env) info.Environment[k] = v;
        using var p = new Process { StartInfo = info };
        void Got(string? line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            job.Line(line);
        }
        p.OutputDataReceived += (_, e) => Got(e.Data);
        p.ErrorDataReceived += (_, e) => Got(e.Data);
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        using var cts = new CancellationTokenSource(timeout);
        try { await p.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch { }
            throw new WorkFailed("It took too long and was stopped.");
        }
        return p.ExitCode;
    }
}

internal enum StopWay { Quit, CloseWindow, End, UserMust }

/// <summary>A job step that failed in a way the user should read (no stack trace in the log).</summary>
internal sealed class WorkFailed(string message) : Exception(message);
