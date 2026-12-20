using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace Saddlebag.Services;

/// <summary>How a theme draws window title bars: Windows' own, or one of ours.</summary>
public enum TitleBarStyle { Native, Classic, Xp, Seven, Mac }

/// <summary>
/// A look for the whole app: which control styles (WPF still ships the real Windows 2000 / XP / 7 / 8 ones, plus
/// Windows 11's Fluent), the colours of Saddlebag's own parts, the font, and the title bar.
/// </summary>
public sealed class ThemeDef
{
    public required string Key { get; init; }
    public required string Name { get; init; }
    /// <summary>"Fluent" or a WPF theme dictionary, e.g. "Luna.NormalColor" (assembly PresentationFramework.Luna).</summary>
    public required string Base { get; init; }
    public bool Dark { get; init; }
    public string Font { get; init; } = "Segoe UI";
    public double FontSize { get; init; } = 14;
    public TitleBarStyle TitleBar { get; init; } = TitleBarStyle.Native;
    /// <summary>Colour of the title bar for the custom styles (start, end of the gradient).</summary>
    public (string From, string To, string Text) TitleColors { get; init; } = ("#0A246A", "#A6CAF0", "#FFFFFF");
    /// <summary>Saddlebag's own brushes (keys in App.xaml), overriding the defaults.</summary>
    public Dictionary<string, string> Colors { get; init; } = new();
    /// <summary>Windows system colours the old control styles use (SystemColors keys by name, e.g. "Control").</summary>
    public Dictionary<string, string> SystemColors { get; init; } = new();
    /// <summary>Fluent themes only: the accent can be chosen.</summary>
    public bool AccentChoice => Base == "Fluent" && !Colors.ContainsKey("AccentBrush");
}

public static class Themes
{
    public static readonly (string Key, string Name, string? Color)[] Accents =
    [
        ("saddle", "Saddle (orange)", "#D08A4E"), ("windows", "Windows accent colour", null), ("blue", "Blue", "#3B82D6"),
        ("teal", "Teal", "#1FA3A3"), ("green", "Green", "#3F9C4B"), ("purple", "Purple", "#8A63D2"), ("red", "Red", "#D64545"), ("gold", "Gold", "#C9A227"),
    ];

    private static readonly Dictionary<string, string> DarkColors = new()
    {
        ["DimTextBrush"] = "#9A9A9A", ["PaneBrush"] = "#202020", ["PaneAltBrush"] = "#2A2A2A", ["DividerBrush"] = "#3A3A3A",
        ["ErrorBrush"] = "#FF6B6B", ["FlagBrush"] = "#E8574A", ["WarnBarBrush"] = "#3D3322", ["DangerBarBrush"] = "#4A1F22",
        ["CautionBrush"] = "#E8C05A", ["GoodBrush"] = "#7CD992", ["HoverBrush"] = "#16FFFFFF", ["FaintIconBrush"] = "#40FFFFFF",
        ["SelectedTextBrush"] = "#FFFFFF", ["ListBackgroundBrush"] = "#00000000", ["ReaderBackground"] = "#1F1F1F",
    };

    private static readonly Dictionary<string, string> LightColors = new()
    {
        ["DimTextBrush"] = "#5E5E5E", ["PaneBrush"] = "#F3F3F3", ["PaneAltBrush"] = "#F7F7F7", ["DividerBrush"] = "#D8D8D8",
        ["ErrorBrush"] = "#C42B1C", ["FlagBrush"] = "#D13438", ["WarnBarBrush"] = "#FFF4CE", ["DangerBarBrush"] = "#FDE7E9",
        ["CautionBrush"] = "#9D5D00", ["GoodBrush"] = "#0F7B0F", ["HoverBrush"] = "#0C000000", ["FaintIconBrush"] = "#40000000",
        ["SelectedTextBrush"] = "#000000", ["ListBackgroundBrush"] = "#00000000", ["ReaderBackground"] = "#FFFFFF",
    };

    private static Dictionary<string, string> Light(Dictionary<string, string> extra) =>
        LightColors.Concat(extra).GroupBy(p => p.Key).ToDictionary(g => g.Key, g => g.Last().Value);

    private static Dictionary<string, string> Dark(Dictionary<string, string> extra) =>
        DarkColors.Concat(extra).GroupBy(p => p.Key).ToDictionary(g => g.Key, g => g.Last().Value);

