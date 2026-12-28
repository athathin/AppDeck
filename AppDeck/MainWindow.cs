using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AppDeck.Services;
using DeckUpdates;

namespace AppDeck;

/// <summary>
/// The one window: a header (search, sort, Update all), then the apps as cards in two sections (PC apps, phone apps). Each card:
/// version, project link, icon, name, tagline, what's going on (running, update ready, on the phone, a job), description, and its
/// buttons (Open / Install / Update / Build APK / Install on phone, the rest in "⋯"). Built in code; refreshed every 2 s while
/// it's on screen (the phone every 8 s), rebuilt only when something changed.
/// </summary>
internal sealed class MainWindow : Window
{
    private const double CardMin = 330, Gap = 14;

    private readonly StackPanel _content = new() { Margin = new Thickness(28, 20, 28, 28) };
    private readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly TextBox _search = new() { Width = 240, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBlock _searchHint = new() { Text = "Search apps", IsHitTestVisible = false, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _sortChips = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _updateAll = new() { Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(0, 0, 16, 0), Visibility = Visibility.Collapsed };
    private readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly DispatcherTimer _phoneTimer = new() { Interval = TimeSpan.FromSeconds(8) };

    private List<AppInfo> _apps = Catalog.Load();
    private Dictionary<string, List<int>> _running = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _tasks = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, AppFacts> _facts;
    private readonly HashSet<string> _closing = [];
    /// <summary>The last job per app (running, or finished: its result stays on the card until the next one).</summary>
    private readonly Dictionary<string, Job> _jobs = [];
    private List<Device> _devices = [];
    private Dictionary<string, OnPhone> _onPhone = [];
    private bool _phoneChecked;
    private string _signature = "";
    private string _phoneSignature = "";
    private int _columns;
    private bool _checking, _phoneChecking;
    /// <summary>Hidden apps are on the page too (footer: "Hidden apps").</summary>
    private bool _showHidden;
    private readonly Button _hiddenButton = new() { Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(10, 0, 0, 0), FontSize = 12, Visibility = Visibility.Collapsed };
    private static readonly Brush PinnedBg = new SolidColorBrush(Color.FromArgb(0x33, 0x7C, 0x5C, 0xFF));   // (the accent, faint: a pinned app's pin button)
    private readonly DispatcherTimer _storeTimer = new() { Interval = TimeSpan.FromMinutes(30) };
    private DetailsWindow? _details;

    public MainWindow()
    {
        _facts = Catalog.Look(_apps, _tasks);   // the first page draws from real facts, not "not found"
        Title = Brand.Name;
        Width = 1240;
        Height = 860;
        MinWidth = 520;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = R("Bg");
        Foreground = R("Text");
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        UseLayoutRounding = true;
        Icon = BitmapFrame.Create(new Uri($"pack://application:,,,/Assets/{Brand.Icon}.ico"));
        App.DarkTitleBar(this);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var header = Header();
        Grid.SetRow(header, 0);
        root.Children.Add(header);
        _scroll.Content = _content;
        Grid.SetRow(_scroll, 1);
        root.Children.Add(_scroll);
        var footer = Footer();
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);
        Content = root;

        _scroll.SizeChanged += (_, _) => { if (Columns() != _columns) Rebuild(); };
        _timer.Tick += async (_, _) => await CheckAsync();
        _phoneTimer.Tick += async (_, _) => await CheckPhoneAsync();
        _storeTimer.Tick += async (_, _) => await RefreshStoreAsync();
        IsVisibleChanged += (_, _) => _timer.IsEnabled = _phoneTimer.IsEnabled = IsVisible;
        StateChanged += (_, _) => _timer.IsEnabled = _phoneTimer.IsEnabled = WindowState != WindowState.Minimized;
        Activated += async (_, _) => await CheckAsync();
        PreviewKeyDown += OnKey;
        Closing += OnClosing;
        // a theme switch: the cards are made again, so the colours picked in code follow
        DeckUpdates.Theme.Changed += () => { if (IsLoaded) Rebuild(); };

        Loaded += async (_, _) =>
        {
            await CheckAsync(force: true);
            await Task.WhenAll(LoadTasksAsync(), FindMissingAsync(), CheckPhoneAsync(), RefreshStoreAsync());
        };
        _timer.Start();
        _phoneTimer.Start();
        _storeTimer.Start();
    }

    private static Brush R(string key) => (Brush)Application.Current.Resources[key];
    private static Style S(string key) => (Style)Application.Current.Resources[key];
    private static void Named(DependencyObject e, string name) => System.Windows.Automation.AutomationProperties.SetName(e, name);

    private bool Busy(AppInfo a) => _jobs.TryGetValue(a.Id, out var j) && !j.Done;
    private bool AnyBusy => _jobs.Values.Any(j => !j.Done);

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!AnyBusy) return;
        var (answer, _) = Ask.Show(this, "A job is still running",
            "Closing AppDeck now stops it halfway (a build or an install). Wait for it to finish?", ["Wait", "Close anyway"]);
        if (answer != "Close anyway") e.Cancel = true;
    }

    // ---------- header and footer ----------

    private UIElement Header()
    {
        var bar = new DockPanel { Margin = new Thickness(28, 16, 28, 16) };
        var brand = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        brand.Children.Add(new Image { Source = new BitmapImage(new Uri($"pack://application:,,,/Assets/{Brand.Icon}-256.png")), Width = 30, Height = 30, Margin = new Thickness(0, 0, 12, 0) });
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(new TextBlock { Text = Brand.Name, FontSize = 20, FontWeight = FontWeights.SemiBold });
        words.Children.Add(new TextBlock { Text = "Your Deck apps: open, install, update, remove", FontSize = 12, Foreground = R("Muted") });
        brand.Children.Add(words);
        DockPanel.SetDock(brand, Dock.Left);
        bar.Children.Add(brand);

        var tools = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        _updateAll.Style = S("AccentButton");
        _updateAll.Click += async (_, _) => await UpdateAll();
        tools.Children.Add(_updateAll);
        tools.Children.Add(Label("SORT", new Thickness(0, 0, 10, 0)));
        tools.Children.Add(_sortChips);
        BuildSortChips();

        var searchBox = new Grid { Margin = new Thickness(16, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        _search.Padding = new Thickness(10, 4, 10, 4);
        Named(_search, "Search apps");
        _searchHint.Foreground = R("Muted");
        _search.TextChanged += (_, _) =>
        {
            _searchHint.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            Rebuild(top: true);
        };
        searchBox.Children.Add(_search);
        searchBox.Children.Add(_searchHint);
        tools.Children.Add(searchBox);

        var refresh = IconButton("", "Look for apps and the phone again");
        refresh.Click += async (_, _) =>
        {
            _apps = Catalog.Load();
            await CheckAsync(force: true);
            await Task.WhenAll(LoadTasksAsync(), FindMissingAsync(), CheckPhoneAsync(force: true), RefreshStoreAsync(force: true));
        };
        tools.Children.Add(refresh);
        bar.Children.Add(tools);
        return new Border { Background = R("Panel"), BorderBrush = R("Line"), BorderThickness = new Thickness(0, 0, 0, 1), Child = bar };
    }

    private void BuildSortChips()
    {
        _sortChips.Children.Clear();
        foreach (var (sort, label) in new[] { (SortBy.Name, "Name"), (SortBy.Updated, "Last updated"), (SortBy.Opened, "Last opened") })
        {
            var b = new Button { Content = label, Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 6, 0) };
            if (State.Current.Sort == sort) b.Style = S("AccentButton");
            Named(b, "Sort by " + label);
            b.Click += (_, _) =>
            {
                State.Current.Sort = sort;
                State.Save();
                BuildSortChips();
                Rebuild(top: true);
            };
            _sortChips.Children.Add(b);
        }
    }

    private UIElement Footer()
    {
        // Settings on the left (where GameDeck has it), the counts and the version on the right
        var bar = new DockPanel { Margin = new Thickness(28, 8, 28, 10), LastChildFill = false };
        var settings = new Button { Content = "Settings", Padding = new Thickness(12, 4, 12, 4), FontSize = 12 };
        Named(settings, "Settings");
        settings.Click += (_, _) => SettingsKit.Show(this);
        bar.Children.Add(settings);
        Named(_hiddenButton, "Hidden apps");
        _hiddenButton.Click += (_, _) => { _showHidden = !_showHidden; Rebuild(); };
        bar.Children.Add(_hiddenButton);
        var version = new TextBlock { Text = Brand.Name + " " + App.VersionText, FontSize = 12, Foreground = R("Muted"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };
        DockPanel.SetDock(version, Dock.Right);
        bar.Children.Add(version);
        _status.Foreground = R("Muted");
        DockPanel.SetDock(_status, Dock.Right);
        bar.Children.Add(_status);
        return new Border { Background = R("Panel"), BorderBrush = R("Line"), BorderThickness = new Thickness(0, 1, 0, 0), Child = bar };
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { _search.Focus(); _search.SelectAll(); e.Handled = true; }
        else if (e.Key == Key.Escape && _search.IsKeyboardFocused) { _search.Text = ""; e.Handled = true; }
        else if (e.Key == Key.Enter && _search.IsKeyboardFocused && Visible().FirstOrDefault(a => a.Kind != Kind.Phone && Fact(a).Exists) is { } first) { Open(first); e.Handled = true; }
    }

    // ---------- refreshing ----------

    /// <summary>Logon tasks (SenseDeck starts elevated through one): schtasks is slow, so off the UI thread, then redraw.</summary>
    private async Task LoadTasksAsync()
    {
        var names = _apps.Select(a => a.LogonTask).OfType<string>().ToList();
        _tasks = await Task.Run(() => Procs.Tasks(names));
        await CheckAsync(force: true);
    }

    /// <summary>Apps that aren't where they should be: looks where Windows knows of them (running, shortcuts, Start with Windows) and uses
    /// the copy it finds. With more than one, the user picks (Locate…).</summary>
    private async Task FindMissingAsync()
    {
        try
        {
            var missing = _apps.Where(a => a.Kind != Kind.Phone && !a.Discovered && !Busy(a) && Fact(a) is { Exists: false, DriveAway: false }).ToList();
            if (missing.Count == 0) return;
            var found = await Task.Run(() => Locator.Clues(missing));
            var placed = false;
            foreach (var a in missing)
            {
                // (looked at again: it may have been installed or located meanwhile)
                if (Busy(a) || !found.TryGetValue(a.Id, out var copies) || copies.Count != 1 || File.Exists(Current(a).Path)) continue;
                Catalog.Remember(a, copies[0].Path);
                placed = true;
            }
            if (placed) await PlacesChangedAsync();
        }
        catch (Exception e) { Log.Write(e, "Finding apps"); }
    }

    /// <summary>What is remembered of where apps are changed: saved, and the apps read again.</summary>
    private async Task PlacesChangedAsync()
    {
        State.Save();
        _apps = Catalog.Load();
        _facts = await Task.Run(() => Catalog.Look(_apps, _tasks));   // (now, also while a check of the old places still runs)
        _signature = "";
        await CheckAsync(force: true);
        Rebuild();
    }

    /// <summary>"Locate…" / "Change location…": the user picks a copy found on this PC, or its file.</summary>
    private async Task Locate(AppInfo a)
    {
        if (LocateWindow.Show(this, a, Fact(a).Exists) is not { } path) return;
        Catalog.Remember(a, path);
        if (Catalog.Written(path) is { } w) State.For(a.Id).SeenWrite = w;
        await PlacesChangedAsync();
    }

    /// <summary>The apps' GitHub releases and READMEs (at most every half hour unless forced); redraws when something changed.</summary>
    private async Task RefreshStoreAsync(bool force = false)
    {
        try
        {
            var repos = _apps.Select(a => a.Repo).OfType<string>().ToList();
            if (await Store.RefreshAsync(repos, force) || force) Rebuild();
        }
        catch (Exception e) { Log.Write(e, "Store refresh"); }
    }

    /// <summary>For the details window: what the card knows.</summary>
    internal AppFacts FactsFor(AppInfo a) => Fact(a);

    /// <summary>The facts read at the last check; an app new since then is read now.</summary>
    private AppFacts Fact(AppInfo a) =>
        _facts.TryGetValue(a.Id, out var f) ? f : _facts[a.Id] = Catalog.Look(a, _tasks, Procs.RunCommands());

    /// <summary>Looks at what runs and what was rebuilt (off the UI thread); redraws only when that changed.</summary>
    private async Task CheckAsync(bool force = false)
    {
        if (_checking) return;
        _checking = true;
        try
        {
            var apps = _apps;
            var tasks = _tasks;
            (_running, _facts) = await Task.Run(() => (Procs.Running(apps), Catalog.Look(apps, tasks)));
            var sig = string.Join(";", apps.Select(a =>
            {
                var f = Fact(a);
                return $"{a.Id}:{f.Exists}:{f.DriveAway}:{f.Written?.Ticks}:{f.IconWritten?.Ticks}:{f.StartsWithWindows}:{f.SourceVersion}:{f.SourceChanged?.Ticks}:{_running.ContainsKey(a.Path)}:{_closing.Contains(a.Id)}";
            }));
            if (force || sig != _signature)
            {
                _signature = sig;
                Rebuild();
            }
        }
        catch (Exception e) { Log.Write(e, "Check"); }
        finally { _checking = false; }
    }

    /// <summary>The phone picked: the one chosen before if it's connected, else the first ready one.</summary>
    private Device? Phone() =>
        _devices.FirstOrDefault(d => d.Ready && d.Serial == State.Current.PhoneSerial) ?? _devices.FirstOrDefault(d => d.Ready);

    /// <summary>Which phone is connected and what it has of the suite (adb, off the UI thread).</summary>
    private async Task CheckPhoneAsync(bool force = false)
    {
        if (_phoneChecking || (AnyBusy && !force)) return;   // adb install is busy with it
        _phoneChecking = true;
        try
        {
            var packages = _apps.Where(a => a.Package is not null).Select(a => a.Package!).ToList();
            var serial = State.Current.PhoneSerial;
            var (devices, onPhone) = await Task.Run(() =>
            {
                var list = Services.Phone.Devices();
                var pick = list.FirstOrDefault(d => d.Ready && d.Serial == serial) ?? list.FirstOrDefault(d => d.Ready);
                return (list, pick is null ? new Dictionary<string, OnPhone>() : Services.Phone.Installed(pick.Serial, packages));
            });
            _devices = devices;
            _onPhone = onPhone;
            _phoneChecked = true;
            var sig = string.Join(";", devices.Select(d => $"{d.Serial}:{d.Ready}")) + "|" + string.Join(";", onPhone.Select(p => $"{p.Key}:{p.Value.Code}"));
            if (force || sig != _phoneSignature)
            {
                _phoneSignature = sig;
                Rebuild();
            }
        }
        catch (Exception e) { Log.Write(e, "Phone check"); }
        finally { _phoneChecking = false; }
    }

    private int Columns()
    {
        var width = _scroll.ActualWidth - SystemParameters.VerticalScrollBarWidth - _content.Margin.Left - _content.Margin.Right;
        return Math.Max(1, (int)((width + Gap) / (CardMin + Gap)));
    }

    private IEnumerable<AppInfo> Visible()
    {
        var q = _apps.Where(a => Catalog.Matches(a, _search.Text) && (_showHidden || !Saved(a).Hidden));
        var sorted = State.Current.Sort switch
        {
            SortBy.Updated => q.OrderByDescending(a => Fact(a).Written ?? DateTime.MinValue).ThenBy(a => a.Name),
            SortBy.Opened => q.OrderByDescending(a => State.For(a.Id).LastOpened ?? DateTime.MinValue).ThenBy(a => a.Name),
            _ => q.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
        };
        return sorted.OrderBy(a => Saved(a).Pinned ? 0 : 1);   // pinned first (a stable sort keeps the rest in order)
    }

    /// <summary>The apps on the page right now, in their order (the details window's ‹ › go through them).</summary>
    internal IReadOnlyList<AppInfo> VisibleApps => Visible().ToList();

    /// <summary>The same app as it is now (its path may have changed with an install somewhere else).</summary>
    internal AppInfo Current(AppInfo a) => _apps.FirstOrDefault(x => x.Id == a.Id) ?? a;

    private static AppState Saved(AppInfo a) => State.Current.Apps.TryGetValue(a.Id, out var s) ? s : new AppState();

    // ---------- what each app needs ----------

    /// <summary>A PC app whose project has newer code than its installed build.</summary>
    private bool PcUpdate(AppInfo a) => a.Kind != Kind.Phone && !a.SelfUpdating && a.Source is not null && Fact(a).UpdateReady;

    /// <summary>A phone app whose project is newer than its APK.</summary>
    private bool ApkOutOfDate(AppInfo a) => a.Kind == Kind.Phone && a.Source is not null && Fact(a).UpdateReady;

    /// <summary>The APK's version code (read with aapt2, cached per build).</summary>
    private static long ApkCode(AppInfo a) => File.Exists(a.Path) ? Sources.ApkVersion(a.Path)?.Code ?? 0 : 0;

    /// <summary>What the phone has of it; null = not installed (or no phone).</summary>
    private OnPhone? OnThePhone(AppInfo a) => a.Package is { } p && _onPhone.TryGetValue(p, out var v) ? v : null;

    /// <summary>The phone has it, but an older build than the APK.</summary>
    private bool PhoneBehind(AppInfo a) =>
        Phone() is not null && OnThePhone(a) is { } on && Fact(a).Exists && ApkCode(a) > on.Code;

    /// <summary>The phone has it, but an older version than its project (so building and installing brings it up to date).</summary>
    private bool PhoneBehindProject(AppInfo a) =>
        Phone() is not null && OnThePhone(a) is { } on && a.Source is { } src &&
        Sources.Gradle(Path.Combine(src, "app", "build.gradle.kts")) is { Code: > 0 } g && g.Code > on.Code;

    /// <summary>The newest GitHub release that has this app's file (exe or APK); null when there's none (or it wasn't read yet).</summary>
    internal static Release? Latest(AppInfo a) => Store.Get(a.Repo)?.Releases.FirstOrDefault(r => HasFile(r, a));

    internal static bool HasFile(Release r, AppInfo a) => r.Assets.Any(x => x.Name.Equals(a.AssetName, StringComparison.OrdinalIgnoreCase));

    /// <summary>The releases that have this app's file, newest first ("Choose version").</summary>
    internal static List<Release> Releases(AppInfo a) => Store.Get(a.Repo)?.Releases.Where(r => HasFile(r, a)).ToList() ?? [];

    /// <summary>An installed PC app with a newer release on GitHub.</summary>
    internal bool ReleaseUpdate(AppInfo a) =>
        a.Kind != Kind.Phone && Fact(a).Exists && Latest(a) is { } r && Catalog.Newer(r.Version, Fact(a).Version);

    /// <summary>A phone app whose APK here is older than its newest release.</summary>
    private bool ApkReleaseNewer(AppInfo a) =>
        a.Kind == Kind.Phone && Fact(a).Exists && Latest(a) is { } r && Catalog.Newer(r.Version, Fact(a).Version);

    /// <summary>Anything that brings the app up to date: a newer release, newer code in its project, an APK the phone lacks.</summary>
    internal bool HasUpdate(AppInfo a) => ReleaseUpdate(a) || PcUpdate(a) || ApkReleaseNewer(a) || ApkOutOfDate(a) || PhoneBehind(a);

    private int UpdatesReady() => _apps.Count(a => !Busy(a) && !Saved(a).Hidden && HasUpdate(a));

    /// <summary>The step line on each busy app's card, updated in place while its job moves on.</summary>
    private readonly Dictionary<string, TextBlock> _jobText = [];
    /// <summary>A ⋯ menu is open: redraws wait for it to close (a redraw would take its button away).</summary>
    private bool _menuOpen;
    private bool _rebuildWaiting;

    /// <summary>A job moved on: a new step only changes its line on the card; starting and ending redraw everything.</summary>
    private void JobChanged(Job job)
    {
        if (!job.Done && _jobText.TryGetValue(job.App.Id, out var line) && line.IsLoaded)
        {
            line.Text = job.Step;
            return;
        }
        Rebuild();
    }

    private void Rebuild(bool top = false)
    {
        if (_menuOpen)
        {
            _rebuildWaiting = true;
            return;
        }
        _rebuildWaiting = false;
        _jobText.Clear();
        var offset = top ? 0 : _scroll.VerticalOffset;
        _columns = Columns();
        _content.Children.Clear();
        var changed = false;
        var visible = Visible().ToList();
        // pinned apps (PC and phone) in a section of their own above the rest
        var groups = new (string Title, List<AppInfo> Items, bool Phone)[]
        {
            ("Pinned", visible.Where(a => Saved(a).Pinned).ToList(), false),
            ("PC apps", visible.Where(a => !Saved(a).Pinned && a.Section == Section.Apps).ToList(), false),
            ("Phone apps", visible.Where(a => !Saved(a).Pinned && a.Section == Section.Phone).ToList(), true)
        };
        foreach (var (title, items, phoneSection) in groups)
        {
            if (items.Count == 0) continue;
            var margin = new Thickness(2, _content.Children.Count == 0 ? 0 : 22, 0, 10);
            _content.Children.Add(phoneSection ? PhoneHeader(margin) : Label(title.ToUpperInvariant(), margin));
            var grid = new UniformGrid { Columns = _columns, Margin = new Thickness(-Gap / 2, 0, -Gap / 2, 0) };
            foreach (var a in items) grid.Children.Add(Card(a, ref changed));
            // fill the last row so cards keep their width
            for (var i = items.Count; i < _columns; i++) grid.Children.Add(new Border());
            _content.Children.Add(grid);
        }
        if (visible.Count == 0)
            _content.Children.Add(new TextBlock { Text = _search.Text.Length > 0 ? $"No app matches \"{_search.Text}\"." : "Every app is hidden: Hidden apps (below) shows them.", Foreground = R("Muted"), FontSize = 14, Margin = new Thickness(2, 10, 0, 0) });
        if (changed) State.Save();

        var hidden = _apps.Count(a => Saved(a).Hidden);
        _hiddenButton.Content = _showHidden ? $"Hide the hidden apps ({hidden})" : $"Hidden apps ({hidden})";
        _hiddenButton.Visibility = hidden > 0 || _showHidden ? Visibility.Visible : Visibility.Collapsed;
        _details?.Refresh();

        var ready = UpdatesReady();
        _updateAll.Content = $"Update all ({ready})";
        _updateAll.Visibility = ready > 0 ? Visibility.Visible : Visibility.Collapsed;
        _updateAll.IsEnabled = !AnyBusy;

        var running = _apps.Count(a => _running.ContainsKey(a.Path));
        var busy = _jobs.Values.Count(j => !j.Done);
        var phone = Phone();
        var mobile = _apps.Count(a => a.Kind == Kind.Phone);
        _status.Text = $"{_apps.Count(a => a.Kind != Kind.Phone)} PC apps  ·  {mobile} mobile app{(mobile == 1 ? "" : "s")}  ·  {running} running"
                       + (ready > 0 ? $"  ·  {ready} update{(ready == 1 ? "" : "s")} ready" : "")
                       + (busy > 0 ? $"  ·  {busy} job{(busy == 1 ? "" : "s")} running" : "")
                       + (phone is not null ? $"  ·  {phone.Model} connected" : "")
                       + $"  ·  checked {DateTime.Now:HH:mm}";
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => _scroll.ScrollToVerticalOffset(offset));
    }

    /// <summary>"PHONE APPS" and which phone: connected, asking to allow USB debugging, or none (with a picker for two or more).</summary>
    private UIElement PhoneHeader(Thickness margin)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = margin };
        row.Children.Add(Label("PHONE APPS", new Thickness(0, 0, 14, 0)));
        var phone = Phone();
        var ready = _devices.Where(d => d.Ready).ToList();
        string text;
        Brush color = R("Muted");
        if (!_phoneChecked) text = "Looking for the phone…";
        else if (Tools.Adb is null) text = "adb isn't installed: phone installs are off";
        else if (phone is not null) { text = ready.Count > 1 ? "Phone:" : $"{phone.Model} connected over USB"; color = R("Good"); }
        else if (_devices.Count > 0) { text = $"{_devices[0].Model}: allow USB debugging on the phone"; color = R("Warn"); }
        else text = "No phone connected: plug it in with USB debugging on to install";
        row.Children.Add(new TextBlock { Text = text, FontSize = 12, Foreground = color, VerticalAlignment = VerticalAlignment.Center });
        if (ready.Count > 1)
            foreach (var d in ready)
            {
                var b = new Button { Content = d.Model, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(8, 0, 0, 0), FontSize = 12 };
                if (d.Serial == phone?.Serial) b.Style = S("AccentButton");
                b.Click += async (_, _) =>
                {
                    State.Current.PhoneSerial = d.Serial;
                    State.Save();
                    await CheckPhoneAsync(force: true);
                };
                row.Children.Add(b);
            }
        return row;
    }

    // ---------- a card ----------

    private UIElement Card(AppInfo a, ref bool changed)
    {
        var facts = Fact(a);
        var exists = facts.Exists;
        var written = facts.Written;
        var state = State.For(a.Id);
        var fresh = State.IsNewBuild(state, written, out var seenNow);
        changed |= seenNow;
        _running.TryGetValue(a.Path, out var pids);
        var running = pids is { Count: > 0 };
        var closing = _closing.Contains(a.Id);
        _jobs.TryGetValue(a.Id, out var job);
        var busy = job is { Done: false };
        var phoneApp = a.Kind == Kind.Phone;
        var hasSource = a.Source is not null && (File.Exists(a.Source) || Directory.Exists(a.Source));

        var card = new DockPanel { LastChildFill = true };

        // top strip: version (or what it is), project link
        var strip = new DockPanel { Margin = new Thickness(18, 10, 12, 10) };
        if (a.Project is { } project && Directory.Exists(project))
        {
            var link = new Button
            {
                Content = "PROJECT  ↗", FontSize = 11, Padding = new Thickness(6, 2, 6, 2), Background = Brushes.Transparent,
                BorderThickness = new Thickness(0), Foreground = R("Muted"), Cursor = Cursors.Hand, ToolTip = project
            };
            Named(link, $"Project folder for {a.Name}");
            link.Click += (_, _) => Shell(project);
            DockPanel.SetDock(link, Dock.Right);
            strip.Children.Add(link);
        }
        var version = facts.Version;
        strip.Children.Add(new TextBlock
        {
            Text = phoneApp ? (version is not null ? "APK v" + version : "APK") : version is not null ? "v" + version : "APP",
            FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
            Foreground = fresh ? R("Warn") : R("Accent")
        });
        var top = new Border { BorderBrush = R("Line"), BorderThickness = new Thickness(0, 0, 0, 1), Child = strip };
        DockPanel.SetDock(top, Dock.Top);
        card.Children.Add(top);

        // buttons at the bottom
        var buttons = Actions(a);
        buttons.Margin = new Thickness(18, 0, 18, 18);
        DockPanel.SetDock(buttons, Dock.Bottom);
        card.Children.Add(buttons);

        // icon, name, tagline, badges, description, dates, job
        var body = new StackPanel { Margin = new Thickness(18, 16, 18, 16), Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = $"Details of {a.Name}" };
        body.MouseLeftButtonUp += (_, _) => ShowDetails(a);
        var head = new DockPanel();
        BitmapSource? icon = ShellIcon.Get(facts.IconFile, 96, facts.IconWritten);
        if (!File.Exists(facts.IconFile) || (phoneApp && facts.IconFile == a.Path)) icon = Store.Icon(a.Repo) ?? Store.Icon(a.Repo?.Replace("-Android", "")) ?? icon;
        UIElement picture = icon is not null
            ? new Image { Source = icon, Width = 52, Height = 52 }
            : new Border { Width = 52, Height = 52, CornerRadius = new CornerRadius(12), Background = R("Card"),
                Child = new TextBlock { Text = a.Name[..1], FontSize = 22, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        if (picture is FrameworkElement fe) { fe.Margin = new Thickness(0, 0, 14, 0); fe.VerticalAlignment = VerticalAlignment.Top; }
        if (icon is not null) RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
        DockPanel.SetDock(picture, Dock.Left);
        head.Children.Add(picture);
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        names.Children.Add(new TextBlock { Text = a.Name, FontSize = 20, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        if (a.Tagline.Length > 0) names.Children.Add(new TextBlock { Text = a.Tagline, FontSize = 13, Foreground = R("Muted"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) });
        head.Children.Add(names);
        body.Children.Add(head);

        var badges = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
        if (busy) badges.Children.Add(Badge(job!.What.ToUpperInvariant() + "…", R("Accent")));
        else if (job is { Error: not null }) badges.Children.Add(Badge("FAILED", R("Danger")));
        if (phoneApp) PhoneBadges(a, badges, facts);
        else
        {
            if (facts.DriveAway) badges.Children.Add(Badge($"DRIVE {Drive(a)} NOT CONNECTED", R("Warn")));
            else if (!exists) badges.Children.Add(hasSource ? Badge("NOT INSTALLED", R("Muted")) : Badge("NOT FOUND", R("Danger")));
            if (closing) badges.Children.Add(Badge("CLOSING", R("Muted")));
            else if (running) badges.Children.Add(Badge("RUNNING", R("Good")));
            if (PcUpdate(a)) badges.Children.Add(Badge(UpdateText(facts), R("Warn")));
            else if (fresh) badges.Children.Add(Badge("NEW BUILD", R("Warn")));
            if (facts.StartsWithWindows) badges.Children.Add(Badge("STARTS WITH WINDOWS", R("Muted")));
            if (ReleaseUpdate(a)) badges.Children.Add(Badge($"v{Latest(a)!.Version} RELEASED", R("Warn")));
        }
        if (Saved(a).Hidden) badges.Children.Add(Badge("HIDDEN", R("Muted")));
        if (badges.Children.Count > 0) body.Children.Add(badges);

        var release = Latest(a);
        var description = facts.DriveAway ? $"It's at {a.Path}. Connect that drive to use it, or locate another copy."
            : exists || hasSource || release is not null ? a.Description : $"Not found at {a.Path}";
        body.Children.Add(new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap, FontSize = 13, Margin = new Thickness(0, 14, 0, 0), Foreground = exists ? R("Text") : R("Muted") });
        if (written is { } w)
        {
            var when = phoneApp ? $"APK built {w.ToLocalTime().ToString("MMM d, yyyy", CultureInfo.CurrentCulture)}"
                : $"Updated {w.ToLocalTime().ToString("MMM d, yyyy", CultureInfo.CurrentCulture)}";
            if (state.LastOpened is { } o && !phoneApp) when += $"  ·  opened {Ago(o)}";
            body.Children.Add(new TextBlock { Text = when, FontSize = 12, Foreground = R("Muted"), Margin = new Thickness(0, 8, 0, 0) });
        }
        if (job is not null) body.Children.Add(JobLine(job));
        card.Children.Add(body);

        return new Border
        {
            Background = R("Panel"),
            BorderBrush = busy || running ? R("Accent") : R("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Margin = new Thickness(Gap / 2, 0, Gap / 2, Gap),
            Child = card,
            Opacity = exists || hasSource || release is not null ? 1 : 0.65
        };
    }

    /// <summary>An app's buttons, on its card and in its details: the main ones (Open 0.1.0 / Update / Install …), Pin and ⋯.</summary>
    internal DockPanel Actions(AppInfo a)
    {
        var facts = Fact(a);
        var exists = facts.Exists;
        _running.TryGetValue(a.Path, out var pids);
        var running = pids is { Count: > 0 };
        var closing = _closing.Contains(a.Id);
        var busy = Busy(a);
        var hasSource = a.Source is not null && (File.Exists(a.Source) || Directory.Exists(a.Source));

        var buttons = new DockPanel { LastChildFill = true };
        var more = IconButton("\uE712", "More");
        Named(more, $"More for {a.Name}");
        more.Margin = new Thickness(8, 0, 0, 0);
        more.Click += (_, _) =>
        {
            var menu = MoreMenu(a);
            menu.PlacementTarget = more;
            // under the button, its right edge lined up with the button's (it opens towards the card, not off its side)
            menu.Placement = PlacementMode.Custom;
            menu.CustomPopupPlacementCallback = (popup, target, _) =>
            [
                new CustomPopupPlacement(new Point(target.Width - popup.Width, target.Height + 4), PopupPrimaryAxis.Horizontal),
                new CustomPopupPlacement(new Point(target.Width - popup.Width, -popup.Height - 4), PopupPrimaryAxis.Horizontal),
            ];
            menu.Opened += (_, _) => _menuOpen = true;
            menu.Closed += (_, _) =>
            {
                _menuOpen = false;
                if (_rebuildWaiting) Dispatcher.BeginInvoke(() => Rebuild());
            };
            menu.IsOpen = true;
        };
        DockPanel.SetDock(more, Dock.Right);
        buttons.Children.Add(more);

        var pinned = Saved(a).Pinned;
        // (the same whole pin both ways: Segoe's "pinned" glyph is only the pin's head and looked broken; a pinned app's pin
        // is in the accent color on a tinted button)
        var pin = IconButton("\uE718", pinned ? $"Unpin {a.Name}" : $"Pin {a.Name} to top");
        pin.Margin = new Thickness(8, 0, 0, 0);
        if (pinned)
        {
            ((TextBlock)pin.Content).Foreground = R("Accent");
            pin.Background = PinnedBg;
        }
        pin.Click += (_, _) => TogglePin(a);
        DockPanel.SetDock(pin, Dock.Right);
        buttons.Children.Add(pin);

        if (a.Kind == Kind.Phone) PhoneButtons(a, buttons, exists, busy, hasSource);
        else PcButtons(a, buttons, exists, running, closing, busy, hasSource, pids);
        return buttons;
    }

    private static string Drive(AppInfo a) => (Path.GetPathRoot(a.Path) ?? "").TrimEnd('\\');

    private static string UpdateText(AppFacts f) =>
        Catalog.Newer(f.SourceVersion, f.Version) ? $"UPDATE READY · v{f.SourceVersion}" : "UPDATE READY · NEWER CODE";

    private void PcButtons(AppInfo a, DockPanel buttons, bool exists, bool running, bool closing, bool busy, bool hasSource, List<int>? pids)
    {
        if (!exists)
        {
            // (its drive isn't connected: it is installed, so a second install isn't what the card offers)
            var away = Fact(a).DriveAway;
            if (!a.Discovered)
            {
                var locate = new Button { Content = "Locate…", IsEnabled = !busy, Padding = new Thickness(16, 8, 16, 8), Margin = new Thickness(away ? 0 : 8, 0, 0, 0), ToolTip = "It's on this PC already: find it or point at its file" };
                Named(locate, $"Locate {a.Name}");
                locate.Click += async (_, _) => await Locate(a);
                if (!away) DockPanel.SetDock(locate, Dock.Right);
                buttons.Children.Add(locate);
                if (away) return;
            }
            var release = Latest(a);
            var can = (release is not null || hasSource || a.Repo is not null) && !busy;
            var install = Primary(release is not null ? $"Install {release.Version}" : "Install", can, $"Install {a.Name}");
            install.Click += async (_, _) => await Install(a);
            buttons.Children.Add(install);
            return;
        }
        if (running && Procs.CanClose(a))
        {
            var close = new Button { Content = closing ? "Closing…" : "Close", IsEnabled = !closing && !busy, Padding = new Thickness(16, 8, 16, 8), Margin = new Thickness(8, 0, 0, 0) };
            Named(close, $"Close {a.Name}");
            close.Click += async (_, _) => await CloseApp(a, pids!);
            DockPanel.SetDock(close, Dock.Right);
            buttons.Children.Add(close);
        }
        var update = ReleaseUpdate(a) || PcUpdate(a);
        if (update)
        {
            var b = new Button { Content = "Update", Style = S("AccentButton"), Padding = new Thickness(16, 8, 16, 8), Margin = new Thickness(8, 0, 0, 0), IsEnabled = !busy };
            Named(b, $"Update {a.Name}");
            b.ToolTip = ReleaseUpdate(a) ? $"Install {Latest(a)!.Version} from GitHub" : "Build it from its project's newer code";
            b.Click += async (_, _) => await Update(a);
            DockPanel.SetDock(b, Dock.Right);
            buttons.Children.Add(b);
        }
        var openText = (running ? "Show" : "Open") + (Fact(a).Version is { } v ? "  " + v : "");
        var open = new Button { Content = openText, Padding = new Thickness(16, 8, 16, 8), IsEnabled = !closing && !busy };
        if (!running && !update) open.Style = S("AccentButton");
        Named(open, $"{(running ? "Show" : "Open")} {a.Name}");
        open.Click += (_, _) => Open(a);
        buttons.Children.Add(open);
    }

    private void PhoneButtons(AppInfo a, DockPanel buttons, bool exists, bool busy, bool hasSource)
    {
        var phone = Phone();
        var on = OnThePhone(a);
        var release = Latest(a);
        // the one thing to do next, as the main button
        Button main;
        if (!exists && phone is not null && on is null && release is not null)
        {
            main = Primary("Install on phone", !busy, $"Download {a.Name} and install it on the phone");
            main.Click += async (_, _) => await PhoneJob(a, build: false, install: true, download: release);
        }
        else if (!exists && release is not null)
        {
            main = Primary($"Download APK {release.Version}", !busy, $"Download the {a.Name} APK");
            main.Click += async (_, _) => await PhoneJob(a, build: false, install: false, download: release);
        }
        else if (!exists)
        {
            main = Primary("Build APK", hasSource && !busy, $"Build the {a.Name} APK");
            main.Click += async (_, _) => await PhoneJob(a, build: true, install: false);
        }
        else if (phone is not null && on is null)
        {
            main = Primary("Install on phone", !busy, $"Install {a.Name} on the phone");
            main.Click += async (_, _) => await PhoneJob(a, build: !ApkReleaseNewer(a) && ApkOutOfDate(a), install: true, download: ApkReleaseNewer(a) ? release : null);
        }
        else if (phone is not null && on is not null && ApkReleaseNewer(a) && Catalog.Newer(release!.Version, on.Name))
        {
            main = Primary("Update phone", !busy, $"Download {a.Name} {release.Version} and install it on the phone");
            main.Click += async (_, _) => await PhoneJob(a, build: false, install: true, download: release);
        }
        else if (phone is not null && (PhoneBehind(a) || (ApkOutOfDate(a) && PhoneBehindProject(a))))
        {
            main = Primary("Update phone", !busy, $"Update {a.Name} on the phone");
            main.Click += async (_, _) => await PhoneJob(a, build: ApkOutOfDate(a), install: true);
        }
        else if (ApkReleaseNewer(a))
        {
            main = Primary($"Download APK {release!.Version}", !busy, $"Download the {a.Name} APK");
            main.Click += async (_, _) => await PhoneJob(a, build: false, install: false, download: release);
        }
        else if (ApkOutOfDate(a))
        {
            main = Primary("Build APK", hasSource && !busy, $"Build the {a.Name} APK");
            main.Click += async (_, _) => await PhoneJob(a, build: true, install: false);
        }
        else
        {
            main = new Button { Content = phone is not null ? "Up to date" : "Show file", Padding = new Thickness(16, 8, 16, 8), IsEnabled = phone is null && !busy };
            Named(main, $"Show the {a.Name} APK");
            main.Click += (_, _) => DeckUpdates.FolderWindow.Show(a.Path);
        }
        buttons.Children.Add(main);
    }

    private void PhoneBadges(AppInfo a, WrapPanel badges, AppFacts facts)
    {
        if (!facts.Exists) badges.Children.Add(Badge(Latest(a) is { } r ? $"v{r.Version} ON GITHUB" : "NO APK YET", R("Muted")));
        else if (ApkReleaseNewer(a)) badges.Children.Add(Badge($"v{Latest(a)!.Version} RELEASED", R("Warn")));
        else if (ApkOutOfDate(a)) badges.Children.Add(Badge(Catalog.Newer(facts.SourceVersion, facts.Version) ? $"NEWER CODE · v{facts.SourceVersion}" : "NEWER CODE", R("Warn")));
        if (Phone() is null) return;
        var on = OnThePhone(a);
        if (on is null) badges.Children.Add(Badge("NOT ON PHONE", R("Muted")));
        else if (PhoneBehind(a)) badges.Children.Add(Badge($"PHONE HAS v{on.Name}", R("Warn")));
        else badges.Children.Add(Badge($"ON PHONE · v{on.Name}", R("Good")));
    }

    private Button Primary(string text, bool enabled, string name)
    {
        var b = new Button { Content = text, Padding = new Thickness(16, 8, 16, 8), IsEnabled = enabled };
        if (enabled) b.Style = S("AccentButton");
        Named(b, name);
        return b;
    }

    /// <summary>The job's step while it runs, or how it ended, with a link to everything it printed.</summary>
    private UIElement JobLine(Job job)
    {
        var row = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        var log = new Button
        {
            Content = "LOG", FontSize = 11, Padding = new Thickness(6, 1, 6, 1), Background = Brushes.Transparent,
            Foreground = R("Muted"), Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Top
        };
        Named(log, $"Show what {job.What} {job.App.Name} printed");
        log.Click += (_, _) => new LogWindow(this, job).Show();
        DockPanel.SetDock(log, Dock.Right);
        row.Children.Add(log);
        var text = !job.Done ? job.Step
            : job.Error is { } e ? e
            : $"{job.What}: done {Ago(job.Started.ToUniversalTime())}";
        var line = new TextBlock
        {
            Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12,
            Foreground = !job.Done ? R("Accent") : job.Error is not null ? R("Danger") : R("Good")
        };
        if (!job.Done) _jobText[job.App.Id] = line;
        row.Children.Add(line);
        return row;
    }

    private ContextMenu MoreMenu(AppInfo a)
    {
        var menu = new ContextMenu();
        MenuItem Item(ItemsControl into, string header, bool enabled, Action click, bool danger = false)
        {
            // (a TextBlock of its own: the theme's TextBlock color would win over the item's)
            var item = new MenuItem { Header = danger ? new TextBlock { Text = header, Foreground = R("Danger") } : header, IsEnabled = enabled };
            item.Click += (_, e) => { e.Handled = true; click(); };
            into.Items.Add(item);
            return item;
        }
        void ShortcutItem(string what, string folder)
        {
            var there = Shortcuts.Exists(folder, a.Name, a.Path);
            Item(menu, (there ? "Remove " : "Add ") + what, Fact(a).Exists, () => SetShortcut(a, folder, !there));
        }
        void Line(ItemsControl into) { if (into.Items.Count > 0 && into.Items[^1] is not Separator) into.Items.Add(new Separator()); }

        var facts = Fact(a);
        var busy = Busy(a);
        var hasSource = a.Source is not null && (File.Exists(a.Source) || Directory.Exists(a.Source));
        var releases = Releases(a);
        var phoneApp = a.Kind == Kind.Phone;

        // Choose version: every release that has the app's file
        var choose = new MenuItem { Header = "Choose version", IsEnabled = releases.Count > 0 && !busy };
        foreach (var r in releases)
        {
            var mine = facts.Exists && r.Version == facts.Version;
            var label = (mine ? "✓  " : "      ") + r.Version + (r.Date is { } d ? "  ·  " + d.ToLocalTime().ToString("MMM d, yyyy", CultureInfo.CurrentCulture) : "")
                        + (r == releases[0] ? "  (latest)" : "");
            Item(choose, label, !mine, async () => await ChooseVersion(a, r));
        }
        menu.Items.Add(choose);
        Item(menu, "Release notes", releases.Count > 0, () => ShowReleaseNotes(a));

        if (phoneApp)
        {
            var phone = Phone();
            var on = OnThePhone(a);
            Item(menu, on is null ? "Install on the phone" : "Install on the phone again", phone is not null && (facts.Exists || releases.Count > 0) && !busy,
                async () => await PhoneJob(a, build: false, install: true, download: facts.Exists ? null : releases.FirstOrDefault()));
            Item(menu, "Show in folder", facts.Exists, () => DeckUpdates.FolderWindow.Show(a.Path));
            Item(menu, "Reinstall", releases.Count > 0 && !busy, async () => await PhoneJob(a, build: false, install: phone is not null && on is not null, download: releases[0]));
            Item(menu, "Remove from the phone…", phone is not null && on is not null && !busy, async () => await RemoveFromPhone(a), danger: true);
        }
        else
        {
            Item(menu, "Open", facts.Exists && !busy, () => Open(a));
            Item(menu, "Launch options…", facts.Exists, () => LaunchOptions(a));
            Item(menu, "Show in folder", facts.Exists, () => DeckUpdates.FolderWindow.Show(a.Path));
            if (!a.Discovered) Item(menu, facts.Exists ? "Change location…" : "Locate…", !busy, async () => await Locate(a));
            if (facts.DriveAway) Item(menu, "Install another copy…", !busy && (releases.Count > 0 || a.Repo is not null), async () => await Install(a));
            ShortcutItem("desktop shortcut", Shortcuts.Desktop);
            ShortcutItem("Start menu shortcut", Shortcuts.StartMenu);
            Item(menu, "Reinstall", facts.Exists && !busy && (releases.Count > 0 || hasSource), async () => await Reinstall(a));
            if (!a.SelfUpdating) Item(menu, "Uninstall…", facts.Exists && !busy, async () => await Uninstall(a), danger: true);
        }

        Line(menu);
        if (a.Repo is { } repo)
        {
            Item(menu, "GitHub repository", true, () => Shell(Store.RepoUrl(repo)));
            Item(menu, "All releases", true, () => Shell(Store.ReleasesUrl(repo)));
            Line(menu);
        }
        Item(menu, Saved(a).Pinned ? "Unpin" : "Pin to top", true, () => TogglePin(a));
        Item(menu, Saved(a).Hidden ? "Show app" : "Hide app", true, () => ToggleHidden(a));

        // what comes from the project on this PC (building it, its folders, the last job's log)
        var project = new MenuItem { Header = "Project" };
        if (phoneApp) Item(project, facts.Exists ? "Build the APK again" : "Build the APK", hasSource && !busy, async () => await PhoneJob(a, build: true, install: false));
        else if (!a.SelfUpdating)
            Item(project, facts.Exists ? (PcUpdate(a) ? "Update from its project" : "Build again from its project") : "Install from its project",
                hasSource && !busy, async () => await Publish(a));
        if (a.DataDir is { } data) Item(project, "Open its data folder", Directory.Exists(data), () => Shell(data));
        if (a.Project is { } folder && Directory.Exists(folder)) Item(project, "Open the project folder", true, () => Shell(folder));
        if (_jobs.TryGetValue(a.Id, out var job)) Item(project, "Show the last log", true, () => new LogWindow(this, job).Show());
        if (project.Items.Count > 0) { Line(menu); menu.Items.Add(project); }
        return menu;
    }

    private static string Ago(DateTime utc)
    {
        var span = DateTime.UtcNow - utc;
        if (span.TotalMinutes < 1) return "just now";
        if (span.TotalHours < 1) return $"{(int)span.TotalMinutes} min ago";
        if (span.TotalDays < 1) return $"{(int)span.TotalHours} h ago";
        if (span.TotalDays < 2) return "yesterday";
        return utc.ToLocalTime().ToString("MMM d", CultureInfo.CurrentCulture);
    }

    private UIElement Badge(string text, Brush color) => new Border
    {
        BorderBrush = color, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4),
        Padding = new Thickness(7, 2, 7, 2), Margin = new Thickness(0, 0, 6, 6),
        Child = new TextBlock { Text = text, FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = color }
    };

    private TextBlock Label(string text, Thickness margin) => new()
    {
        Text = text, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = R("Muted"), Margin = margin, VerticalAlignment = VerticalAlignment.Center
    };

    private static Button IconButton(string glyph, string tip)
    {
        var b = new Button
        {
            Content = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 15 },
            Width = 38, Height = 36, Padding = new Thickness(0), ToolTip = tip
        };
        Named(b, tip);
        return b;
    }

    // ---------- doing ----------

    private void Open(AppInfo a)
    {
        try
        {
            _running.TryGetValue(a.Path, out var pids);
            var extra = Saved(a).LaunchArgs is { Length: > 0 } more ? more : null;
            Procs.Open(extra is null ? a : a with { OpenArgs = string.Join(" ", new[] { a.OpenArgs, extra }.Where(x => !string.IsNullOrWhiteSpace(x))) }, pids);
            var s = State.For(a.Id);
            s.LastOpened = DateTime.UtcNow;
            if (Catalog.Written(a) is { } w) s.SeenWrite = w;
            State.Save();
            _signature = "";   // redraw: the new-build mark is gone, "opened" changed
            _ = CheckAsync();
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223) { }   // the UAC prompt was cancelled
        catch (Exception e)
        {
            Log.Write(e, "Open " + a.Name);
            Ask.Show(this, $"{a.Name} didn't start", e.Message, ["OK"]);
        }
    }

    private async Task CloseApp(AppInfo a, List<int> pids)
    {
        _closing.Add(a.Id);
        Rebuild();
        try { await Procs.CloseAsync(a, pids); }
        catch (Exception e) { Log.Write(e, "Close " + a.Name); }
        finally
        {
            _closing.Remove(a.Id);
            await CheckAsync(force: true);
        }
    }

    /// <summary>Whether the app may be ended if it runs (TapDeck has no clean quit: asked first). False = don't go on.</summary>
    private bool MayStop(AppInfo a, string doing, out bool mayEnd)
    {
        mayEnd = false;
        if (!_running.ContainsKey(a.Path)) return true;
        switch (Work.HowToStop(a))
        {
            case StopWay.End:
                var (answer, _) = Ask.Show(this, $"{a.Name} is running",
                    $"{a.Name} has no way to be asked to close, so {Brand.Name} ends it for {doing} and starts it again afterwards.",
                    ["End it and go on", "Cancel"]);
                mayEnd = answer == "End it and go on";
                return mayEnd;
            case StopWay.UserMust:
                Ask.Show(this, $"{a.Name} is open", $"Close {a.Name} first (it runs as admin, so {Brand.Name} can't close it), then try again.", ["OK"]);
                return false;
            default:
                return true;
        }
    }

    /// <summary>Starts a job for an app: shows it on the card, redraws as it moves on, refreshes everything when it ends.</summary>
    private async Task<Job> Start(AppInfo a, string what, Func<Job, Task> steps)
    {
        var job = new Job(a, what);
        _jobs[a.Id] = job;
        job.Changed += () => Dispatcher.BeginInvoke(() => JobChanged(job));
        Rebuild();
        await Work.Run(job, steps);
        await CheckAsync(force: true);
        await CheckPhoneAsync(force: true);
        return job;
    }

    private async Task Publish(AppInfo a)
    {
        var fresh = !Fact(a).Exists;
        if (!MayStop(a, "the update", out var mayEnd)) return;
        var job = await Start(a, fresh ? "Installing" : "Updating", j => Work.Publish(j, mayEnd));
        if (job.Error is null && Catalog.Written(a) is { } w)
        {
            State.For(a.Id).SeenWrite = w;   // built here: not a "new build" to point out
            State.Save();
            Rebuild();
        }
    }

    /// <summary>An app's own Uninstall button (via "--uninstall Name"): the same questions as Uninstall… in its menu.</summary>
    public void UninstallByName(string name)
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Show();
        Activate();
        if (_apps.FirstOrDefault(a => a.Kind != Kind.Phone && a.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is not { } app)
        {
            Ask.Show(this, $"{name} isn't one of {Brand.Name}'s apps", $"Uninstall it from Windows' Settings › Apps instead.", ["OK"]);
            return;
        }
        _ = Uninstall(app);
    }

    private async Task Uninstall(AppInfo a)
    {
        var data = a.DataDir is { } d && Directory.Exists(d) ? d : null;
        var (answer, ticked) = Ask.Show(this, $"Uninstall {a.Name}?",
            $"{Brand.Name} closes it, takes away its Start with Windows, right-click menus and shortcuts (saved as .reg files first), " +
            $"and moves {(a.Located ? a.Path : Path.GetDirectoryName(a.Path))} to the Recycle Bin." +
            (a.Source is not null ? " Its project stays, so it can be installed again from here." : ""),
            ["Uninstall", "Cancel"], data is not null ? $"Also move its settings and data to the Recycle Bin ({data})" : null, danger: true);
        if (answer != "Uninstall") return;
        if (!MayStop(a, "the uninstall", out var mayEnd)) return;
        var job = await Start(a, "Uninstalling", j => Cleanup.Uninstall(j, ticked, mayEnd));
        if (job.Error is null) State.Current.Apps.Remove(a.Id);
        await PlacesChangedAsync();
    }

    private async Task PhoneJob(AppInfo a, bool build, bool install, Release? download = null)
    {
        var serial = Phone()?.Serial;
        if (install && serial is null)
        {
            Ask.Show(this, "No phone connected", "Plug the phone in with USB debugging on, unlock it, then try again.", ["OK"]);
            return;
        }
        var what = download is not null ? (install ? "Downloading and installing" : "Downloading the APK")
            : build && install ? "Building and installing" : build ? "Building the APK" : "Installing on the phone";
        await Start(a, what, async j =>
        {
            if (download is not null) await Work.DownloadApk(j, download);
            else if (build) await Work.BuildApk(j);
            if (install) await Work.InstallOnPhone(j, serial!);
        });
    }

    private async Task RemoveFromPhone(AppInfo a)
    {
        if (Phone()?.Serial is not { } serial) return;
        var (answer, _) = Ask.Show(this, $"Remove {a.Name} from the phone?",
            $"Its data on the phone goes with it ({a.Package}). The APK here stays, so it can be installed again.", ["Remove", "Cancel"], danger: true);
        if (answer != "Remove") return;
        await Start(a, "Removing from the phone", j => Work.RemoveFromPhone(j, serial));
    }

    /// <summary>Everything that's ready: PC apps with a newer release (or newer code in their project), APKs behind their release
    /// or project, phone apps behind their APK. One after the other; apps that run are closed and started again.</summary>
    private async Task UpdateAll()
    {
        var ready = _apps.Where(a => !Busy(a) && !Saved(a).Hidden && HasUpdate(a)).ToList();
        if (ready.Count == 0) return;
        var (answer, _) = Ask.Show(this, "Update all?",
            $"{string.Join(", ", ready.Select(a => a.Name))}.\n\nRunning apps are closed for their update and started again. Phone apps are installed only where the phone already has them.",
            ["Update all", "Cancel"]);
        if (answer != "Update all") return;

        var jobs = new List<Task>();
        var serial = Phone()?.Serial;
        foreach (var a in ready)
        {
            if (a.Kind != Kind.Phone)
            {
                if (!MayStop(a, "the update", out var mayEnd)) continue;
                if (ReleaseUpdate(a) && Latest(a) is { } r) jobs.Add(Start(a, "Updating", j => Work.InstallRelease(j, r, a.Path, mayEnd)));
                else jobs.Add(Start(a, "Updating", j => Work.Publish(j, mayEnd)));
                continue;
            }
            var on = OnThePhone(a);
            var download = ApkReleaseNewer(a) ? Latest(a) : null;
            var build = download is null && ApkOutOfDate(a);
            var install = serial is not null && on is not null &&
                          (download is not null ? Catalog.Newer(download.Version, on.Name) : PhoneBehind(a) || PhoneBehindProject(a));
            if (download is null && !build && !install) continue;
            jobs.Add(Start(a, download is not null ? "Downloading the APK" : build ? "Building the APK" : "Installing on the phone", async j =>
            {
                if (download is not null) await Work.DownloadApk(j, download);
                else if (build) await Work.BuildApk(j);
                if (install) await Work.InstallOnPhone(j, serial!);
            }));
        }
        await Task.WhenAll(jobs);
        foreach (var a in ready)
            if (a.Kind != Kind.Phone && _jobs.TryGetValue(a.Id, out var j) && j.Error is null && Catalog.Written(a) is { } w) State.For(a.Id).SeenWrite = w;
        State.Save();
        Rebuild();
    }

    // ---------- installing from GitHub ----------

    /// <summary>Install: the latest GitHub release into the folder picked in the install dialog (built from its project when
    /// it has no release yet and the project is on this PC).</summary>
    private async Task Install(AppInfo a)
    {
        var info = await Store.EnsureAsync(a.Repo);
        var release = Latest(a);
        if (release is null)
        {
            if (a.Source is not null && File.Exists(a.Source)) { await Publish(a); return; }
            Ask.Show(this, $"{a.Name} can't be installed yet",
                info is null ? "GitHub couldn't be reached. Check the internet connection, then try again."
                    : $"{a.Name} has no release with {a.AssetName} on GitHub yet.", ["OK"]);
            return;
        }
        await InstallInto(a, release);
    }

    /// <summary>A first install of the given release: asks for the folder, downloads it there, remembers where it went.</summary>
    private async Task InstallInto(AppInfo a, Release release)
    {
        var root = InstallFolder.Show(this, a.Name, State.Current.InstallRoot ?? Catalog.AppsRoot, Catalog.AppsRoot);
        if (root is null) return;
        var usual = Catalog.Usual(a);
        var target = Catalog.InstallTarget(usual, root);
        var job = await Start(a, "Installing", j => Work.InstallRelease(j, release, target, mayEnd: false));
        if (job.Error is not null) return;

        State.Current.InstallRoot = string.Equals(root.TrimEnd('\\'), Catalog.AppsRoot.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) ? null : root;
        var s = State.For(a.Id);
        s.InstallPath = string.Equals(target, usual.Path, StringComparison.OrdinalIgnoreCase) ? null : target;
        s.LocatedPath = null;
        if (Catalog.Written(target) is { } w) s.SeenWrite = w;
        State.Save();
        _apps = Catalog.Load();
        await CheckAsync(force: true);
    }

    /// <summary>Update: the newer release when there is one, else a build from its project's newer code.</summary>
    private async Task Update(AppInfo a)
    {
        if (ReleaseUpdate(a) && Latest(a) is { } r) await FromRelease(a, r, "Updating");
        else await Publish(a);
    }

    /// <summary>Downloads the given release over the installed app (closing it first, starting it again after).</summary>
    private async Task FromRelease(AppInfo a, Release r, string what)
    {
        if (!MayStop(a, "the update", out var mayEnd)) return;
        var job = await Start(a, what, j => Work.InstallRelease(j, r, a.Path, mayEnd));
        if (job.Error is null && Catalog.Written(a) is { } w)
        {
            State.For(a.Id).SeenWrite = w;
            State.Save();
            Rebuild();
        }
    }

    private async Task Reinstall(AppInfo a)
    {
        var release = Latest(a);
        var (answer, _) = Ask.Show(this, $"Reinstall {a.Name}?",
            release is not null
                ? $"{Brand.Name} downloads {a.Name} {release.Version} from GitHub again and puts it in place of the one in {Path.GetDirectoryName(a.Path)}. Its settings and data stay."
                : $"{Brand.Name} builds {a.Name} again from its project. Its settings and data stay.",
            ["Reinstall", "Cancel"]);
        if (answer != "Reinstall") return;
        if (release is not null) await FromRelease(a, release, "Reinstalling");
        else await Publish(a);
    }

    private async Task ChooseVersion(AppInfo a, Release r)
    {
        var latest = Latest(a);
        var older = latest is not null && r != latest;
        if (a.Kind == Kind.Phone)
        {
            var phone = Phone() is not null && OnThePhone(a) is not null;
            var (ok, _) = Ask.Show(this, $"{a.Name} {r.Version}?",
                $"{Brand.Name} downloads the {r.Version} APK" + (phone ? " and installs it on the phone." : ".") +
                (older && phone ? " Android doesn't put an older version over a newer one: remove the app from the phone first if it has a newer one." : ""),
                [$"Get {r.Version}", "Cancel"]);
            if (ok == $"Get {r.Version}") await PhoneJob(a, build: false, install: phone, download: r);
            return;
        }
        var installed = Fact(a).Exists;
        var (answer, _) = Ask.Show(this, $"{a.Name} {r.Version}?",
            (installed ? $"{Brand.Name} puts {a.Name} {r.Version} in place of {Fact(a).Version ?? "the installed one"}. Its settings and data stay."
                       : $"{Brand.Name} installs {a.Name} {r.Version}.") +
            (older ? $"\n\n{a.Name} installs the latest release by itself when it starts, unless its Settings › Updates is turned off." : ""),
            [$"Install {r.Version}", "Cancel"]);
        if (answer != $"Install {r.Version}") return;
        if (installed) await FromRelease(a, r, "Installing " + r.Version);
        else await InstallInto(a, r);
    }

    // ---------- the rest of the ⋯ menu ----------

    internal void ShowReleaseNotes(AppInfo a)
    {
        var releases = Releases(a);
        var version = Fact(a).Version;
        if ((releases.FirstOrDefault(r => r.Version == version) ?? releases.FirstOrDefault()) is not { } r) return;
        new ReleaseNotesWindow(this, Updater.AppPalette(), a.Name, r.Version, r.Date, r.Notes,
            $"https://github.com/{Store.Owner}/{a.Repo}/issues/new/choose", showDontShowAgain: false).ShowDialog();
    }

    internal void TogglePin(AppInfo a)
    {
        var s = State.For(a.Id);
        s.Pinned = !s.Pinned;
        State.Save();
        Rebuild();
    }

    private void ToggleHidden(AppInfo a)
    {
        var s = State.For(a.Id);
        s.Hidden = !s.Hidden;
        State.Save();
        Rebuild();
    }

    private void LaunchOptions(AppInfo a)
    {
        var s = State.For(a.Id);
        if (Ask.Text(this, $"{a.Name}: launch options", "Extra command-line arguments, used whenever AppDeck opens it (and in its shortcuts). Leave empty for none.",
                s.LaunchArgs ?? "") is not { } args) return;
        s.LaunchArgs = args.Trim().Length > 0 ? args.Trim() : null;
        State.Save();
        foreach (var folder in new[] { Shortcuts.Desktop, Shortcuts.StartMenu })
            if (Shortcuts.Exists(folder, a.Name, a.Path)) SetShortcut(a, folder, on: true);
    }

    private void SetShortcut(AppInfo a, string folder, bool on)
    {
        try
        {
            if (on) Shortcuts.Create(folder, a.Name, a.Path, string.Join(" ", new[] { a.OpenArgs, Saved(a).LaunchArgs }.Where(x => !string.IsNullOrWhiteSpace(x))));
            else Shortcuts.Remove(folder, a.Name, a.Path);
        }
        catch (Exception e)
        {
            Log.Write(e, "Shortcut " + a.Name);
            Ask.Show(this, $"The shortcut wasn't {(on ? "made" : "removed")}", e.Message, ["OK"]);
        }
    }

    internal void ShowDetails(AppInfo a)
    {
        if (_details is { IsLoaded: true })
        {
            _details.ShowApp(a);
            _details.Activate();
            return;
        }
        _details = new DetailsWindow(this, a);
        _details.Closed += (_, _) => _details = null;
        _details.Show();
    }

    internal void OpenUrl(string url) => Shell(url);

    private void Shell(string file, string args = "")
    {
        try { Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true }); }
        catch (Exception e) { Log.Write(e, "Shell " + file); }
    }
}
