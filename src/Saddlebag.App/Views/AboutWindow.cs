using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Saddlebag.Services;

namespace Saddlebag.Views;

/// <summary>About Saddlebag: version, updates, and where the project, help and licence live.</summary>
public sealed class AboutWindow : Window
{
    public const string ProjectPage = "https://github.com/" + Updater.Repo;

    private readonly MainWindow _main;
    private readonly TextBlock _updateState = new() { Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };

    public static void ShowFor(MainWindow owner)
    {
        var open = Application.Current.Windows.OfType<AboutWindow>().FirstOrDefault();
        if (open is not null) { open.Activate(); return; }
        new AboutWindow(owner) { Owner = owner }.Show();
    }

    private AboutWindow(MainWindow main)
    {
        _main = main;
        Title = "About Saddlebag";
        Width = 520; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var body = new StackPanel { Margin = new Thickness(24, 20, 24, 18) };

        // ---- name and version
        var top = new DockPanel();
        var icon = new Image { Source = LargestIcon(), Width = 64, Height = 64, Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Top };
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
        DockPanel.SetDock(icon, Dock.Left);
        top.Children.Add(icon);
        var name = new StackPanel();
        name.Children.Add(new TextBlock { Text = "Saddlebag", FontSize = 26, FontWeight = FontWeights.SemiBold });
        name.Children.Add(new TextBlock { Text = "A mail client for Windows 10 and 11. Free and open source.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        var version = new TextBlock { Text = "Version " + AppInfo.Version, Margin = new Thickness(0, 10, 0, 0), FontWeight = FontWeights.SemiBold };
        var built = new TextBlock { Text = BuiltLine(), Margin = new Thickness(0, 1, 0, 0) };
        built.SetResourceReference(TextBlock.ForegroundProperty, "DimTextBrush");
        name.Children.Add(version);
        name.Children.Add(built);
        top.Children.Add(name);
        body.Children.Add(top);

        // ---- updates
        var buttons = new WrapPanel { Margin = new Thickness(80, 12, 0, 0) };
        if (Updater.Enabled)
        {
            var check = Button("Check for updates");
            check.Click += async (_, _) =>
            {
                check.IsEnabled = false;
                _updateState.Text = "Checking…";
                var found = await _main.CheckForUpdateAsync();
                _updateState.Text = found is null ? "You have the newest version (or GitHub can't be reached right now)." : $"Version {found.Version} is out.";
                check.IsEnabled = true;
                if (found is not null) await _main.ShowWhatsNewAsync();
            };
            buttons.Children.Add(check);
        }
        var news = Button("What's new");
        news.Click += async (_, _) =>
        {
            news.IsEnabled = false;
            var notes = await Updater.NotesBetweenAsync("2000.01.01.0000", AppInfo.Version);
            news.IsEnabled = true;
            new WhatsNewWindow("What's new in Saddlebag", $"You have {AppInfo.Version}. Recent changes:", notes?.Take(10).ToList(), offerUpdate: false) { Owner = this }.ShowDialog();
        };
        buttons.Children.Add(news);
        var copy = Button("Copy version info");
        copy.ToolTip = "For a bug report: version, build and Windows version";
        copy.Click += (_, _) =>
        {
            Clipboard.SetText($"{AppInfo.Describe()}\n{Environment.OSVersion.VersionString} ({(Environment.Is64BitOperatingSystem ? "64-bit" : "32-bit")})");
            _updateState.Text = "Copied.";
        };
        buttons.Children.Add(copy);
        body.Children.Add(buttons);
        _updateState.Margin = new Thickness(80, 6, 0, 0);
        _updateState.SetResourceReference(TextBlock.ForegroundProperty, "DimTextBrush");
        if (!Updater.Enabled) _updateState.Text = "This copy was built from the source code, so it doesn't update itself.";
        body.Children.Add(_updateState);

        // ---- links
        body.Children.Add(Divider());
        var links = new StackPanel { Margin = new Thickness(80, 0, 0, 0) };
        links.Children.Add(Link("Saddlebag on GitHub", ProjectPage, "The source code, releases and everything else"));
        links.Children.Add(Link("Help and common problems", ProjectPage + "/blob/main/SUPPORT.md", "Gmail sign-in, Outlook.com sending, moving PC and more"));
        links.Children.Add(Link("Report a problem or suggest an idea", ProjectPage + "/issues/new/choose", "Opens a form on GitHub (needs a free GitHub account)"));
        links.Children.Add(Link("All releases", Updater.ReleasesPage, "Every version and what changed in it"));
        links.Children.Add(Link("Your data and privacy", ProjectPage + "#your-data", "What's stored where on your PC, and what's never sent anywhere"));
        links.Children.Add(Link("Report a security problem privately", ProjectPage + "/blob/main/SECURITY.md", "How security problems are handled"));
        links.Children.Add(Link("Licence (MIT)", ProjectPage + "/blob/main/LICENSE", "Free to use, change and share"));
        body.Children.Add(links);

        // ---- credits
        body.Children.Add(Divider());
        var credits = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(80, 0, 0, 0), FontSize = 12 };
        credits.SetResourceReference(TextBlock.ForegroundProperty, "DimTextBrush");
        credits.Inlines.Add("Built with ");
        AddCredit(credits, "MailKit and MimeKit", "https://github.com/jstedfast/MailKit"); credits.Inlines.Add(", ");
        AddCredit(credits, "Microsoft Edge WebView2", "https://developer.microsoft.com/microsoft-edge/webview2/"); credits.Inlines.Add(", ");
        AddCredit(credits, "SQLite", "https://sqlite.org"); credits.Inlines.Add(", ");
        AddCredit(credits, "MSAL", "https://github.com/AzureAD/microsoft-authentication-library-for-dotnet"); credits.Inlines.Add(" and the ");
        AddCredit(credits, "Inter", "https://rsms.me/inter/"); credits.Inlines.Add(" font. Thank you to their authors.");
        body.Children.Add(credits);
        var copyright = new TextBlock { Text = $"© {DateTime.Now.Year} MikeMc728", Margin = new Thickness(80, 8, 0, 0), FontSize = 12 };
        copyright.SetResourceReference(TextBlock.ForegroundProperty, "DimTextBrush");
        body.Children.Add(copyright);

        var close = Button("Close");
        close.IsCancel = true; close.IsDefault = true;
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.Margin = new Thickness(0, 14, 0, 0);
        close.Click += (_, _) => Close();
        body.Children.Add(close);

        Content = body;
    }

    private static string BuiltLine()
    {
        var parts = new List<string>();
        if (AppInfo.BuiltAt is { } t) parts.Add($"Built {t:ddd d MMM yyyy, HH:mm}");
        if (AppInfo.Commit.Length > 0) parts.Add("commit " + AppInfo.Commit);
        return string.Join(" · ", parts);
    }

    private static Button Button(string text) =>
        new() { Content = text, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 8, 4) };

