using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Saddlebag.Core.Storage;
using Saddlebag.Services;

namespace Saddlebag.Controls;

/// <summary>A text box for "To/Cc/Bcc" that suggests contacts and past addresses as you type.</summary>
public sealed class AddressBox : Grid
{
    private readonly TextBox _box = new() { Padding = new Thickness(8, 5, 8, 5) };
    private readonly Popup _popup;
    private readonly ListBox _list = new() { MaxHeight = 260, MinWidth = 360 };
    private bool _accepting;

    public AddressBox()
    {
        Children.Add(_box);
        _popup = new Popup
        {
            PlacementTarget = _box,
            Placement = PlacementMode.Bottom,
            StaysOpen = false,
            AllowsTransparency = true,
            Child = new Border
            {
                Child = _list,
                BorderThickness = new Thickness(1),
                BorderBrush = (System.Windows.Media.Brush)Application.Current.FindResource("DividerBrush"),
                Background = (System.Windows.Media.Brush)Application.Current.FindResource("PaneAltBrush"),
            },
        };
        Children.Add(_popup);

        _list.DisplayMemberPath = nameof(AddressSuggestion.Display);
        _box.TextChanged += (_, _) => { if (!_accepting) Suggest(); TextChanged?.Invoke(this, EventArgs.Empty); };
        _box.PreviewKeyDown += OnKey;
        _box.LostKeyboardFocus += (_, e) => { if (e.NewFocus is not ListBoxItem) _popup.IsOpen = false; };
        _list.PreviewMouseLeftButtonUp += (_, _) => Accept();
        // Clicking into an empty spot (or pressing Down) lists the people you write to most, before typing anything.
        _box.PreviewMouseLeftButtonUp += (_, _) => { if (!_popup.IsOpen && CurrentToken().Token.Length == 0) ShowSuggestions(); };
    }

    /// <summary>Opens the list for what's typed at the cursor; with nothing typed, the people you deal with most.</summary>
    public void ShowSuggestions()
    {
        _box.Focus();
        var (_, token) = CurrentToken();
        Fill(AppServices.Index.SuggestAddresses(token, token.Length == 0 ? 15 : 12));
    }

    private void Fill(List<AddressSuggestion> items)
    {
        _list.ItemsSource = items;
        _popup.IsOpen = items.Count > 0;
        if (items.Count > 0) _list.SelectedIndex = 0;
    }

    public event EventHandler? TextChanged;

    public string Text
    {
        get => _box.Text;
        set => _box.Text = value;
    }

    public new bool Focus() => _box.Focus();

    private (int Start, string Token) CurrentToken()
    {
        var text = _box.Text;
        var caret = Math.Min(_box.CaretIndex, text.Length);
        var start = text.LastIndexOfAny([',', ';'], Math.Max(0, caret - 1)) + 1;
        if (caret == 0) start = 0;
        return (start, text[start..caret].Trim());
    }

    private void Suggest()
    {
        var (_, token) = CurrentToken();
        if (token.Length < 2 || token.Contains('<'))
        {
            _popup.IsOpen = false;
            return;
        }
        Fill(AppServices.Index.SuggestAddresses(token));
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (!_popup.IsOpen)
        {
            if (e.Key == Key.Down) { ShowSuggestions(); e.Handled = _popup.IsOpen; }
            return;
        }
        switch (e.Key)
        {
            case Key.Down:
                _list.SelectedIndex = Math.Min(_list.Items.Count - 1, _list.SelectedIndex + 1);
                _list.ScrollIntoView(_list.SelectedItem);
                e.Handled = true;
                break;
            case Key.Up:
                _list.SelectedIndex = Math.Max(0, _list.SelectedIndex - 1);
                _list.ScrollIntoView(_list.SelectedItem);
                e.Handled = true;
                break;
            case Key.Enter:
            case Key.Tab:
                if (_list.SelectedItem is not null) { Accept(); e.Handled = true; }
                break;
            case Key.Escape:
                _popup.IsOpen = false;
                e.Handled = true;
                break;
        }
    }

    private void Accept()
    {
        if (_list.SelectedItem is not AddressSuggestion s) return;
        var (start, _) = CurrentToken();
        var text = _box.Text;
        var caret = Math.Min(_box.CaretIndex, text.Length);
        var end = text.IndexOfAny([',', ';'], caret);
        var after = end < 0 ? "" : text[(end + 1)..].TrimStart();
        var before = text[..start].TrimEnd();
        if (before.Length > 0 && !before.EndsWith(',') && !before.EndsWith(';')) before += ",";
        var insert = (before.Length > 0 ? before + " " : "") + s.Display + ", ";

        _accepting = true;
        _box.Text = insert + after;
        _box.CaretIndex = insert.Length;
        _accepting = false;
        _popup.IsOpen = false;
        _box.Focus();
    }
}