    // Windows 2000's grey: the classic system colours, since the Classic style draws everything with them.
    private static readonly Dictionary<string, string> ClassicSystem = new()
    {
        ["Control"] = "#D4D0C8", ["ControlLight"] = "#D4D0C8", ["ControlLightLight"] = "#FFFFFF", ["ControlDark"] = "#808080",
        ["ControlDarkDark"] = "#404040", ["ControlText"] = "#000000", ["Highlight"] = "#0A246A", ["HighlightText"] = "#FFFFFF",
        ["Window"] = "#FFFFFF", ["WindowText"] = "#000000", ["GrayText"] = "#808080", ["Menu"] = "#D4D0C8", ["MenuText"] = "#000000",
        ["MenuBar"] = "#D4D0C8", ["MenuHighlight"] = "#0A246A", ["Info"] = "#FFFFE1", ["InfoText"] = "#000000", ["ScrollBar"] = "#D4D0C8",
        ["ActiveBorder"] = "#D4D0C8", ["InactiveBorder"] = "#D4D0C8", ["ActiveCaption"] = "#0A246A", ["GradientActiveCaption"] = "#A6CAF0",
        ["InactiveCaption"] = "#808080", ["GradientInactiveCaption"] = "#C0C0C0", ["HotTrack"] = "#000080", ["AppWorkspace"] = "#808080",
    };

