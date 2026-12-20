using System.Windows;
using System.Windows.Controls;

namespace Saddlebag.Views;

/// <summary>A small "type something" dialog, built in code.</summary>
public static class InputDialog
{
    public static string? Ask(Window owner, string title, string prompt, string initial = "", bool password = false)
    {
        var w = new Window
        {
            Title = title,
            Owner = owner,
            Width = 460,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
        };
        var text = new TextBox { Text = initial, Margin = new Thickness(0, 10, 0, 14) };
        var pass = new PasswordBox { Margin = new Thickness(0, 10, 0, 14) };
        var ok = new Button { Content = "OK", IsDefault = true, Padding = new Thickness(20, 5, 20, 5), Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Padding = new Thickness(14, 5, 14, 5) };
        ok.Click += (_, _) => w.DialogResult = true;

        w.Content = new StackPanel
        {
            Margin = new Thickness(16),
            Children =
            {
                new TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap },
                password ? pass : text,
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { ok, cancel } },
            },
        };
        w.Loaded += (_, _) => { if (password) pass.Focus(); else { text.Focus(); text.CaretIndex = text.Text.Length; } };
        return w.ShowDialog() == true ? (password ? pass.Password : text.Text) : null;
    }
}
