using System.Diagnostics;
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
            _tick = new CheckBox { Content = tick, Margin = new Thickness(0, 16, 0, 0) };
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
