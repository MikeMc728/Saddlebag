using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Shell;

namespace Saddlebag.Services;

/// <summary>
/// Title bars for the retro and Mac-style themes. Windows 11 draws every title bar itself, so these themes
/// replace it: a window template (set by an implicit style before the window shows, so nothing is moved
/// after it's drawn) with the era's caption, buttons and frame.
/// </summary>
public static class ThemedChrome
{
    public static void Register(Application app, ThemeDef theme)
    {
        if (theme.TitleBar == TitleBarStyle.Native) return;
        var (template, captionHeight, resize) = Build(theme);
        var chrome = new WindowChrome
        {
            CaptionHeight = captionHeight, ResizeBorderThickness = new Thickness(resize), GlassFrameThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false,
        };
        // Implicit styles match the exact type, so register one per window class (and plain Window for dialogs).
        var types = typeof(ThemedChrome).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(Window)) && !t.IsAbstract).Append(typeof(Window));
        foreach (var t in types)
        {
            var style = new Style(t);
            style.Setters.Add(new Setter(Control.TemplateProperty, template));
            style.Setters.Add(new Setter(WindowChrome.WindowChromeProperty, chrome));
            // This style stands in for Fluent's own window style, which is where the text colour came from: without it,
            // text with no colour of its own (list and message headings) was black, unreadable in Mac-style dark.
            if (theme.Base == "Fluent")
                style.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("TextFillColorPrimaryBrush")));
            app.Resources[t] = style;
        }
    }

    /// <summary>Lets the caption buttons in the template work, and keeps a maximised window on screen.</summary>
    public static void Attach(Window w)
    {
        if (Themes.Current.TitleBar == TitleBarStyle.Native || w.CommandBindings.OfType<CommandBinding>().Any(b => b.Command == SystemCommands.CloseWindowCommand)) return;
        w.Icon ??= System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/Assets/saddlebag.ico"));
        w.CommandBindings.Add(new CommandBinding(SystemCommands.CloseWindowCommand, (_, _) => SystemCommands.CloseWindow(w)));
        w.CommandBindings.Add(new CommandBinding(SystemCommands.MinimizeWindowCommand, (_, _) => SystemCommands.MinimizeWindow(w),
            (_, e) => e.CanExecute = w.ResizeMode != ResizeMode.NoResize));
        w.CommandBindings.Add(new CommandBinding(SystemCommands.MaximizeWindowCommand,
            (_, _) => { if (w.WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(w); else SystemCommands.MaximizeWindow(w); },
            (_, e) => e.CanExecute = w.ResizeMode is ResizeMode.CanResize or ResizeMode.CanResizeWithGrip));
        w.CommandBindings.Add(new CommandBinding(SystemCommands.ShowSystemMenuCommand,
            (_, _) => SystemCommands.ShowSystemMenu(w, w.PointToScreen(new Point(0, SystemParameters.CaptionHeight)))));
    }

    private static (ControlTemplate, double CaptionHeight, double Resize) Build(ThemeDef t)
    {
        var (from, to, text) = t.TitleColors;
        string xaml = t.TitleBar switch
        {
            TitleBarStyle.Classic => Frame(
                outer: "<Border BorderThickness='1' BorderBrush='#FFFFFF'><Border BorderThickness='1' BorderBrush='#808080'><Border BorderThickness='2' BorderBrush='#D4D0C8'>",
                outerEnd: "</Border></Border></Border>",
                bar: $@"<Grid Height='20' Margin='0,0,0,1'>
                    <Grid.Background><LinearGradientBrush StartPoint='0,0' EndPoint='1,0'><GradientStop Color='{from}' Offset='0'/><GradientStop Color='{to}' Offset='1'/></LinearGradientBrush></Grid.Background>
                    {Icon(16, "2,0,4,0")}
                    <TextBlock Text='{{TemplateBinding Title}}' Foreground='{text}' FontFamily='Tahoma' FontWeight='Bold' FontSize='11' VerticalAlignment='Center' Margin='22,0,70,0' TextTrimming='CharacterEllipsis'/>
                    <StackPanel Orientation='Horizontal' HorizontalAlignment='Right' Margin='0,0,2,0'>
                        {ClassicButton("0", "MinimizeWindowCommand", "0")}{ClassicButton("1", "MaximizeWindowCommand", "0")}{ClassicButton("r", "CloseWindowCommand", "2,0,0,0")}
                    </StackPanel></Grid>"),
            TitleBarStyle.Xp => Frame(
                outer: $"<Border CornerRadius='8,8,0,0' BorderThickness='4,0,4,4' BorderBrush='{from}'>",
                outerEnd: "</Border>",
                bar: $@"<Grid Height='30' Margin='-4,0,-4,0'>
                    <Border CornerRadius='8,8,0,0'><Border.Background><LinearGradientBrush StartPoint='0,0' EndPoint='0,1'>
                        <GradientStop Color='{to}' Offset='0'/><GradientStop Color='{from}' Offset='0.18'/><GradientStop Color='{to}' Offset='0.55'/><GradientStop Color='{from}' Offset='1'/>
                    </LinearGradientBrush></Border.Background></Border>
                    {Icon(16, "8,0,0,0")}
                    <TextBlock Text='{{TemplateBinding Title}}' Foreground='{text}' FontFamily='Trebuchet MS' FontWeight='Bold' FontSize='13' VerticalAlignment='Center' Margin='30,0,80,0' TextTrimming='CharacterEllipsis'>
                        <TextBlock.Effect><DropShadowEffect ShadowDepth='1' BlurRadius='0' Opacity='0.6' Color='#0A1E6E'/></TextBlock.Effect></TextBlock>
                    <StackPanel Orientation='Horizontal' HorizontalAlignment='Right' Margin='0,0,6,0'>
                        {XpButton("0", "MinimizeWindowCommand", from, to)}{XpButton("1", "MaximizeWindowCommand", from, to)}{XpButton("r", "CloseWindowCommand", "#C4421B", "#E8784F")}
                    </StackPanel></Grid>"),
            TitleBarStyle.Seven => Frame(
                outer: $"<Border BorderThickness='7,0,7,7' BorderBrush='{to}' CornerRadius='6,6,0,0'><Border BorderThickness='1' BorderBrush='#7DA2CE'>",
                outerEnd: "</Border></Border>",
                bar: $@"<Grid Height='30' Margin='-8,0,-8,0'>
                    <Border CornerRadius='6,6,0,0'><Border.Background><LinearGradientBrush StartPoint='0,0' EndPoint='0,1'>
                        <GradientStop Color='#CFE0F4' Offset='0'/><GradientStop Color='{from}' Offset='0.45'/><GradientStop Color='{to}' Offset='1'/>
                    </LinearGradientBrush></Border.Background></Border>
                    {Icon(16, "10,0,0,0")}
                    <TextBlock Text='{{TemplateBinding Title}}' Foreground='{text}' FontFamily='Segoe UI' FontSize='12' VerticalAlignment='Center' Margin='32,0,120,0' TextTrimming='CharacterEllipsis'>
                        <TextBlock.Effect><DropShadowEffect ShadowDepth='0' BlurRadius='10' Opacity='0.9' Color='White'/></TextBlock.Effect></TextBlock>
                    <StackPanel Orientation='Horizontal' HorizontalAlignment='Right' VerticalAlignment='Top' Margin='0,0,6,0'>
                        {SevenButton("", "MinimizeWindowCommand", 26, "#E8F1FB", "#BFD3EC")}{SevenButton("", "MaximizeWindowCommand", 26, "#E8F1FB", "#BFD3EC")}{SevenButton("", "CloseWindowCommand", 43, "#E8A093", "#C75050")}
                    </StackPanel></Grid>"),
            _ => Frame( // Mac-style, Big Sur: flat bar in the window's own colour, no line under it, so it runs into the toolbar
                outer: $"<Border BorderThickness='1' BorderBrush='{(t.Dark ? "#0A0A0A" : "#B5B5B5")}' CornerRadius='10,10,0,0'>",
                outerEnd: "</Border>",
                bar: $@"<Grid Height='28'>
                    <Border CornerRadius='10,10,0,0' Background='{{DynamicResource WindowBackgroundBrush}}'/>
                    <StackPanel Orientation='Horizontal' Margin='12,0,0,0' VerticalAlignment='Center'>
                        {MacButton("#FF5F57", "#E0443E", "CloseWindowCommand")}{MacButton("#FEBC2E", "#DEA123", "MinimizeWindowCommand")}{MacButton("#28C840", "#1AAB29", "MaximizeWindowCommand")}
                    </StackPanel>
                    <TextBlock Text='{{TemplateBinding Title}}' Foreground='{text}' FontFamily='{{DynamicResource ThemeFont}}' FontWeight='SemiBold' FontSize='13' VerticalAlignment='Center' HorizontalAlignment='Center' Margin='80,0,80,0' TextTrimming='CharacterEllipsis'/>
                    </Grid>"),
        };
        var template = (ControlTemplate)XamlReader.Parse(xaml);
        var caption = t.TitleBar switch { TitleBarStyle.Classic => 22, TitleBarStyle.Mac => 28, _ => 30 };
        return (template, caption, t.TitleBar == TitleBarStyle.Seven ? 7 : 5);
    }

    private const string Ns = "xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' xmlns:shell='clr-namespace:System.Windows.Shell;assembly=PresentationFramework'";

    /// <summary>Window = frame around (caption bar on top of the content). Maximised windows hang off-screen by the frame, so pad them.</summary>
    private static string Frame(string outer, string outerEnd, string bar) => $@"
        <ControlTemplate TargetType='Window' {Ns}>
          <Grid x:Name='Root' Background='{{TemplateBinding Background}}'>
            {outer}
              <DockPanel>
                <Grid DockPanel.Dock='Top'>{bar}</Grid>
                <AdornerDecorator><ContentPresenter /></AdornerDecorator>
              </DockPanel>
            {outerEnd}
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property='WindowState' Value='Maximized'><Setter TargetName='Root' Property='Margin' Value='7' /></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>";

    private static string Icon(int size, string margin) =>
        $"<Image Source='{{TemplateBinding Icon}}' Width='{size}' Height='{size}' HorizontalAlignment='Left' VerticalAlignment='Center' Margin='{margin}' shell:WindowChrome.IsHitTestVisibleInChrome='True'><Image.InputBindings><MouseBinding MouseAction='LeftClick' Command='{{x:Static SystemCommands.ShowSystemMenuCommand}}'/></Image.InputBindings></Image>";

    private static string ClassicButton(string glyph, string command, string margin) => $@"
        <Button Command='{{x:Static SystemCommands.{command}}}' Width='16' Height='14' Margin='{margin}' Padding='0' Focusable='False' shell:WindowChrome.IsHitTestVisibleInChrome='True'>
          <Button.Template><ControlTemplate TargetType='Button'>
            <Border x:Name='b' Background='#D4D0C8' BorderThickness='0,0,1,1' BorderBrush='#404040'><Border x:Name='i' BorderThickness='1,1,0,0' BorderBrush='#FFFFFF'><Border BorderThickness='0,0,1,1' BorderBrush='#808080'>
              <TextBlock Text='{glyph}' FontFamily='Marlett' FontSize='9' Foreground='Black' HorizontalAlignment='Center' VerticalAlignment='Center'/></Border></Border></Border>
            <ControlTemplate.Triggers><Trigger Property='IsPressed' Value='True'><Setter TargetName='i' Property='BorderBrush' Value='#808080'/></Trigger></ControlTemplate.Triggers>
          </ControlTemplate></Button.Template></Button>";

    private static string XpButton(string glyph, string command, string from, string to) => $@"
        <Button Command='{{x:Static SystemCommands.{command}}}' Width='21' Height='21' Margin='2,0,0,0' Focusable='False' shell:WindowChrome.IsHitTestVisibleInChrome='True'>
          <Button.Template><ControlTemplate TargetType='Button'>
            <Border x:Name='b' CornerRadius='3' BorderThickness='1' BorderBrush='White'>
              <Border.Background><LinearGradientBrush StartPoint='0,0' EndPoint='1,1'><GradientStop Color='{to}' Offset='0'/><GradientStop Color='{from}' Offset='1'/></LinearGradientBrush></Border.Background>
              <TextBlock Text='{glyph}' FontFamily='Marlett' FontSize='13' Foreground='White' HorizontalAlignment='Center' VerticalAlignment='Center'/></Border>
            <ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='Opacity' Value='0.8'/></Trigger></ControlTemplate.Triggers>
          </ControlTemplate></Button.Template></Button>";

    private static string SevenButton(string glyph, string command, int width, string top, string bottom) => $@"
        <Button Command='{{x:Static SystemCommands.{command}}}' Width='{width}' Height='19' Focusable='False' shell:WindowChrome.IsHitTestVisibleInChrome='True'>
          <Button.Template><ControlTemplate TargetType='Button'>
            <Border x:Name='b' CornerRadius='0,0,4,4' BorderThickness='1,0,1,1' BorderBrush='#6D8BB5' Margin='0,0,-1,0'>
              <Border.Background><LinearGradientBrush StartPoint='0,0' EndPoint='0,1'><GradientStop Color='{top}' Offset='0'/><GradientStop Color='{bottom}' Offset='1'/></LinearGradientBrush></Border.Background>
              <TextBlock Text='{glyph}' FontFamily='Segoe Fluent Icons, Segoe MDL2 Assets' FontSize='9' Foreground='#1E2E45' HorizontalAlignment='Center' VerticalAlignment='Center'/></Border>
            <ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='Opacity' Value='0.75'/></Trigger></ControlTemplate.Triggers>
          </ControlTemplate></Button.Template></Button>";

    private static string MacButton(string fill, string ring, string command) => $@"
        <Button Command='{{x:Static SystemCommands.{command}}}' Width='12' Height='12' Margin='0,0,8,0' Focusable='False' shell:WindowChrome.IsHitTestVisibleInChrome='True'>
          <Button.Template><ControlTemplate TargetType='Button'>
            <Ellipse x:Name='e' Fill='{fill}' Stroke='{ring}' StrokeThickness='0.5'/>
            <ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='e' Property='Opacity' Value='0.8'/></Trigger></ControlTemplate.Triggers>
          </ControlTemplate></Button.Template></Button>";
}
