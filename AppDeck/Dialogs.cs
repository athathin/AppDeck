using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using AppDeck.Services;

namespace AppDeck;

/// <summary>A question in the app's own look: text, an optional tick box, and buttons (the last is the safe one).</summary>
internal sealed class Ask : Window
{
    private string? _answer;
    private readonly CheckBox? _tick;

    private Ask(Window owner, string title, string text, string[] buttons, string? tick, bool danger)
    {
        Owner = owner;
        Title = title;
        Width = 460;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = R("Panel");
        Foreground = R("Text");
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        App.DarkTitleBar(this);

        var body = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
        body.Children.Add(new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 10) });
        body.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 13, Foreground = R("Muted") });
        if (tick is not null)
        {
            // (wrapped: a long line, like a data folder's path, was cut off at the window's edge)
            _tick = new CheckBox { Content = new TextBlock { Text = tick, TextWrapping = TextWrapping.Wrap }, Margin = new Thickness(0, 16, 0, 0) };
            body.Children.Add(_tick);
        }
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0) };
        for (var i = 0; i < buttons.Length; i++)
        {
            var label = buttons[i];
            var b = new Button { Content = label, Padding = new Thickness(16, 8, 16, 8), Margin = new Thickness(8, 0, 0, 0) };
            if (i == 0) b.Style = (Style)Application.Current.Resources[danger ? "DangerButton" : "AccentButton"];
            if (i == buttons.Length - 1) { b.IsCancel = true; b.IsDefault = !danger && buttons.Length == 1; }
            if (i == 0 && !danger) b.IsDefault = true;
            b.Click += (_, _) => { _answer = label; Close(); };
            row.Children.Add(b);
        }
        body.Children.Add(row);
        Content = body;
    }

    private static Brush R(string key) => (Brush)Application.Current.Resources[key];

    /// <summary>Shows the question; returns the button pressed (null if closed) and whether the box was ticked.</summary>
    public static (string? Answer, bool Ticked) Show(Window owner, string title, string text, string[] buttons, string? tick = null, bool danger = false)
    {
        var d = new Ask(owner, title, text, buttons, tick, danger);
        d.ShowDialog();
        return (d._answer, d._tick?.IsChecked == true);
    }

    /// <summary>A line of text to type in; null when cancelled.</summary>
    public static string? Text(Window owner, string title, string text, string value)
    {
        var d = new TextAsk(owner, title, text, value);
        d.ShowDialog();
        return d.Result;
    }
}

/// <summary>What a job printed, live while it runs.</summary>
internal sealed class LogWindow : Window
{
    public LogWindow(Window owner, Job job)
    {
        Owner = owner;
        Title = $"{job.App.Name}: {job.What}";
        Width = 900;
        Height = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = (Brush)Application.Current.Resources["Bg"];
        App.DarkTitleBar(this);

        var text = new TextBox
        {
            IsReadOnly = true, TextWrapping = TextWrapping.NoWrap, AcceptsReturn = true, FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 12, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(12), Padding = new Thickness(8)
        };
        var bar = new DockPanel { Margin = new Thickness(12, 0, 12, 12) };
        var open = new Button { Content = "Open the log file", Padding = new Thickness(14, 7, 14, 7), IsEnabled = job.LogFile is not null };
        open.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(job.LogFile!) { UseShellExecute = true }); } catch { }
        };
        DockPanel.SetDock(open, Dock.Right);
        bar.Children.Add(open);
        var root = new DockPanel();
        DockPanel.SetDock(bar, Dock.Bottom);
        root.Children.Add(bar);
        root.Children.Add(text);
        Content = root;

        var shown = -1;
        void Refresh()
        {
            var t = job.Text;
            if (t.Length == shown) return;
            var atEnd = text.VerticalOffset >= text.ExtentHeight - text.ViewportHeight - 4 || shown < 0;
            shown = t.Length;
            text.Text = t;
            if (atEnd) text.ScrollToEnd();
            open.IsEnabled = job.LogFile is not null;
        }
        Refresh();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        timer.Tick += (_, _) => Refresh();
        timer.Start();
        Closed += (_, _) => timer.Stop();
    }
}

/// <summary>A line of text to type in (Launch options…): returns it, or null when cancelled.</summary>
internal sealed class TextAsk : Window
{
    private bool _ok;
    private readonly TextBox _box;

