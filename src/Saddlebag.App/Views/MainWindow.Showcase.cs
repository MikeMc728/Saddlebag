using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Saddlebag.Services;

namespace Saddlebag.Views;

public partial class MainWindow
{
    /// <summary>
    /// Screenshot aid (SADDLEBAG_SHOWCASE=&lt;file.png&gt;, with SADDLEBAG_SHOWCASE_OPEN=&lt;subject&gt;): opens that message,
    /// saves the whole window with the message in it, then closes the app. The message is drawn by WebView2, which a
    /// window picture can't see, so its own capture is laid over the reading pane. SADDLEBAG_SHOWCASE_QUOTA=&lt;percent&gt;
    /// shows the first account's mailbox that full, and SADDLEBAG_SHOWCASE_RECONNECTING=1 the second one reconnecting.
    /// </summary>
    internal async Task RunShowcaseAsync(string path)
    {
        // SADDLEBAG_SHOWCASE_MENU=menu|view: the toolbar's Menu or View drop-down, open (copied from the screen, as a
        // drop-down is a pop-up of its own that a picture of the window leaves out).
        if (Environment.GetEnvironmentVariable("SADDLEBAG_SHOWCASE_MENU") is { Length: > 0 } which)
        {
            try
            {
                WindowState = WindowState.Normal;
                Topmost = true;
                await Task.Delay(1500);
                if (which == "view") Layout_Click(LayoutButton, new RoutedEventArgs()); else Menu_Click(MenuButton, new RoutedEventArgs());
                await Task.Delay(1200);
                var dpi = VisualTreeHelper.GetDpi(this);
                int x = (int)(Left * dpi.DpiScaleX), y = (int)(Top * dpi.DpiScaleY), w = (int)(ActualWidth * dpi.DpiScaleX), h = (int)(Math.Min(ActualHeight, 560) * dpi.DpiScaleY);
                using var bmp = new System.Drawing.Bitmap(w, h);
                using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(x, y, 0, 0, new System.Drawing.Size(w, h));
                bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            }
            catch (Exception ex) { Log.Error("Showcase", ex); }
            Application.Current.Shutdown();
            return;
        }
        // SADDLEBAG_SHOWCASE_SETTINGS=<section>: a picture of Settings open at that section (templates, backup, contacts).
        if (Environment.GetEnvironmentVariable("SADDLEBAG_SHOWCASE_SETTINGS") is { Length: > 0 } section)
        {
            try
            {
                SettingsWindow.ShowFor(this, section);
                await Task.Delay(2000);
                var w = OwnedWindows.OfType<SettingsWindow>().First();
                SaveWindowPicture(w, path);
                w.Close();
            }
            catch (Exception ex) { Log.Error("Showcase", ex); }
            Application.Current.Shutdown();
            return;
        }
        // SADDLEBAG_SHOWCASE_WINDOW=about|shortcuts (or SADDLEBAG_SHOWCASE_ABOUT=1): a picture of that window instead.
        var only = Environment.GetEnvironmentVariable("SADDLEBAG_SHOWCASE_WINDOW") ?? (Environment.GetEnvironmentVariable("SADDLEBAG_SHOWCASE_ABOUT") == "1" ? "about" : null);
        if (only is "about" or "shortcuts")
        {
            try
            {
                if (only == "about") AboutWindow.ShowFor(this); else ShortcutsWindow.ShowFor(this);
                await Task.Delay(2000);
                Window w = only == "about" ? Application.Current.Windows.OfType<AboutWindow>().First() : Application.Current.Windows.OfType<ShortcutsWindow>().First();
                SaveWindowPicture(w, path);
                w.Close();
            }
            catch (Exception ex) { Log.Error("Showcase", ex); }
            Application.Current.Shutdown();
            return;
        }
        // SADDLEBAG_SHOWCASE_WHATSNEW=<version>: a picture of "what's new" since that version (real notes from GitHub) instead.
        if (Environment.GetEnvironmentVariable("SADDLEBAG_SHOWCASE_WHATSNEW") is { Length: > 0 } since)
        {
            try
            {
                var notes = await Updater.NotesBetweenAsync(since);
                var w = new WhatsNewWindow($"Saddlebag {notes?.FirstOrDefault()?.Version ?? "?"} is out", $"You have {since}. What's changed:", notes, offerUpdate: true) { Owner = this };
                w.Show();
                await Task.Delay(2000);
                SaveWindowPicture(w, path);
                w.Close();
            }
            catch (Exception ex) { Log.Error("Showcase", ex); }
            Application.Current.Shutdown();
            return;
        }
        try
        {
            WindowState = WindowState.Normal;
            var open = Environment.GetEnvironmentVariable("SADDLEBAG_SHOWCASE_OPEN") ?? "";
            for (var i = 0; i < 100 && _messages.Count == 0; i++) await Task.Delay(100);
            var pick = _messages.FirstOrDefault(m => m.Subject.Contains(open, StringComparison.OrdinalIgnoreCase)) ?? _messages.FirstOrDefault();
            if (pick is not null)
            {
                MessageList.SelectedItem = pick;
                for (var i = 0; i < 200 && !(_shown is not null && Reader.CoreWebView2 is not null && Reader.Visibility == Visibility.Visible); i++)
                    await Task.Delay(100);
            }
            var accounts = _roots.Where(r => r.Kind == ViewModels.FolderNodeKind.Account).ToList();
            if (int.TryParse(Environment.GetEnvironmentVariable("SADDLEBAG_SHOWCASE_QUOTA"), out var full) && accounts.Count > 0)
                OnQuota(accounts[0].AccountId!, new Core.Sync.MailboxQuota(full * 150L << 20, 15000L << 20));
            if (Environment.GetEnvironmentVariable("SADDLEBAG_SHOWCASE_RECONNECTING") == "1" && accounts.Count > 1)
                OnStatus(new Core.Sync.AccountStatus(accounts[1].AccountId!, "Reconnecting…", false, false));
            await Task.Delay(2500);

            // SADDLEBAG_SHOWCASE_POPOUT=1: that message in its own window (copied from the screen: the email inside is
            // drawn by WebView2, which a picture of the window leaves out).
            if (Environment.GetEnvironmentVariable("SADDLEBAG_SHOWCASE_POPOUT") == "1")
            {
                OpenSelectedInWindow();
                await Task.Delay(3000);
                var mw = Application.Current.Windows.OfType<MessageWindow>().First();
                mw.Topmost = true;
                await Task.Delay(500);
                var d = VisualTreeHelper.GetDpi(mw);
                int x = (int)(mw.Left * d.DpiScaleX), y = (int)(mw.Top * d.DpiScaleY), cw = (int)(mw.ActualWidth * d.DpiScaleX), ch = (int)(mw.ActualHeight * d.DpiScaleY);
                using var bmp = new System.Drawing.Bitmap(cw, ch);
                using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(x, y, 0, 0, new System.Drawing.Size(cw, ch));
                bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                Application.Current.Shutdown();
                return;
            }

            var dpi = VisualTreeHelper.GetDpi(this);
            // Windows draws its own title bar outside the picture: then only the window's contents are kept.
            var native = Themes.Current.TitleBar == TitleBarStyle.Native && Content is FrameworkElement root;
            var width = native ? ((FrameworkElement)Content).ActualWidth : ActualWidth;
            var height = native ? ((FrameworkElement)Content).ActualHeight : ActualHeight;
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                var window = new RenderTargetBitmap((int)(ActualWidth * dpi.DpiScaleX), (int)(ActualHeight * dpi.DpiScaleY),
                    dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
                window.Render(this);
                // Windows 11 themes leave the window see-through for Mica, which a picture of the window alone shows as
                // white: put the theme's pane colour underneath instead.
                if (TryFindResource("PaneBrush") is Brush under) dc.DrawRectangle(under, null, new Rect(0, 0, width, height));
                dc.DrawImage(window, new Rect(0, 0, ActualWidth, ActualHeight));
                if (Reader.Visibility == Visibility.Visible && Reader.CoreWebView2 is not null)
                {
                    using var ms = new MemoryStream();
                    await Reader.CoreWebView2.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, ms);
                    ms.Position = 0;
                    var page = BitmapFrame.Create(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                    var at = Reader.TransformToAncestor(this).Transform(new Point(0, 0));
                    dc.DrawImage(page, new Rect(at.X, at.Y, Reader.ActualWidth, Reader.ActualHeight));
                }
            }
            var shot = new RenderTargetBitmap((int)(width * dpi.DpiScaleX), (int)(height * dpi.DpiScaleY),
                dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            shot.Render(visual);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(shot));
            using (var f = File.Create(path)) png.Save(f);
        }
        catch (Exception ex) { Log.Error("Showcase", ex); }
        Application.Current.Shutdown();
    }

