using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using AppDeck.Services;
using DeckUpdates;

namespace AppDeck;

/// <summary>The program's name and files: AppDeck, or AppDeck Beta (built with -p:AppDeckBeta=true), which runs next to it with
/// its own data folder and lock.</summary>
internal static class Brand
{
#if BETA
    public const string Name = "AppDeck Beta";
    public const string Exe = "AppDeckBeta";
    public const string Icon = "beta-icon";
#else
    public const string Name = "AppDeck";
    public const string Exe = "AppDeck";
    public const string Icon = "icon";
#endif
}

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (FolderWindow.Asked(args)) return 0;
        if (args.Contains("--quit", StringComparer.OrdinalIgnoreCase)) { QuitRunning(); return 0; }

        // (the Beta and a test copy never update themselves)
        Updater.Init(Brand.Name, Paths.Data, args,
            enabled: Brand.Exe == "AppDeck" && Environment.GetEnvironmentVariable("APPDECK_DATA") is not { Length: > 0 });

        // one AppDeck per Windows user: a second start brings the first one's window up
        // a test copy (APPDECK_DATA set) has a lock of its own, so it runs next to the user's
        var copy = Environment.GetEnvironmentVariable("APPDECK_DATA") is { Length: > 0 } d
            ? "-" + Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(d.ToLowerInvariant())))[..8] : "";
        using var mutex = new Mutex(false, $@"Local\{Brand.Exe}{copy}-SingleInstance");
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\{Brand.Exe}{copy}-Show");
        bool first;
        try { first = mutex.WaitOne(0); }
        catch (AbandonedMutexException) { first = true; }
        var uninstall = UninstallArgument(args);
        if (!first)
        {
            if (uninstall is not null) try { File.WriteAllText(Paths.UninstallRequest, uninstall); } catch { }
            show.Set();
            return 0;
        }
        App.PendingUninstall = uninstall;
        try { new App(show).Run(); }
        finally { mutex.ReleaseMutex(); }
        return 0;
    }

    /// <summary>The app named by "--uninstall Name", if given.</summary>
    private static string? UninstallArgument(string[] args)
    {
        var i = Array.FindIndex(args, a => a.Equals("--uninstall", StringComparison.OrdinalIgnoreCase));
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    /// <summary>"AppDeck.exe --quit": asks the running AppDeck to exit and waits up to 10 s for it to be gone.</summary>
    private static void QuitRunning()
    {
        var me = Environment.ProcessId;
        bool Running()
        {
            var all = Process.GetProcessesByName(Brand.Exe);
            try { return all.Any(p => p.Id != me); }
            finally { foreach (var p in all) p.Dispose(); }
        }
        if (!Running()) return;
        File.WriteAllText(Paths.QuitRequest, DateTime.UtcNow.ToString("O"));
        var until = DateTime.UtcNow.AddSeconds(10);
        while (Running() && DateTime.UtcNow < until) Thread.Sleep(200);
        try { File.Delete(Paths.QuitRequest); } catch { }
    }
}

/// <summary>AppDeck: one window that holds all the user's own apps (open, close, what runs, what's new).</summary>
internal sealed class App(EventWaitHandle show) : Application
{
    public static string VersionText =>
        Assembly.GetExecutingAssembly().GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "0.0.0";

    /// <summary>An app to uninstall as soon as the window is up (started by that app's own Uninstall button).</summary>
    public static string? PendingUninstall;

    private MainWindow? _window;
    private FileSystemWatcher? _quitWatcher;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Theme.xaml") });
        // a new version installs first (and restarts as it); otherwise the start goes on
        Updater.Start(this, e.Args, quiet: false, then: Begin);
    }

    private void Begin()
    {
        DispatcherUnhandledException += (_, args) =>
        {
            Log.Write(args.Exception, "UI");
            args.Handled = true;
        };
        TaskScheduler.UnobservedTaskException += (_, args) => { Log.Write(args.Exception, "Task"); args.SetObserved(); };

        _window = new MainWindow();
        _window.Show();
        WatchForQuit();
        Updater.AfterStart(_window);
        if (PendingUninstall is { } name) _window.UninstallByName(name);

        new Thread(() =>
        {
            while (true)
            {
                try { show.WaitOne(); }
                catch (ObjectDisposedException) { return; }
                Dispatcher.BeginInvoke(() =>
                {
                    if (_window is null) return;
                    if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
                    _window.Activate();
                });
            }
        }) { IsBackground = true, Name = "show" }.Start();
    }

    /// <summary>"AppDeck.exe --quit" leaves a request file: exit when it appears.</summary>
    private void WatchForQuit()
    {
        try
        {
            try { File.Delete(Paths.QuitRequest); } catch { }
            try { File.Delete(Paths.UninstallRequest); } catch { }
            _quitWatcher = new FileSystemWatcher(Paths.Data, "*.request") { EnableRaisingEvents = true };
            void Seen(object _, FileSystemEventArgs e) => Dispatcher.BeginInvoke(() =>
            {
                if (string.Equals(e.FullPath, Paths.QuitRequest, StringComparison.OrdinalIgnoreCase)) Shutdown();
                else if (string.Equals(e.FullPath, Paths.UninstallRequest, StringComparison.OrdinalIgnoreCase) && _window is not null)
                {
                    string? name = null;
                    try { name = File.ReadAllText(Paths.UninstallRequest).Trim(); File.Delete(Paths.UninstallRequest); } catch { }
                    if (!string.IsNullOrEmpty(name)) _window.UninstallByName(name);
                }
            });
            _quitWatcher.Created += Seen;
            _quitWatcher.Changed += Seen;
        }
        catch (Exception e) { Log.Write(e, "Quit watcher"); }
    }

    /// <summary>Gives a window Windows' title bar in the app's look (dark or light).</summary>
    public static void DarkTitleBar(Window window) => window.SourceInitialized += (_, _) =>
    {
        try
        {
            var handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
            var on = Theme.TitleBarDark;
            DwmSetWindowAttribute(handle, 20, ref on, sizeof(int));   // DWMWA_USE_IMMERSIVE_DARK_MODE
        }
        catch { }
    };

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
