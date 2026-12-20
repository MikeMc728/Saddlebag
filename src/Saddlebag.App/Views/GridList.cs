using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;

namespace Saddlebag.Views;

/// <summary>
/// A plain column list for the tool windows (Clean up, Moving address). Cells are small XAML templates;
/// buttons in them carry a Tag naming the action, and one Click handler on the list does the work.
/// </summary>
internal static class GridList
{
    private const string Ns = "xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'";

    // The Fluent row template ignores GridView columns, so rows lay out their own cells.
    private const string RowStyle = $$"""
        <Style {{Ns}} TargetType='ListViewItem'>
          <Setter Property='HorizontalContentAlignment' Value='Stretch' />
          <Setter Property='Focusable' Value='False' />
          <Setter Property='Template'><Setter.Value>
            <ControlTemplate TargetType='ListViewItem'>
              <Border x:Name='Bd' Background='Transparent' Padding='0,5' BorderBrush='{DynamicResource DividerBrush}' BorderThickness='0,0,0,1'>
                <GridViewRowPresenter VerticalAlignment='Center' Content='{TemplateBinding Content}' Columns='{TemplateBinding GridView.ColumnCollection}' />
              </Border>
              <ControlTemplate.Triggers>
                <Trigger Property='IsMouseOver' Value='True'>
                  <Setter TargetName='Bd' Property='Background' Value='{DynamicResource HoverBrush}' />
                </Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate>
          </Setter.Value></Setter>
        </Style>
        """;

    public static ListView Create(Action<string, object> onButton)
    {
        var list = new ListView
        {
            View = new GridView(),
            BorderThickness = new Thickness(0),
            ItemContainerStyle = (Style)XamlReader.Parse(RowStyle),
        };
        VirtualizingPanel.SetIsVirtualizing(list, true);
        VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
        list.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((_, e) =>
        {
            if (e.OriginalSource is FrameworkElement { Tag: string action, DataContext: { } row } and (System.Windows.Controls.Button or CheckBox))
            {
                e.Handled = true;
                onButton(action, row);
            }
        }));
        return list;
    }

    /// <summary>A column whose cells are <paramref name="cellXaml"/> (one element; bindings are to the row).</summary>
    public static void Column(ListView list, string header, double width, string cellXaml)
    {
        var template = (DataTemplate)XamlReader.Parse($"<DataTemplate {Ns}>{cellXaml}</DataTemplate>");
        ((GridView)list.View).Columns.Add(new GridViewColumn { Header = header, Width = width, CellTemplate = template });
    }

    /// <summary>Name over a dim address, both trimmed to the column.</summary>
    public const string NameAndAddress = """
        <StackPanel>
          <TextBlock Text='{Binding Name}' FontWeight='SemiBold' TextTrimming='CharacterEllipsis' ToolTip='{Binding Name}' />
          <TextBlock Text='{Binding Detail}' FontSize='11' Foreground='{DynamicResource DimTextBrush}' TextTrimming='CharacterEllipsis' ToolTip='{Binding Detail}' />
        </StackPanel>
        """;

    public static string Number(string path, bool bold = false) =>
        $"<TextBlock Text='{{Binding {path}, StringFormat=N0}}' HorizontalAlignment='Right' Margin='0,0,12,0'{(bold ? " FontWeight='SemiBold'" : "")} />";

    /// <summary>When over the subject of that mail.</summary>
    public const string LastMail = """
        <StackPanel>
          <TextBlock Text='{Binding LastText}' />
          <TextBlock Text='{Binding LastSubject}' FontSize='11' Foreground='{DynamicResource DimTextBrush}' TextTrimming='CharacterEllipsis' ToolTip='{Binding LastSubject}' />
        </StackPanel>
        """;

    public static string Button(string action, string content, string? enabledPath = null, string? tip = null, string? visibilityPath = null) =>
        $"<Button Tag='{action}' Content={Attr(content)} Padding='10,3' Margin='0,0,6,0' MinWidth='0'" +
        (enabledPath is null ? "" : $" IsEnabled='{{Binding {enabledPath}}}'") +
        (visibilityPath is null ? "" : $" Visibility='{{Binding {visibilityPath}}}'") +
        (tip is null ? "" : $" ToolTip={Attr(tip)}") + " />";

    private static string Attr(string v) => v.StartsWith('{') ? $"'{v}'" : "\"" + System.Security.SecurityElement.Escape(v) + "\"";

    /// <summary>"today 14:02", "yesterday", "Tue 3 Dec", "3 Dec 2025".</summary>
    public static string When(DateTimeOffset d)
    {
        var day = d.LocalDateTime.Date;
        var today = DateTime.Today;
        if (day == today) return "today " + d.LocalDateTime.ToString("HH:mm");
        if (day == today.AddDays(-1)) return "yesterday";
        if (day > today.AddDays(-7)) return d.LocalDateTime.ToString("ddd d MMM");
        return d.LocalDateTime.ToString(day.Year == today.Year ? "d MMM" : "d MMM yyyy");
    }
}

/// <summary>Row base with change notification.</summary>
internal abstract class RowBase : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        Raise(name);
    }

    protected void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
