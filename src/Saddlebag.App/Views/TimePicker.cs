using System.Windows;
using System.Windows.Controls;

namespace Saddlebag.Views;

/// <summary>A small date + time dialog (snooze until, send at). Null if cancelled; never in the past.</summary>
public static class TimePicker
{
    public static DateTime? Pick(Window owner, string title, string okText, DateTime? initial = null)
    {
        var start = initial ?? DateTime.Today.AddDays(1).AddHours(8);
        var w = new Window
        {
            Title = title, Owner = owner, SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
        };
        var date = new DatePicker { SelectedDate = start.Date, DisplayDateStart = DateTime.Today, Width = 180 };
        var time = new ComboBox { Width = 100, Margin = new Thickness(10, 0, 0, 0), IsEditable = true };
        for (var t = TimeSpan.FromHours(6); t < TimeSpan.FromHours(24); t += TimeSpan.FromMinutes(15)) time.Items.Add($"{t:hh\\:mm}");
        time.Text = $"{start:HH:mm}";
        var ok = new Button { Content = okText, IsDefault = true, Padding = new Thickness(16, 4, 16, 4) };
        ok.SetResourceReference(FrameworkElement.StyleProperty, "AccentButtonStyle");
        var cancel = new Button { Content = "Cancel", IsCancel = true, Padding = new Thickness(16, 4, 16, 4), Margin = new Thickness(8, 0, 0, 0) };
        var error = new TextBlock { Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap, MaxWidth = 290 };
        error.SetResourceReference(TextBlock.ForegroundProperty, "ErrorBrush");
        DateTime? result = null;
        ok.Click += (_, _) =>
        {
            if (date.SelectedDate is not { } d || !TimeSpan.TryParse(time.Text.Trim(), out var t) || t < TimeSpan.Zero || t >= TimeSpan.FromDays(1))
            {
                error.Text = "Pick a date, and a time like 08:30.";
                error.Visibility = Visibility.Visible;
                return;
            }
            result = d.Date + t;
            w.DialogResult = true;
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Children = { date, time } };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0), Children = { ok, cancel } };
        w.Content = new StackPanel { Margin = new Thickness(18), Children = { row, error, buttons } };
        if (w.ShowDialog() != true || result is not { } when) return null;
        return when > DateTime.Now ? when : DateTime.Now.AddMinutes(1);
    }

    /// <summary>The usual "send later" times, worked out from now.</summary>
    public static List<(string Label, DateTime When)> SendChoices()
    {
        var now = DateTime.Now;
        var today = now.Date;
        var list = new List<(string, DateTime)>();
        var hour = now.AddHours(1);
        list.Add(($"In an hour ({hour:HH:mm})", new DateTime(hour.Year, hour.Month, hour.Day, hour.Hour, hour.Minute, 0)));
        if (now.Hour < 17) list.Add(("This evening (18:00)", today.AddHours(18)));
        var tomorrow = today.AddDays(1);
        list.Add(($"Tomorrow morning ({tomorrow:ddd} 08:00)", tomorrow.AddHours(8)));
        list.Add(($"Tomorrow afternoon ({tomorrow:ddd} 13:00)", tomorrow.AddHours(13)));
        if (now.DayOfWeek is DayOfWeek.Friday or DayOfWeek.Saturday)
        {
            var mon = today.AddDays(((int)DayOfWeek.Monday - (int)now.DayOfWeek + 7) % 7);
            list.Add(($"Monday morning ({mon:d MMM}, 08:00)", mon.AddHours(8)));
        }
        return list;
    }
}