    /// <summary>A window as it looks on screen (the theme's pane colour under see-through Mica).</summary>
    private static void SaveWindowPicture(Window w, string path)
    {
        var dpi = VisualTreeHelper.GetDpi(w);
        // Windows draws its own title bar outside the picture: keep the contents only (ActualWidth leaves out their margin).
        var native = Themes.Current.TitleBar == TitleBarStyle.Native && w.Content is FrameworkElement;
        var m = native ? ((FrameworkElement)w.Content).Margin : new Thickness();
        var width = native ? ((FrameworkElement)w.Content).ActualWidth + m.Left + m.Right : w.ActualWidth;
        var height = native ? ((FrameworkElement)w.Content).ActualHeight + m.Top + m.Bottom : w.ActualHeight;
        var bmp = new RenderTargetBitmap((int)(w.ActualWidth * dpi.DpiScaleX), (int)(w.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bmp.Render(w);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            if (w.TryFindResource("PaneBrush") is Brush under) dc.DrawRectangle(under, null, new Rect(0, 0, width, height));
            dc.DrawImage(bmp, new Rect(0, 0, w.ActualWidth, w.ActualHeight));
        }
        var shot = new RenderTargetBitmap((int)(width * dpi.DpiScaleX), (int)(height * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        shot.Render(visual);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(shot));
        using var f = File.Create(path);
        png.Save(f);
    }
}
