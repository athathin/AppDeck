using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AppDeck.Services;
using DeckUpdates;

namespace AppDeck;

/// <summary>
/// An app's page (a click on its card): icon, name, tagline, installed → released, links to its website, GitHub and releases,
/// the same buttons as the card; its screenshots with their captions, what it is, its features, and the latest release with
/// its notes. ‹ › go to the app before / after it on the page. The words and pictures come from its GitHub README (kept in
/// AppDeck's data folder), so it reads the same offline once seen.
/// </summary>
internal sealed class DetailsWindow : Window
{
    private readonly MainWindow _main;
    private AppInfo _app;
    private int _shot;
    private readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly Border _header = new();
    private readonly Border _viewer = new();
    private readonly Dictionary<string, BitmapImage?> _pictures = new(StringComparer.OrdinalIgnoreCase);

    public DetailsWindow(MainWindow main, AppInfo app)
    {
        _main = main;
        _app = app;
        Owner = main;
        Title = app.Name;
        Width = Math.Min(1300, SystemParameters.WorkArea.Width - 60);
        Height = Math.Min(1000, SystemParameters.WorkArea.Height - 40);
        MinWidth = 760;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = R("Bg");
        Foreground = R("Text");
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        UseLayoutRounding = true;
        ShowInTaskbar = false;
        App.DarkTitleBar(this);
        _header.Background = R("Panel");
        _header.BorderBrush = R("Line");
        _header.BorderThickness = new Thickness(0, 0, 0, 1);
        _viewer.Margin = new Thickness(0, 0, 0, 24);
        Content = _scroll;
        PreviewKeyDown += OnKey;
        Build();
    }

    private static Brush R(string key) => (Brush)Application.Current.Resources[key];
    private static readonly FontFamily Mono = new("Cascadia Mono, Consolas");

    public void ShowApp(AppInfo app)
    {
        _app = app;
        _shot = 0;
        Build();
        _scroll.ScrollToTop();
    }

    /// <summary>The main window redrew (a job moved on, an app started …): the top part follows it.</summary>
    public void Refresh()
    {
        _app = _main.Current(_app);
        if (!ReferenceEquals(Store.Get(_app.Repo), _shown)) Build();   // GitHub was read again: everything may differ
        else _header.Child = Header();
    }