    public TextAsk(Window owner, string title, string text, string value)
    {
        Owner = owner;
        Title = title;
        Width = 520;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = (Brush)Application.Current.Resources["Panel"];
        Foreground = (Brush)Application.Current.Resources["Text"];
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        App.DarkTitleBar(this);

        var body = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
        body.Children.Add(new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 10) });
        body.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 13, Foreground = (Brush)Application.Current.Resources["Muted"] });
        _box = new TextBox { Text = value, Margin = new Thickness(0, 14, 0, 0), Padding = new Thickness(8, 6, 8, 6), FontFamily = new FontFamily("Cascadia Mono, Consolas") };
        body.Children.Add(_box);
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0) };
        var save = new Button { Content = "Save", Padding = new Thickness(16, 8, 16, 8), IsDefault = true, Style = (Style)Application.Current.Resources["AccentButton"] };
        save.Click += (_, _) => { _ok = true; Close(); };
        var cancel = new Button { Content = "Cancel", Padding = new Thickness(16, 8, 16, 8), Margin = new Thickness(8, 0, 0, 0), IsCancel = true };
        row.Children.Add(save);
        row.Children.Add(cancel);
        body.Children.Add(row);
        Content = body;
        Loaded += (_, _) => { _box.Focus(); _box.SelectAll(); };
    }

    public string? Result => _ok ? _box.Text : null;
}

/// <summary>Where to install an app: a folder the apps are placed inside (each in a folder of its own), Browse… and Use default.</summary>
internal sealed class InstallFolder : Window
{
    private bool _ok;
    private readonly TextBox _box;

    private InstallFolder(Window owner, string app, string folder, string defaultFolder)
    {
        Owner = owner;
        Title = $"Install {app}";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = R("Panel");
        Foreground = R("Text");
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        App.DarkTitleBar(this);

        var body = new StackPanel { Margin = new Thickness(28, 22, 28, 24) };
        body.Children.Add(new TextBlock { Text = app, FontSize = 22, FontWeight = FontWeights.SemiBold });
        body.Children.Add(new TextBlock { Text = "INSTALL FOLDER", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = R("Muted"), Margin = new Thickness(0, 2, 0, 18) });
        body.Children.Add(new TextBlock { Text = "Install folder", FontSize = 13, Margin = new Thickness(0, 0, 0, 6) });
        _box = new TextBox { Text = folder, Padding = new Thickness(8, 6, 8, 6) };
        System.Windows.Automation.AutomationProperties.SetName(_box, "Install folder");
        body.Children.Add(_box);
        body.Children.Add(new TextBlock { Text = $"Apps are placed inside this folder, each in a folder of its own ({app} goes in its own {app} folder).", TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = R("Muted"), Margin = new Thickness(0, 6, 0, 10) });

        var tools = new StackPanel { Orientation = Orientation.Horizontal };
        var browse = new Button { Content = "Browse…", Padding = new Thickness(14, 7, 14, 7) };
        browse.Click += (_, _) =>
        {
            var pick = new Microsoft.Win32.OpenFolderDialog { Title = "The folder to install the apps in", InitialDirectory = Directory.Exists(_box.Text) ? _box.Text : defaultFolder };
            if (pick.ShowDialog(this) == true) _box.Text = pick.FolderName;
        };
        var reset = new Button { Content = "Use default", Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(8, 0, 0, 0), ToolTip = defaultFolder };
        reset.Click += (_, _) => _box.Text = defaultFolder;
        tools.Children.Add(browse);
        tools.Children.Add(reset);
        body.Children.Add(tools);

        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 24, 0, 0) };
        var install = new Button { Content = "Install", Padding = new Thickness(18, 8, 18, 8), IsDefault = true, Style = (Style)Application.Current.Resources["AccentButton"] };
        install.Click += (_, _) =>
        {
            var path = _box.Text.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(path))
            {
                Ask.Show(this, "Not a folder", "Type a full folder path (like C:\\Apps), or pick one with Browse….", ["OK"]);
                return;
            }
            try { Directory.CreateDirectory(path); }
            catch (Exception e)
            {
                Ask.Show(this, "That folder can't be used", e.Message + (e is UnauthorizedAccessException ? " Pick a folder you can write to without admin rights." : ""), ["OK"]);
                return;
            }
            _box.Text = path;
            _ok = true;
            Close();
        };
        var cancel = new Button { Content = "Cancel", Padding = new Thickness(18, 8, 18, 8), Margin = new Thickness(8, 0, 0, 0), IsCancel = true };
        row.Children.Add(install);
        row.Children.Add(cancel);
        body.Children.Add(row);
        Content = body;
    }

    private static Brush R(string key) => (Brush)Application.Current.Resources[key];

    /// <summary>The folder picked (made if it wasn't there), or null when cancelled.</summary>
    public static string? Show(Window owner, string app, string folder, string defaultFolder)
    {
        var d = new InstallFolder(owner, app, folder, defaultFolder);
        d.ShowDialog();
        return d._ok ? d._box.Text : null;
    }
}
