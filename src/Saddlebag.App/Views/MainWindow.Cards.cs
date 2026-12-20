using System.Windows;
using System.Windows.Controls;
using Saddlebag.Services;

namespace Saddlebag.Views;

/// <summary>The list as columns, or as two-line "cards" (better when the message is on the right and the list is narrow).</summary>
public partial class MainWindow
{
    private Style? _tableItemStyle;

    public static readonly (string Key, string Label)[] ListStyles =
    [
        ("Auto", "Automatic: two lines when the message is on the right"),
        ("Columns", "Columns"),
        ("Cards", "Two lines (sender and date, then subject)"),
    ];

    private static readonly (string Key, string Label)[] SortChoices =
    [
        ("Date", "Date"), ("From", "Sender"), ("Subject", "Subject"), ("Unread", "Unread first"),
        ("Flag", "Flagged first"), ("Attach", "With attachments first"), ("Size", "Size"), ("Account", "Account"),
    ];

    private bool UseCards
    {
        get
        {
            var s = AppServices.Settings;
            return s.ListStyle == "Cards" || (s.ListStyle != "Columns" && !s.ReaderBelow);
        }
    }

    private void ApplyListStyle()
    {
        _tableItemStyle ??= MessageList.ItemContainerStyle;
        var cards = UseCards;
        if (cards == (MessageList.View is null)) return;
        if (cards)
        {
            CaptureColumnOrder();
            MessageList.View = null;
            MessageList.ItemContainerStyle = (Style)FindResource("CardItemStyle");
            MessageList.ItemTemplate = (DataTemplate)FindResource("CardTemplate");
            ScrollViewer.SetHorizontalScrollBarVisibility(MessageList, ScrollBarVisibility.Disabled);
        }
        else
        {
            MessageList.ItemTemplate = null;
            MessageList.ItemContainerStyle = _tableItemStyle;
            MessageList.View = Columns;
            ScrollViewer.SetHorizontalScrollBarVisibility(MessageList, ScrollBarVisibility.Auto);
            FitSubjectColumn();
        }
        UpdateSortButton();
    }

    public void SetListStyle(string key)
    {
        AppServices.Settings.ListStyle = key;
        AppServices.Settings.Save();
        ApplyListStyle();
    }

    /// <summary>With no column headings to click, sorting moves to a button above the list.</summary>
    private void UpdateSortButton()
    {
        var s = AppServices.Settings;
        SortButton.Visibility = MessageList.View is null ? Visibility.Visible : Visibility.Collapsed;
        var label = SortChoices.FirstOrDefault(c => c.Key == s.SortColumn).Label ?? s.SortColumn;
        SortButton.Content = $"Sort: {label} {(s.SortDescending ? "▼" : "▲")}";
    }

    private void SortButton_Click(object sender, RoutedEventArgs e)
    {
        var s = AppServices.Settings;
        var menu = new ContextMenu { PlacementTarget = SortButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var (key, label) in SortChoices)
        {
            var mi = new MenuItem { Header = label, IsChecked = s.SortColumn == key };
            mi.Click += (_, _) =>
            {
                if (s.SortColumn == key) s.SortDescending = !s.SortDescending;
                else { s.SortColumn = key; s.SortDescending = key is "Date" or "Unread" or "Flag" or "Attach" or "Size"; }
                SortChanged();
            };
            menu.Items.Add(mi);
        }
        menu.Items.Add(new Separator());
        var reverse = new MenuItem { Header = s.SortDescending ? "Reverse (oldest / A first)" : "Reverse (newest / Z first)" };
        reverse.Click += (_, _) => { s.SortDescending = !s.SortDescending; SortChanged(); };
        menu.Items.Add(reverse);
        menu.IsOpen = true;

        void SortChanged()
        {
            s.Save();
            UpdateSortIndicators();
            LoadMessages(keepSelection: true);
        }
    }
}