    public static readonly ThemeDef[] All =
    [
        new() { Key = "dark", Name = "Windows 11 dark", Base = "Fluent", Dark = true, Colors = DarkColors },
        new() { Key = "light", Name = "Windows 11 light", Base = "Fluent", Colors = LightColors },
        new() { Key = "system", Name = "Windows 11, following Windows (dark or light)", Base = "Fluent" },
        new()
        {
            Key = "win10", Name = "Windows 10", Base = "Aero2.NormalColor", Font = "Segoe UI", FontSize = 12,
            Colors = Light(new() { ["AccentBrush"] = "#0078D7", ["SelectedBrush"] = "#CCE8FF", ["HoverBrush"] = "#E5F3FF", ["DividerBrush"] = "#E5E5E5",
                ["WindowBackgroundBrush"] = "#FFFFFF", ["PaneAltBrush"] = "#F2F2F2" }),
        },
        new()
        {
            Key = "win8", Name = "Windows 8", Base = "AeroLite.NormalColor", Font = "Segoe UI", FontSize = 12,
            Colors = Light(new() { ["AccentBrush"] = "#2672EC", ["SelectedBrush"] = "#CDE8FF", ["HoverBrush"] = "#E5F3FF", ["DividerBrush"] = "#DADADA",
                ["WindowBackgroundBrush"] = "#FFFFFF", ["PaneAltBrush"] = "#F0F0F0" }),
        },
        new()
        {
            Key = "win7", Name = "Windows 7", Base = "Aero.NormalColor", Font = "Segoe UI", FontSize = 12, TitleBar = TitleBarStyle.Seven,
            TitleColors = ("#A6C4E8", "#7EA6D8", "#1E395B"),
            Colors = Light(new() { ["AccentBrush"] = "#3399FF", ["SelectedBrush"] = "#CCE8FF", ["HoverBrush"] = "#E5F3FB", ["DividerBrush"] = "#D5DFE5",
                ["WindowBackgroundBrush"] = "#F0F0F0", ["ListBackgroundBrush"] = "#FFFFFF", ["PaneAltBrush"] = "#F5F8FC" }),
        },
        new()
        {
            Key = "xp", Name = "Windows XP (blue)", Base = "Luna.NormalColor", Font = "Tahoma", FontSize = 11.5, TitleBar = TitleBarStyle.Xp,
            TitleColors = ("#0A5BD6", "#2F7FEA", "#FFFFFF"),
            Colors = Light(new() { ["AccentBrush"] = "#316AC5", ["SelectedBrush"] = "#316AC5", ["SelectedTextBrush"] = "#FFFFFF", ["HoverBrush"] = "#14316AC5",
                ["DividerBrush"] = "#ACA899", ["WindowBackgroundBrush"] = "#ECE9D8", ["ListBackgroundBrush"] = "#FFFFFF", ["PaneAltBrush"] = "#F5F4EA" }),
            SystemColors = new() { ["Highlight"] = "#316AC5", ["HighlightText"] = "#FFFFFF", ["Control"] = "#ECE9D8", ["Menu"] = "#FFFFFF", ["MenuHighlight"] = "#316AC5" },
        },
        new()
        {
            Key = "xp-olive", Name = "Windows XP (olive green)", Base = "Luna.Homestead", Font = "Tahoma", FontSize = 11.5, TitleBar = TitleBarStyle.Xp,
            TitleColors = ("#8BA169", "#A8BD82", "#FFFFFF"),
            Colors = Light(new() { ["AccentBrush"] = "#93A070", ["SelectedBrush"] = "#93A070", ["SelectedTextBrush"] = "#FFFFFF", ["HoverBrush"] = "#1493A070",
                ["DividerBrush"] = "#A4A48B", ["WindowBackgroundBrush"] = "#ECE9D8", ["ListBackgroundBrush"] = "#FFFFFF", ["PaneAltBrush"] = "#F5F4EA" }),
            SystemColors = new() { ["Highlight"] = "#93A070", ["HighlightText"] = "#FFFFFF", ["Control"] = "#ECE9D8", ["Menu"] = "#FFFFFF", ["MenuHighlight"] = "#93A070" },
        },
        new()
        {
            Key = "xp-silver", Name = "Windows XP (silver)", Base = "Luna.Metallic", Font = "Tahoma", FontSize = 11.5, TitleBar = TitleBarStyle.Xp,
            TitleColors = ("#A5A4BE", "#D4D4E2", "#0F0F3F"),
            Colors = Light(new() { ["AccentBrush"] = "#B2B4BF", ["SelectedBrush"] = "#B2B4BF", ["SelectedTextBrush"] = "#000000", ["HoverBrush"] = "#20B2B4BF",
                ["DividerBrush"] = "#9D9DA1", ["WindowBackgroundBrush"] = "#E0DFE3", ["ListBackgroundBrush"] = "#FFFFFF", ["PaneAltBrush"] = "#EEEEF2" }),
            SystemColors = new() { ["Highlight"] = "#B2B4BF", ["HighlightText"] = "#000000", ["Control"] = "#E0DFE3", ["Menu"] = "#FFFFFF", ["MenuHighlight"] = "#B2B4BF" },
        },
        new()
        {
            Key = "win2000", Name = "Windows 2000 (classic grey)", Base = "Classic", Font = "Tahoma", FontSize = 11, TitleBar = TitleBarStyle.Classic,
            TitleColors = ("#0A246A", "#A6CAF0", "#FFFFFF"),
            Colors = Light(new() { ["AccentBrush"] = "#0A246A", ["SelectedBrush"] = "#0A246A", ["SelectedTextBrush"] = "#FFFFFF", ["HoverBrush"] = "#00000000",
                ["DividerBrush"] = "#808080", ["WindowBackgroundBrush"] = "#D4D0C8", ["ListBackgroundBrush"] = "#FFFFFF", ["PaneAltBrush"] = "#E4E0D8",
                ["PaneBrush"] = "#D4D0C8", ["DimTextBrush"] = "#4A4A4A" }),
            SystemColors = ClassicSystem,
        },
        new()
        {
            Key = "mac", Name = "Mac-style (light)", Base = "Fluent", Font = "Inter", FontSize = 13, TitleBar = TitleBarStyle.Mac,
            TitleColors = ("#E9E9E9", "#DCDCDC", "#3C3C3C"),
            Colors = Light(new() { ["AccentBrush"] = "#007AFF", ["SelectedBrush"] = "#0063E1", ["SelectedTextBrush"] = "#FFFFFF", ["HoverBrush"] = "#0A000000",
                ["DividerBrush"] = "#D5D5D5", ["WindowBackgroundBrush"] = "#ECECEC", ["ListBackgroundBrush"] = "#FFFFFF", ["PaneAltBrush"] = "#F5F5F5" }),
        },
        new()
        {
            // macOS dark mode: window #323232, lists #1E1E1E, the dark-mode system blue and selection.
            Key = "mac-dark", Name = "Mac-style (dark)", Base = "Fluent", Dark = true, Font = "Inter", FontSize = 13, TitleBar = TitleBarStyle.Mac,
            TitleColors = ("#3D3D3D", "#343434", "#DDDDDD"),
            Colors = Dark(new() { ["AccentBrush"] = "#0A84FF", ["SelectedBrush"] = "#0058D0", ["SelectedTextBrush"] = "#FFFFFF", ["HoverBrush"] = "#12FFFFFF",
                ["DividerBrush"] = "#3D3D3D", ["WindowBackgroundBrush"] = "#323232", ["ListBackgroundBrush"] = "#1E1E1E", ["PaneBrush"] = "#2A2A2A",
                ["PaneAltBrush"] = "#262626", ["DimTextBrush"] = "#9D9D9D", ["ReaderBackground"] = "#1E1E1E" }),
        },
    ];

    public static ThemeDef Current { get; private set; } = All[0];
    /// <summary>The settings this run started with (changes need a restart).</summary>
    public static string StartedTheme { get; private set; } = "dark";
    public static string StartedAccent { get; private set; } = "saddle";

