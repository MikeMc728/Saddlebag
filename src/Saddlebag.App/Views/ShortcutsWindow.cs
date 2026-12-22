using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using Saddlebag.Services;

namespace Saddlebag.Views;

/// <summary>Every keyboard shortcut, in one place (F1, or Menu > Keyboard shortcuts).</summary>
public sealed class ShortcutsWindow : Window
{
    private static readonly (string Group, (string Keys, string What)[] Items)[] All =
    [
        ("Anywhere in the main window",
        [
            ("Ctrl+N", "Write a new message"),
            ("Ctrl+R", "Reply"),
            ("Ctrl+Shift+R", "Reply to everyone"),
            ("Ctrl+L", "Forward"),
            ("F5", "Get mail from all accounts"),
            ("Ctrl+F  or  Ctrl+K", "Search all mail (Esc clears the search)"),
            ("Ctrl+P", "Print the open message"),
            ("Ctrl+,", "Settings"),
            ("F1", "This list"),
        ]),
        ("In the message list",
        [
            ("Del", "Delete"),
            ("A", "Archive"),
            ("M", "Mark read / unread"),
            ("S", "Flag / unflag"),
            ("N", "Next unread message"),
            ("Ctrl+Z", "Undo the last delete, archive or move"),
            ("Enter  or  double-click", "Open the message in its own window (a draft opens to carry on writing it)"),
        ]),
        ("Reading a message",
        [
            ("Esc", "Close a message's own window"),
            ("Ctrl+ +  /  Ctrl+ −", "Bigger / smaller text (or Ctrl and the mouse wheel)"),
            ("Ctrl+0", "Normal size"),
        ]),
        ("Writing a message",
        [
            ("Ctrl+Enter", "Send"),
            ("Ctrl+S", "Save as a draft"),
            ("↓  then  Enter", "In To, Cc or Bcc: pick a suggested address"),
        ]),
    ];

    public static void ShowFor(Window owner)
    {
        var open = Application.Current.Windows.OfType<ShortcutsWindow>().FirstOrDefault();
        if (open is not null) { open.Activate(); return; }
        new ShortcutsWindow { Owner = owner }.Show();
    }

    private ShortcutsWindow()
    {
        Title = "Keyboard shortcuts";
        Width = 560; Height = 640; MinWidth = 420; MinHeight = 300;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var list = new StackPanel { Margin = new Thickness(22, 10, 22, 16) };
        foreach (var (group, items) in All)
        {
            list.Children.Add(new TextBlock { Text = group, Style = (Style)Application.Current.FindResource("SectionHeader"), Margin = new Thickness(0, 14, 0, 6) });
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            foreach (var (keys, what) in items)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var k = new Border
                {
                    CornerRadius = new CornerRadius(4), Padding = new Thickness(7, 1, 7, 2), Margin = new Thickness(0, 3, 12, 3),
                    HorizontalAlignment = HorizontalAlignment.Left, BorderThickness = new Thickness(1),
                    Child = new TextBlock { Text = keys, FontFamily = new System.Windows.Media.FontFamily("Segoe UI Semibold, Segoe UI") },
                };
                k.SetResourceReference(Border.BackgroundProperty, "PaneAltBrush");
                k.SetResourceReference(Border.BorderBrushProperty, "DividerBrush");
                var w = new TextBlock { Text = what, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 3, 0, 3) };
                Grid.SetRow(k, grid.RowDefinitions.Count - 1);
                Grid.SetRow(w, grid.RowDefinitions.Count - 1);
                Grid.SetColumn(w, 1);
                grid.Children.Add(k);
                grid.Children.Add(w);
            }
            list.Children.Add(grid);
        }

        var help = new TextBlock { Margin = new Thickness(0, 18, 0, 0), TextWrapping = TextWrapping.Wrap };
        help.Inlines.Add("More help: ");
        var link = new Hyperlink(new Run("help and common problems")) { NavigateUri = new Uri(AboutWindow.ProjectPage + "/blob/main/SUPPORT.md") };
        link.RequestNavigate += (_, e) =>
        {
            try { Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); }
            catch (Exception ex) { Log.Error("Opening help", ex); }
        };
        help.Inlines.Add(link);
        help.Inlines.Add(" on GitHub.");
        list.Children.Add(help);

        var close = new Button { Content = "Close", Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(0, 10, 18, 14), HorizontalAlignment = HorizontalAlignment.Right, IsCancel = true, IsDefault = true };
        close.Click += (_, _) => Close();
        var root = new DockPanel();
        DockPanel.SetDock(close, Dock.Bottom);
        root.Children.Add(close);
        root.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = root;
    }
}