    private static Border Divider()
    {
        var b = new Border { Height = 1, Margin = new Thickness(0, 14, 0, 12) };
        b.SetResourceReference(Border.BackgroundProperty, "DividerBrush");
        return b;
    }

    private static FrameworkElement Link(string text, string url, string tip)
    {
        var tb = new TextBlock { Margin = new Thickness(0, 0, 0, 6), ToolTip = tip + "\n" + url };
        var h = new Hyperlink(new Run(text)) { NavigateUri = new Uri(url) };
        h.RequestNavigate += (_, e) => Open(e.Uri.AbsoluteUri);
        tb.Inlines.Add(h);
        return tb;
    }

    private static void AddCredit(TextBlock tb, string text, string url)
    {
        var h = new Hyperlink(new Run(text)) { NavigateUri = new Uri(url), ToolTip = url };
        h.RequestNavigate += (_, e) => Open(e.Uri.AbsoluteUri);
        tb.Inlines.Add(h);
    }

    private static void Open(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Error("Opening " + url, ex); }
    }

    /// <summary>The icon's biggest picture (an .ico holds several sizes; the default is the first, often 16 px).</summary>
    private static BitmapSource? LargestIcon()
    {
        try
        {
            var stream = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/saddlebag.ico"))?.Stream;
            if (stream is null) return null;
            var decoder = new IconBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            return decoder.Frames.OrderByDescending(f => f.PixelWidth).First();
        }
        catch { return null; }
    }
}