    /// <summary>Whether Windows apps are set to dark mode.</summary>
    public static bool WindowsIsDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch (Exception) { return true; }
    }

    /// <summary>Windows' accent colour (as set in Settings > Personalisation > Colours).</summary>
    private static Color WindowsAccent()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
            if (key?.GetValue("AccentColor") is int abgr)
                return Color.FromRgb((byte)(abgr & 0xFF), (byte)((abgr >> 8) & 0xFF), (byte)((abgr >> 16) & 0xFF));
        }
        catch (Exception) { }
        return Color.FromRgb(0x00, 0x78, 0xD4);
    }

    /// <summary>Applies the chosen theme. Must run before any window is created (styles look brushes up once).</summary>
    public static void Apply(Application app, string key, string accentKey)
    {
        StartedTheme = key; StartedAccent = accentKey;
        var theme = All.FirstOrDefault(t => t.Key == key) ?? All[0];
        if (theme.Key == "system") theme = WindowsIsDark() ? All[0] : All[1];
        Current = theme;
        var res = app.Resources;

        if (theme.Base == "Fluent")
        {
            app.ThemeMode = theme.Dark ? ThemeMode.Dark : ThemeMode.Light;
        }
        else
        {
            app.ThemeMode = ThemeMode.None;
            var assembly = "PresentationFramework." + theme.Base.Split('.')[0];
            res.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"pack://application:,,,/{assembly};component/themes/{theme.Base}.xaml") });
            // The windows build some styles on the theme's own ("BasedOn {x:Type ListViewItem}"); the old theme files
            // don't name all of them that way, so stand in with an empty style (the control's built-in look still applies).
            foreach (var type in new[] { typeof(System.Windows.Controls.ListViewItem), typeof(System.Windows.Controls.ListBoxItem),
                         typeof(System.Windows.Controls.TreeViewItem), typeof(System.Windows.Controls.Button) })
                if (app.TryFindResource(type) is not Style) res[type] = new Style(type);
            // Fluent's accent button doesn't exist in the old styles: a plain button (bold) stands in.
            res["AccentButtonStyle"] = new Style(typeof(System.Windows.Controls.Button), (Style)res[typeof(System.Windows.Controls.Button)])
            {
                Setters = { new Setter(System.Windows.Controls.Control.FontWeightProperty, FontWeights.Bold) },
            };
        }

        foreach (var (name, value) in theme.Colors) Set(name, value);
        // The theme's font, for drawn title bars; Fluent's own font key too, so its controls match the window text.
        res["ThemeFont"] = FontFor(theme.Font);
        if (theme.Font != "Segoe UI") res["ContentControlThemeFontFamily"] = res["ThemeFont"];

        // Toolbar buttons: the theme's own button, a little roomier.
        res["ToolButton"] = new Style(typeof(System.Windows.Controls.Button), res[typeof(System.Windows.Controls.Button)] as Style)
        {
            Setters =
            {
                new Setter(FrameworkElement.MarginProperty, new Thickness(0, 0, 6, 0)),
                new Setter(System.Windows.Controls.Control.PaddingProperty, new Thickness(10, 5, 10, 5)),
                new Setter(FrameworkElement.MinWidthProperty, 0.0),
            },
        };

        // Accent: fixed for the retro themes, chosen for the Fluent ones.
        Color accent;
        if (theme.Base == "Fluent")
        {
            var pick = Accents.FirstOrDefault(a => a.Key == accentKey);
            accent = theme.Colors.TryGetValue("AccentBrush", out var fixedAccent) ? Parse(fixedAccent)
                   : pick.Key is null ? Parse(Accents[0].Color!) : pick.Color is null ? WindowsAccent() : Parse(pick.Color);
            res["AccentBrush"] = Freeze(new SolidColorBrush(accent));
            // Fluent's own accent (toggles, accent buttons, focus) follows, so everything matches.
            res["SystemAccentColor"] = accent;
            foreach (var (k, f) in new[] { ("Light1", 0.15), ("Light2", 0.30), ("Light3", 0.45) }) res["SystemAccentColor" + k] = Mix(accent, Colors.White, f);
            foreach (var (k, f) in new[] { ("Dark1", 0.15), ("Dark2", 0.30), ("Dark3", 0.45) }) res["SystemAccentColor" + k] = Mix(accent, Colors.Black, f);
            var fill = theme.Dark ? Mix(accent, Colors.White, 0.30) : Mix(accent, Colors.Black, 0.15);
            foreach (var k in new[] { "AccentFillColorDefaultBrush", "AccentControlElevationBorderBrush" }) res[k] = Freeze(new SolidColorBrush(fill));
            res["AccentFillColorSecondaryBrush"] = Freeze(new SolidColorBrush(Color.FromArgb(0xE6, fill.R, fill.G, fill.B)));
            res["AccentFillColorTertiaryBrush"] = Freeze(new SolidColorBrush(Color.FromArgb(0xCC, fill.R, fill.G, fill.B)));
            res["AccentTextFillColorPrimaryBrush"] = Freeze(new SolidColorBrush(theme.Dark ? Mix(accent, Colors.White, 0.45) : Mix(accent, Colors.Black, 0.30)));
            // .NET's own copy of Windows' accent (SystemColors.AccentColor*), which some Fluent parts read.
            foreach (var p in typeof(SystemColors).GetProperties().Where(p => p.Name.StartsWith("AccentColor") && p.Name.EndsWith("Key")))
            {
                var variant = p.Name["AccentColor".Length..^(p.Name.EndsWith("BrushKey") ? "BrushKey".Length : "Key".Length)];
                var c = variant switch
                {
                    "" => accent,
                    "Light1" => Mix(accent, Colors.White, 0.15), "Light2" => Mix(accent, Colors.White, 0.30), "Light3" => Mix(accent, Colors.White, 0.45),
                    "Dark1" => Mix(accent, Colors.Black, 0.15), "Dark2" => Mix(accent, Colors.Black, 0.30), "Dark3" => Mix(accent, Colors.Black, 0.45),
                    _ => accent,
                };
                res[p.GetValue(null)!] = p.Name.EndsWith("BrushKey") ? Freeze(new SolidColorBrush(c)) : c;
            }
            if (!theme.Colors.ContainsKey("SelectedBrush"))
                res["SelectedBrush"] = Freeze(new SolidColorBrush(Color.FromArgb(theme.Dark ? (byte)0x55 : (byte)0x33, accent.R, accent.G, accent.B)));
        }
        else accent = ((SolidColorBrush)res["AccentBrush"]).Color;
        res["DropTargetBrush"] = Freeze(new SolidColorBrush(Color.FromArgb(0x33, accent.R, accent.G, accent.B)));
        // Text on an accent-coloured badge: black on light accents, white on dark ones.
        var luma = 0.299 * accent.R + 0.587 * accent.G + 0.114 * accent.B;
        res["OnAccentBrush"] = luma > 140 ? Brushes.Black : Brushes.White;
        if (!res.Contains("SelectedBrush")) res["SelectedBrush"] = Freeze(new SolidColorBrush(Color.FromArgb(0x55, accent.R, accent.G, accent.B)));

        // The old styles draw with Windows' system colours; give them the colours of their era.
        foreach (var (name, value) in theme.SystemColors)
        {
            var brushKey = typeof(SystemColors).GetProperty(name + "BrushKey")?.GetValue(null);
            var colorKey = typeof(SystemColors).GetProperty(name + "ColorKey")?.GetValue(null);
            if (brushKey is not null) res[brushKey] = Freeze(new SolidColorBrush(Parse(value)));
            if (colorKey is not null) res[colorKey] = Parse(value);
        }

        void Set(string name, string value)
        {
            if (name == "ReaderBackground") res[name] = Parse(value);
            else res[name] = Freeze(new SolidColorBrush(Parse(value)));
        }
    }

    /// <summary>Gives every window the theme's background and font as it opens (old styles leave them white/system).</summary>
    public static void StyleWindow(Window w)
    {
        if (Application.Current.Resources["WindowBackgroundBrush"] is Brush bg) w.Background = bg;
        if (Current.Font != "Segoe UI" || Current.FontSize != 14)
        {
            w.FontFamily = FontFor(Current.Font);
            w.FontSize = Current.FontSize;
        }
    }

    /// <summary>Fonts that ship inside the app (Fonts\*.ttf); anything else must be installed in Windows.</summary>
    private static readonly string[] BundledFonts = ["Inter"];

    public static FontFamily FontFor(string name) => BundledFonts.Contains(name)
        ? new FontFamily(new Uri("pack://application:,,,/"), $"./Fonts/#{name}, Segoe UI")
        : new FontFamily(name + ", Segoe UI");

    public static Color Parse(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    private static Color Mix(Color a, Color b, double f) =>
        Color.FromRgb((byte)(a.R + (b.R - a.R) * f), (byte)(a.G + (b.G - a.G) * f), (byte)(a.B + (b.B - a.B) * f));

    private static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }
}
