using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using AppDeck.Services;

namespace AppDeck;

/// <summary>
/// Where an app is: the copies Windows knows of (listed at once), "Search all drives" for the rest, or Browse… to its file.
/// </summary>
internal sealed class LocateWindow : Window
{
    private const string Searching = "Copies are listed as they are found. A big hard disk can take a few minutes.\nSearching ";

    private readonly AppInfo _app;
    private readonly StackPanel _list = new();
    private readonly TextBlock _status = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 10, 0, 0) };
    private readonly Button _search = new() { Content = "Search all drives", Padding = new Thickness(14, 7, 14, 7) };
    private readonly Button _use = new() { Content = "Use this one", Padding = new Thickness(18, 8, 18, 8), IsEnabled = false, IsDefault = true };
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly HashSet<string> _shown = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _searching;
    private volatile string _folder = "";
    private string? _picked;
    private bool _ok;

    private LocateWindow(Window owner, AppInfo app, bool there)
    {
        _app = app;
        Owner = owner;
        Title = $"Locate {app.Name}";
        Width = 600;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = R("Panel");
        Foreground = R("Text");
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        App.DarkTitleBar(this);

        var body = new StackPanel { Margin = new Thickness(28, 22, 28, 24) };
        body.Children.Add(new TextBlock { Text = Title, FontSize = 22, FontWeight = FontWeights.SemiBold });
        body.Children.Add(new TextBlock
        {
            Text = $"Pick the {app.Name} on this PC that {Brand.Name} should open and update. Nothing is moved or copied.",
            TextWrapping = TextWrapping.Wrap, FontSize = 13, Foreground = R("Muted"), Margin = new Thickness(0, 4, 0, 14)
        });
        body.Children.Add(new ScrollViewer { Content = _list, MaxHeight = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        _status.Foreground = R("Muted");
        body.Children.Add(_status);

        var tools = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        _search.Click += async (_, _) => await SearchAsync();
        var browse = new Button { Content = "Browse…", Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(8, 0, 0, 0) };
        browse.Click += (_, _) => Browse();
        tools.Children.Add(_search);
        tools.Children.Add(browse);
        body.Children.Add(tools);

        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 24, 0, 0) };
        _use.Style = (Style)Application.Current.Resources["AccentButton"];
        _use.Click += (_, _) => { _ok = true; Close(); };
        row.Children.Add(_use);
        row.Children.Add(new Button { Content = "Cancel", Padding = new Thickness(18, 8, 18, 8), Margin = new Thickness(8, 0, 0, 0), IsCancel = true });
        body.Children.Add(row);
        Content = body;

        _tick.Tick += (_, _) => { if (_folder.Length > 0) _status.Text = Searching + _folder; };
        Closed += (_, _) => { _tick.Stop(); _searching?.Cancel(); };
        if (there) Add(Locator.At(app, app.Path), now: true);
        Loaded += async (_, _) => await LookAsync();
    }

    private static Brush R(string key) => (Brush)Application.Current.Resources[key];

    /// <summary>The copies Windows knows of.</summary>
    private async Task LookAsync()
    {
        _status.Text = "Looking…";
        var found = await Task.Run(() => Locator.Clues([_app]));
        if (found.TryGetValue(_app.Id, out var copies)) foreach (var f in copies) Add(f);
        if (_searching is null) _status.Text = Count("Search all drives looks everywhere on this PC.");
    }

    private async Task SearchAsync()
    {
        if (_searching is { } running) { running.Cancel(); return; }
        using var cancel = new CancellationTokenSource();
        _searching = cancel;
        _search.Content = "Stop searching";
        _status.Text = Searching + "…";
        _folder = "";
        _tick.Start();
        try
        {
            await Task.Run(() => Locator.Search(_app, Locator.Drives(), f => _folder = f, f => Dispatcher.BeginInvoke(() => Add(f)), cancel.Token));
        }
        catch (Exception e) { Log.Write(e, "Locate " + _app.Name); }
        _tick.Stop();
        _searching = null;
        _search.Content = "Search all drives";
        // (behind the finds still on their way to the list)
        _ = Dispatcher.BeginInvoke(() => _status.Text = (cancel.IsCancellationRequested ? "Stopped. " : "Searched every drive. ") + Count("Network drives and backup folders aren't searched: use Browse… for those."));
    }

    private string Count(string none) => _shown.Count switch { 0 => $"No {_app.Name} found. {none}", 1 => "1 copy found.", var n => $"{n} copies found." };

    /// <summary>The exact file: used only when it is this app.</summary>
    private void Browse()
    {
        var pick = new Microsoft.Win32.OpenFileDialog { Title = $"Where is {_app.Name}?", Filter = "Programs (*.exe)|*.exe", CheckFileExists = true };
        if (pick.ShowDialog(this) != true) return;
        if (!Locator.Is(_app, pick.FileName))
        {
            Ask.Show(this, $"That isn't {_app.Name}", $"{pick.FileName} is a different program. Pick {_app.Name}'s own file, usually {_app.Name}.exe or {_app.Name}-win-x64.exe.", ["OK"]);
            return;
        }
        Add(Locator.At(_app, pick.FileName), pick: true);
        _status.Text = Count("");
    }

    /// <summary>One copy in the list; the first one is picked.</summary>
    private void Add(Found f, bool now = false, bool pick = false)
    {
        if (_shown.Add(f.Path))
        {
            var text = new StackPanel { Margin = new Thickness(6, 0, 0, 0) };
            text.Children.Add(new TextBlock { Text = f.Path, FontSize = 13, TextWrapping = TextWrapping.Wrap, Foreground = R("Text") });
            text.Children.Add(new TextBlock
            {
                Text = (f.Version is { } v ? $"Version {v}  ·  " : "") + f.Written.ToLocalTime().ToString("MMM d, yyyy", CultureInfo.CurrentCulture) + (now ? "  ·  used now" : ""),
                FontSize = 12, Foreground = R("Muted"), Margin = new Thickness(0, 2, 0, 0)
            });
            var choice = new RadioButton { Content = text, Tag = f.Path, GroupName = "copy", Margin = new Thickness(0, 0, 0, 10), VerticalContentAlignment = VerticalAlignment.Top };
            AutomationProperties.SetName(choice, f.Path);
            choice.Checked += (_, _) => { _picked = f.Path; _use.IsEnabled = true; };
            _list.Children.Add(choice);
            if (_picked is null) choice.IsChecked = true;
        }
        if (pick) foreach (RadioButton r in _list.Children) if (string.Equals((string)r.Tag, f.Path, StringComparison.OrdinalIgnoreCase)) r.IsChecked = true;
    }

    /// <summary>The place picked, or null when cancelled.</summary>
    public static string? Show(Window owner, AppInfo app, bool there)
    {
        var d = new LocateWindow(owner, app, there);
        d.ShowDialog();
        return d._ok ? d._picked : null;
    }
}
