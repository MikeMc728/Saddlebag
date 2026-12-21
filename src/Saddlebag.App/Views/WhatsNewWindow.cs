using System.Windows;
using System.Windows.Controls;
using Saddlebag.Core.Updates;
using Saddlebag.Services;

namespace Saddlebag.Views;

/// <summary>
/// What changed between two versions, from the releases' notes on GitHub: before updating (with an Update button)
/// or after an update.
/// </summary>
public sealed class WhatsNewWindow : Window
{
    /// <summary>True when the window was closed with "Update and restart".</summary>
    public bool UpdateChosen { get; private set; }

    /// <param name="heading">e.g. "Saddlebag 2026.12.22.0900 is out".</param>
    /// <param name="intro">The line under it, e.g. "You have 2026.12.21.2328. What's changed:".</param>
    /// <param name="notes">Newest first; null when GitHub couldn't be reached.</param>
    /// <param name="offerUpdate">Show "Update and restart".</param>
    public WhatsNewWindow(string heading, string intro, IReadOnlyList<ReleaseNote>? notes, bool offerUpdate)
    {
        Title = "What's new in Saddlebag";
        Width = 580; Height = 480; MinWidth = 420; MinHeight = 300;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var head = new TextBlock { Text = heading, FontSize = 19, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        var sub = new TextBlock { Text = intro, Margin = new Thickness(0, 4, 0, 10), TextWrapping = TextWrapping.Wrap };
        sub.SetResourceReference(TextBlock.ForegroundProperty, "DimTextBrush");

        var list = new StackPanel();
        if (notes is null || notes.Count == 0)
            list.Children.Add(new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Text = notes is null ? "The list of changes couldn't be loaded (GitHub didn't answer). They're on the releases page:\n" + Updater.ReleasesPage
                                     : "No notes for this version.",
            });
        else
            foreach (var n in notes)
            {
                var when = n.Published is { } p ? p.ToLocalTime().ToString("ddd d MMM yyyy") + "  ·  " : "";
                var title = new TextBlock { Text = when + n.Version, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 3) };
                var text = new TextBlock { Text = n.Text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14), LineHeight = 20 };
                list.Children.Add(title);
                list.Children.Add(text);
            }
        var scroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 8, 0) };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        if (offerUpdate)
        {
            var update = new Button { Content = "Update and restart", Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
            update.SetResourceReference(StyleProperty, "AccentButtonStyle");
            update.Click += (_, _) => { UpdateChosen = true; Close(); };
            buttons.Children.Add(update);
        }
        var close = new Button { Content = offerUpdate ? "Not now" : "Close", Padding = new Thickness(14, 5, 14, 5), IsCancel = true, IsDefault = !offerUpdate };
        close.Click += (_, _) => Close();
        buttons.Children.Add(close);

        var root = new DockPanel { Margin = new Thickness(20, 16, 20, 16) };
        DockPanel.SetDock(head, Dock.Top);
        DockPanel.SetDock(sub, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(head);
        root.Children.Add(sub);
        root.Children.Add(buttons);
        root.Children.Add(scroll);
        Content = root;
    }
}