    private StoreInfo? _shown;

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox) return;
        switch (e.Key)
        {
            case Key.Escape: Close(); break;
            case Key.Left: Shot(-1); break;
            case Key.Right: Shot(+1); break;
            case Key.PageUp: Step(-1); break;
            case Key.PageDown: Step(+1); break;
            default: return;
        }
        e.Handled = true;
    }

    /// <summary>The app before / after this one on the main page.</summary>
    private void Step(int by)
    {
        var list = _main.VisibleApps;
        if (list.Count == 0) return;
        var i = list.ToList().FindIndex(x => x.Id == _app.Id);
        ShowApp(list[((i < 0 ? 0 : i + by) % list.Count + list.Count) % list.Count]);
    }

    private void Build()
    {
        Title = _app.Name;
        var info = _shown = Store.Get(_app.Repo);
        // the header and the picture viewer are kept from page to page: take them off the old page first
        // (WPF won't put an element in a second parent: the new page would stop at the header)
        foreach (var kept in new FrameworkElement[] { _header, _viewer })
            if (kept.Parent is Panel old) old.Children.Remove(kept);
        var page = new StackPanel();
        _header.Child = Header();
        page.Children.Add(_header);

        var body = new Grid { Margin = new Thickness(32, 28, 32, 10) };
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.35, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var left = new StackPanel();
        if (info?.Shots.Count > 0)
        {
            left.Children.Add(_viewer);
            ShowShot(info);
        }
        var about = info?.About.Count > 0 ? info.About : [_app.Description];
        foreach (var p in about)
            left.Children.Add(new TextBlock { Text = p, TextWrapping = TextWrapping.Wrap, FontSize = 15, LineHeight = 23, Margin = new Thickness(0, left.Children.Count == 0 ? 0 : 18, 0, 0) });
        if (info is null)
            left.Children.Add(new TextBlock
            {
                Text = _app.Repo is null ? "This app isn't on GitHub, so there's nothing more to show." : "Its screenshots and features show once AppDeck has reached GitHub.",
                FontSize = 13, Foreground = R("Muted"), Margin = new Thickness(0, 14, 0, 0), TextWrapping = TextWrapping.Wrap
            });
        Grid.SetColumn(left, 0);
        body.Children.Add(left);

        var right = new StackPanel();
        right.Children.Add(Heading("01", "FEATURES"));
        var features = info?.Features ?? [];
        if (features.Count == 0)
            right.Children.Add(new TextBlock { Text = _app.Tagline.Length > 0 ? _app.Tagline + "." : "No features listed.", Foreground = R("Muted"), FontSize = 14 });
        for (var i = 0; i < features.Count; i++) right.Children.Add(FeatureBox(i + 1, features[i]));
        Grid.SetColumn(right, 2);
        body.Children.Add(right);
        page.Children.Add(body);

        page.Children.Add(LatestRelease());
        _scroll.Content = page;
    }

    // ---------- the top ----------

    private UIElement Header()
    {
        var facts = _main.FactsFor(_app);
        var info = Store.Get(_app.Repo);
        var latest = MainWindow.Latest(_app);
        var grid = new Grid { Margin = new Thickness(32, 22, 32, 26) };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel();
        left.Children.Add(new TextBlock { Text = "APP DETAILS", FontFamily = Mono, FontSize = 12, Foreground = R("Muted"), Margin = new Thickness(0, 0, 0, 16) });
        var head = new DockPanel();
        BitmapSource? icon = ShellIcon.Get(facts.IconFile, 256, facts.IconWritten);
        if (!File.Exists(facts.IconFile) || (_app.Kind == Kind.Phone && facts.IconFile == _app.Path)) icon = Store.Icon(_app.Repo) ?? Store.Icon(_app.Repo?.Replace("-Android", "")) ?? icon;
        UIElement picture = icon is not null
            ? new Image { Source = icon, Width = 112, Height = 112 }
            : new Border
            {
                Width = 112, Height = 112, CornerRadius = new CornerRadius(18), Background = R("Card"),
                Child = new TextBlock { Text = _app.Name[..1], FontSize = 44, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            };
        if (icon is not null) RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
        ((FrameworkElement)picture).Margin = new Thickness(0, 0, 20, 0);
        DockPanel.SetDock(picture, Dock.Left);
        head.Children.Add(picture);
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        names.Children.Add(new TextBlock { Text = _app.Name, FontSize = 36, FontWeight = FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis });
        var tagline = info?.Tagline ?? _app.Tagline;
        if (tagline.Length > 0) names.Children.Add(new TextBlock { Text = tagline, FontSize = 17, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap });
        names.Children.Add(new TextBlock { Text = StatusLine(facts, latest), FontSize = 14, Foreground = R("Muted"), Margin = new Thickness(0, 10, 0, 0), TextWrapping = TextWrapping.Wrap });
        head.Children.Add(names);
        left.Children.Add(head);

        if (_app.Repo is { } repo)
        {
            var links = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 22, 0, 0) };
            foreach (var (text, url) in new[] { ("GITHUB", Store.RepoUrl(repo)), ("RELEASES", Store.ReleasesUrl(repo)) })
            {
                var b = new Button
                {
                    Content = text + "  ↗", FontFamily = Mono, FontSize = 12, FontWeight = FontWeights.Bold, Padding = new Thickness(14, 8, 14, 8),
                    Margin = new Thickness(0, 0, 10, 0), ToolTip = url
                };
                System.Windows.Automation.AutomationProperties.SetName(b, $"{text.ToLowerInvariant()} of {_app.Name}");
                b.Click += (_, _) => _main.OpenUrl(url);
                links.Children.Add(b);
            }
            left.Children.Add(links);
        }
        Grid.SetColumn(left, 0);
        grid.Children.Add(left);

        var right = new StackPanel { Margin = new Thickness(24, 0, 0, 0), Width = 440 };
        var nav = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 0, 28) };
        nav.Children.Add(NavButton("", "The app before", () => Step(-1)));
        nav.Children.Add(NavButton("", "The app after", () => Step(+1)));
        nav.Children.Add(NavButton("", "Close", Close));
        right.Children.Add(nav);
        var actions = _main.Actions(_app);
        right.Children.Add(actions);
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        return grid;
    }

    /// <summary>"0.1.0 installed → 0.1.1 released · Dec 11, 2026" and the like.</summary>
    private string StatusLine(AppFacts facts, Release? latest)
    {
        var phone = _app.Kind == Kind.Phone;
        var have = facts.Exists ? (phone ? $"APK {facts.Version ?? "here"}" : $"{facts.Version ?? "A version"} installed") : phone ? "No APK yet"
            : facts.DriveAway ? $"On drive {Path.GetPathRoot(_app.Path)?.TrimEnd('\\')}, which isn't connected" : "Not installed";
        if (latest is null) return have + (_app.Repo is null ? "" : Store.Get(_app.Repo) is null ? " · GitHub not read yet" : " · no release on GitHub yet");
        var date = latest.Date is { } d ? " · " + d.ToLocalTime().ToString("MMM d, yyyy", CultureInfo.CurrentCulture) : "";
        if (facts.Exists && facts.Version == latest.Version) return $"{have} · up to date{date}";
        return facts.Exists && Catalog.Newer(latest.Version, facts.Version)
            ? $"{have} → {latest.Version} released{date}"
            : $"{have} · {latest.Version} released{date}";
    }

    private static Button NavButton(string glyph, string tip, Action click)
    {
        var b = new Button
        {
            Content = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 14 },
            Width = 40, Height = 38, Padding = new Thickness(0), Margin = new Thickness(8, 0, 0, 0), ToolTip = tip
        };
        System.Windows.Automation.AutomationProperties.SetName(b, tip);
        b.Click += (_, _) => click();
        return b;
    }

    // ---------- screenshots ----------

    private void Shot(int by)
    {
        if (Store.Get(_app.Repo) is not { Shots.Count: > 0 } info) return;
        _shot = ((_shot + by) % info.Shots.Count + info.Shots.Count) % info.Shots.Count;
        ShowShot(info);
    }

    /// <summary>The big picture with ‹ › and its caption, "TITLE · 1/4", and the thumbnails (a click picks one).</summary>
    private void ShowShot(StoreInfo info)
    {
        var shots = info.Shots;
        if (_shot >= shots.Count) _shot = 0;
        var shot = shots[_shot];
        var phone = _app.Kind == Kind.Phone;

        var panel = new StackPanel();
        var stage = new Grid { Height = phone ? 520 : 430, Background = Brushes.Black, ClipToBounds = true };
        var big = new Image { Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(big, BitmapScalingMode.HighQuality);
        Picture(info.Repo, shot.Image, big, 0);
        stage.Children.Add(new Border { BorderBrush = R("Line"), BorderThickness = new Thickness(1), Child = big });

        if (shots.Count > 1)
        {
            stage.Children.Add(Arrow("", "Previous picture", HorizontalAlignment.Left, () => Shot(-1)));
            stage.Children.Add(Arrow("", "Next picture", HorizontalAlignment.Right, () => Shot(+1)));
        }
        var caption = new StackPanel();
        caption.Children.Add(new TextBlock { Text = shot.Title, FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White });
        if (shot.Text.Length > 0)
            caption.Children.Add(new TextBlock { Text = shot.Text, FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(0xD8, 0xD8, 0xE0)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
        stage.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xC8, 0x15, 0x16, 0x1C)), CornerRadius = new CornerRadius(6),
            Padding = new Thickness(14, 8, 14, 10), Margin = new Thickness(28, 0, 28, 22), MaxWidth = 520,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Child = caption
        });
        panel.Children.Add(stage);

        panel.Children.Add(new TextBlock
        {
            Text = $"{shot.Title.ToUpperInvariant()}  ·  {_shot + 1}/{shots.Count}", FontFamily = Mono, FontSize = 12, Foreground = R("Muted"),
            Margin = new Thickness(0, 12, 0, 12)
        });

        if (shots.Count > 1)
        {
            var thumbs = new UniformGrid { Columns = Math.Min(Math.Max(4, shots.Count <= 4 ? 4 : 5), 6), Margin = new Thickness(-5, 0, -5, 0) };
            for (var i = 0; i < shots.Count; i++)
            {
                var index = i;
                var image = new Image { Stretch = Stretch.UniformToFill };
                RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
                Picture(info.Repo, shots[i].Image, image, 320);
                var thumb = new Border
                {
                    Height = phone ? 150 : 96, Margin = new Thickness(5), Background = Brushes.Black, ClipToBounds = true, Cursor = Cursors.Hand,
                    BorderBrush = i == _shot ? R("Accent") : R("Line"), BorderThickness = new Thickness(i == _shot ? 2 : 1),
                    Child = image, ToolTip = shots[i].Title
                };
                thumb.MouseLeftButtonUp += (_, _) => { _shot = index; ShowShot(info); };
                thumbs.Children.Add(thumb);
            }
            panel.Children.Add(thumbs);
        }
        _viewer.Child = panel;
    }

    private static Button Arrow(string glyph, string tip, HorizontalAlignment side, Action click)
    {
        var b = new Button
        {
            Content = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 16 },
            Width = 40, Height = 44, Padding = new Thickness(0), Margin = new Thickness(10, 0, 10, 0), HorizontalAlignment = side,
            VerticalAlignment = VerticalAlignment.Center, Background = new SolidColorBrush(Color.FromArgb(0xD0, 0x15, 0x16, 0x1C)), ToolTip = tip
        };
        System.Windows.Automation.AutomationProperties.SetName(b, tip);
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>Puts a README picture into the image: from AppDeck's copy, downloaded the first time.</summary>
    private async void Picture(string repo, string path, Image into, int width)
    {
        var key = $"{repo}/{path}/{width}";
        if (_pictures.TryGetValue(key, out var known)) { into.Source = known; return; }
        try
        {
            var file = await Store.ImageAsync(repo, path);
            BitmapImage? bitmap = null;
            if (file is not null)
            {
                bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.UriSource = new Uri(file);
                if (width > 0) bitmap.DecodePixelWidth = width;
                bitmap.EndInit();
                bitmap.Freeze();
            }
            _pictures[key] = bitmap;
            into.Source = bitmap;
        }
        catch (Exception e) { Log.Write(e, "Picture " + path); }
    }

    // ---------- features and the release ----------

    private UIElement Heading(string number, string text) => new TextBlock
    {
        Text = $"{number} / {text}", FontFamily = Mono, FontSize = 13, Foreground = R("Muted"), Margin = new Thickness(0, 6, 0, 18)
    };

    private UIElement FeatureBox(int n, Feature f)
    {
        var box = new StackPanel();
        var title = new TextBlock { TextWrapping = TextWrapping.Wrap };
        title.Inlines.Add(new Run(n.ToString("00", CultureInfo.InvariantCulture)) { FontFamily = Mono, FontSize = 13, Foreground = R("Accent") });
        title.Inlines.Add(new Run("      " + (f.Title ?? "")) { FontSize = 16, FontWeight = FontWeights.SemiBold });
        if (f.Title is not null) box.Children.Add(title);
        if (f.Text.Length > 0)
        {
            var text = new TextBlock { Text = f.Text, TextWrapping = TextWrapping.Wrap, FontSize = 14, Foreground = R("Muted"), Margin = new Thickness(0, f.Title is null ? 0 : 10, 0, 0) };
            if (f.Title is null)
            {
                text.Text = "";
                text.Inlines.Add(new Run(n.ToString("00", CultureInfo.InvariantCulture) + "   ") { FontFamily = Mono, Foreground = R("Accent") });
                text.Inlines.Add(new Run(f.Text));
            }
            box.Children.Add(text);
        }
        return new Border
        {
            BorderBrush = R("Line"), BorderThickness = new Thickness(1), Padding = new Thickness(16, 14, 16, 16), Margin = new Thickness(0, 0, 0, 10),
            Background = R("Panel"), Child = box
        };
    }

    private UIElement LatestRelease()
    {
        var panel = new StackPanel { Margin = new Thickness(32, 18, 32, 36) };
        panel.Children.Add(new Border { BorderBrush = R("Line"), BorderThickness = new Thickness(0, 1, 0, 0), Margin = new Thickness(0, 0, 0, 22) });
        panel.Children.Add(Heading("02", "LATEST RELEASE"));
        var latest = MainWindow.Latest(_app);
        if (latest is null)
        {
            panel.Children.Add(new TextBlock { Text = _app.Repo is null ? "Not on GitHub." : "No release on GitHub yet.", Foreground = R("Muted"), FontSize = 14 });
            return panel;
        }
        var asset = latest.Assets.First(x => x.Name.Equals(_app.AssetName, StringComparison.OrdinalIgnoreCase));
        var boxes = new UniformGrid { Columns = 4, Margin = new Thickness(-6, 0, -6, 0) };
        boxes.Children.Add(Fact("VERSION", latest.Version));
        boxes.Children.Add(Fact("RELEASED", latest.Date?.ToLocalTime().ToString("MMM d, yyyy", CultureInfo.CurrentCulture) ?? "—"));
        boxes.Children.Add(Fact("DOWNLOAD", Store.Size(asset.Size)));
        boxes.Children.Add(Fact("PLATFORMS", _app.Kind == Kind.Phone ? "Android 8 and later" : "Windows 10 and 11 (64-bit)"));
        panel.Children.Add(boxes);

        var items = ReleaseNotes.Parse(latest.Notes);
        if (items.Count == 0)
        {
            panel.Children.Add(new TextBlock { Text = "No notes were published with this release.", Foreground = R("Muted"), FontSize = 14, Margin = new Thickness(0, 14, 0, 0) });
            return panel;
        }
        ReleaseNotes.Kind? group = null;
        foreach (var item in items)
        {
            if (item.Kind != group)
            {
                group = item.Kind;
                panel.Children.Add(new TextBlock
                {
                    Text = item.Kind == ReleaseNotes.Kind.BugFix ? "BUG FIXES" : "NEW", FontFamily = Mono, FontSize = 12,
                    Foreground = item.Kind == ReleaseNotes.Kind.BugFix ? R("Good") : R("Accent"), Margin = new Thickness(0, 18, 0, 6)
                });
            }
            var line = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 14, Margin = new Thickness(0, 4, 0, 0), LineHeight = 21 };
            line.Inlines.Add(new Run("•  ") { Foreground = R("Muted") });
            foreach (var (text, bold) in ReleaseNotes.Runs(item.Text))
                line.Inlines.Add(new Run(text) { FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal });
            panel.Children.Add(line);
        }
        var all = new Button { Content = "All release notes on GitHub  ↗", Margin = new Thickness(0, 18, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, FontSize = 12 };
        all.Click += (_, _) => _main.OpenUrl(Store.ReleasesUrl(_app.Repo!));
        panel.Children.Add(all);
        return panel;
    }

    private UIElement Fact(string label, string value)
    {
        var s = new StackPanel();
        s.Children.Add(new TextBlock { Text = label, FontFamily = Mono, FontSize = 11, Foreground = R("Muted") });
        s.Children.Add(new TextBlock { Text = value, FontSize = 15, Margin = new Thickness(0, 6, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
        return new Border { BorderBrush = R("Line"), BorderThickness = new Thickness(1), Padding = new Thickness(14, 12, 14, 14), Margin = new Thickness(6, 0, 6, 0), Child = s };
    }
}
