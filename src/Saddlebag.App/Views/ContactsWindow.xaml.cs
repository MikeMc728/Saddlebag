using System.IO;
using System.Windows;
using System.Windows.Controls;
using Saddlebag.Core.Import;
using Saddlebag.Core.Storage;
using Saddlebag.Services;

namespace Saddlebag.Views;

public partial class ContactsWindow : Window
{
    private const string AllBooks = "All contacts";
    private static ContactsWindow? _open;
    private List<Contact> _all = new();
    private Contact? _editing;

    public static void ShowSingle(Window owner)
    {
        if (_open is null)
        {
            _open = new ContactsWindow { Owner = owner };
            _open.Closed += (_, _) => _open = null;
            _open.Show();
        }
        else _open.Activate();
    }

    /// <summary>A contacts sync changed things here: show them, unless something is being edited right now.</summary>
    public static void RefreshIfOpen()
    {
        if (_open is null || _open.Editor.IsKeyboardFocusWithin) return; // mid-typing: the next open shows it
        if (_open._editing is { } e) _open.Reload(e.Id > 0 ? e.Id : null);
        else _open.Reload();
    }

    /// <summary>Tell the main window, so the change goes to the contacts server.</summary>
    private void Edited() => (Owner as MainWindow)?.ContactsEdited();

    private ContactsWindow()
    {
        InitializeComponent();
        Reload();
    }

    private void Reload(long? selectId = null)
    {
        _all = AppServices.Index.ListContacts();
        var books = AppServices.Index.ContactBooks();
        var currentBook = BookList.SelectedItem as string ?? AllBooks;
        BookList.ItemsSource = new[] { AllBooks }.Concat(books).ToList();
        BookList.SelectedItem = currentBook;
        BookBox.ItemsSource = books;
        ApplyFilter(selectId);
    }

    private void ApplyFilter(long? selectId = null)
    {
        var book = BookList.SelectedItem as string ?? AllBooks;
        var f = FilterBox.Text.Trim();
        var list = _all.Where(c => book == AllBooks || c.Book == book)
            .Where(c => f.Length == 0
                        || c.BestName.Contains(f, StringComparison.OrdinalIgnoreCase)
                        || c.Emails.Any(e => e.Contains(f, StringComparison.OrdinalIgnoreCase))
                        || c.Phones.Any(p => p.Replace(" ", "").Contains(f.Replace(" ", ""), StringComparison.OrdinalIgnoreCase))
                        || c.Organization.Contains(f, StringComparison.OrdinalIgnoreCase))
            .OrderBy(c => c.BestName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        ContactList.ItemsSource = list;
        if (selectId is long id) ContactList.SelectedItem = list.FirstOrDefault(c => c.Id == id);
        Title = $"Contacts ({list.Count})";
    }

    private void BookList_SelectionChanged(object sender, SelectionChangedEventArgs e) => ApplyFilter();
    private void FilterBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void ContactList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ContactList.SelectedItem is Contact c) Load(c);
    }

    private void Load(Contact c)
    {
        _editing = c;
        Editor.IsEnabled = true;
        DisplayBox.Text = c.DisplayName;
        FirstBox.Text = c.FirstName;
        LastBox.Text = c.LastName;
        NickBox.Text = c.Nickname;
        EmailsBox.Text = string.Join(Environment.NewLine, c.Emails);
        PhonesBox.Text = string.Join(Environment.NewLine, c.Phones);
        OrgBox.Text = c.Organization;
        BookBox.Text = c.Book;
        NotesBox.Text = c.Notes;
        ResultText.Text = "";
    }

    private void New_Click(object sender, RoutedEventArgs e)
    {
        ContactList.SelectedItem = null;
        var book = BookList.SelectedItem as string;
        Load(new Contact { Book = book is null or AllBooks ? "Personal" : book });
        DisplayBox.Focus();
    }

    private static List<string> Lines(string text) =>
        text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_editing is null) return;
        var c = _editing;
        c.DisplayName = DisplayBox.Text.Trim();
        c.FirstName = FirstBox.Text.Trim();
        c.LastName = LastBox.Text.Trim();
        c.Nickname = NickBox.Text.Trim();
        c.Emails = Lines(EmailsBox.Text);
        c.Phones = Lines(PhonesBox.Text);
        c.Organization = OrgBox.Text.Trim();
        c.Book = BookBox.Text.Trim().Length > 0 ? BookBox.Text.Trim() : "Personal";
        c.Notes = NotesBox.Text.Trim();
        if (c.BestName == "(no name)") { ResultText.Text = "Give the contact a name or an email."; return; }
        var id = AppServices.Index.SaveContact(c);
        Reload(id);
        ResultText.Text = "Saved.";
        Edited();
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_editing is not { Id: > 0 } c) return;
        if (MessageBox.Show(this, $"Delete {c.BestName}?", "Contacts", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        AppServices.Index.DeleteContact(c.Id);
        _editing = null;
        Editor.IsEnabled = false;
        Reload();
        Edited();
    }

    private void WriteTo_Click(object sender, RoutedEventArgs e)
    {
        if (_editing is null || _editing.Emails.Count == 0) return;
        var to = string.IsNullOrWhiteSpace(_editing.BestName) || _editing.BestName == _editing.PrimaryEmail
            ? _editing.PrimaryEmail
            : $"\"{_editing.BestName}\" <{_editing.PrimaryEmail}>";
        ComposeWindow.New(AppServices.Accounts.All.FirstOrDefault(), to + ", ").Show();
    }

    private void ContactList_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e) => WriteTo_Click(sender, e);

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "vCard (*.vcf)|*.vcf|All files|*.*", Multiselect = true };
        if (dlg.ShowDialog(this) != true) return;
        var book = BookList.SelectedItem as string is { } b && b != AllBooks ? b : "Personal";
        int n = 0;
        foreach (var file in dlg.FileNames)
            foreach (var c in VCard.ParseFile(File.ReadAllText(file), book)) { AppServices.Index.SaveContact(c); n++; }
        Reload();
        ResultText.Text = $"Imported {n} contacts into {book}.";
        if (n > 0) Edited();
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        var list = ContactList.ItemsSource as IEnumerable<Contact> ?? _all;
        var dlg = new Microsoft.Win32.SaveFileDialog { Filter = "vCard (*.vcf)|*.vcf", FileName = "contacts.vcf" };
        if (dlg.ShowDialog(this) != true) return;
        File.WriteAllText(dlg.FileName, VCard.Write(list));
        ResultText.Text = $"Exported {list.Count()} contacts.";
    }
}
