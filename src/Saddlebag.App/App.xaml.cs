using System.Windows;
using System.Windows.Threading;
using Saddlebag.Services;
using Saddlebag.Views;

namespace Saddlebag;

public partial class App : Application
{
    private static Mutex? _singleInstance;
    private static bool _ownsMutex;

    /// <summary>Started by Windows at sign-in (or with --tray): stay in the tray.</summary>
    public static bool StartInTray { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var args = e.Args.Select(a => a.ToLowerInvariant()).ToHashSet();

        StartInTray = args.Contains("--tray");
        // An email link, a saved email or a taskbar task (see AppRequests).
        var request = AppRequests.FromArgs(e.Args);

        // Started by an update: wait for the old copy to finish closing before taking over.
        var wait = Array.FindIndex(e.Args, a => a.Equals("--wait-pid", StringComparison.OrdinalIgnoreCase));
        if (wait >= 0 && wait + 1 < e.Args.Length && int.TryParse(e.Args[wait + 1], out var oldPid))
        {
            try { System.Diagnostics.Process.GetProcessById(oldPid).WaitForExit(30_000); }
            catch (ArgumentException) { /* already gone */ }
        }

        // One instance per data folder (string.GetHashCode is randomised per process, so hash it properly).
        var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(Core.AppPaths.DataRoot.ToLowerInvariant())))[..16];
        _singleInstance = new Mutex(true, @"Local\Saddlebag-" + key, out _ownsMutex);
        var showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Saddlebag-show-" + key);
        var quitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Saddlebag-quit-" + key);

        if (args.Contains("--quit") || args.Contains("--uninstalling"))
        {
            // Used by the installer: ask a running copy to close and wait (up to 20 s) until it has, then exit without starting.
            if (!_ownsMutex)
            {
                quitSignal.Set();
                try { _ownsMutex = _singleInstance.WaitOne(20_000); }
                catch (AbandonedMutexException) { _ownsMutex = true; }
                Thread.Sleep(500); // the old process is past its last line; give Windows a moment to let go of the exe
            }
            // Uninstalling: don't leave a "start with Windows" entry pointing at a removed exe. Mail and settings are kept.
            if (args.Contains("--uninstalling")) StartupRegistration.Set(false);
            Shutdown();
            return;
        }
        if (!_ownsMutex)
        {
            // Already running (maybe hidden in the tray): hand it the request, or ask it to come forward; then exit.
            if (request is null || !AppRequests.Send(key, request)) showSignal.Set();
            Shutdown();
            return;
        }

        // Only a real start tidies up after an update: the installer itself runs "Saddlebag.exe --quit" while the
        // downloaded .msi is still in use.
        Updater.CleanUp();

        var listener = new Thread(() =>
        {
            WaitHandle[] handles = [showSignal, quitSignal];
            while (true)
            {
                var which = WaitHandle.WaitAny(handles);
                if (which == 0) Dispatcher.BeginInvoke(() => (MainWindow as MainWindow)?.BringToFront());
                else { Dispatcher.BeginInvoke(() => (MainWindow as MainWindow)?.ExitApp()); return; }
            }
        }) { IsBackground = true, Name = "Saddlebag signal listener" };
        listener.Start();

        // Signing out / shutting down: really close (the close button only hides to the tray).
        SessionEnding += (_, _) => (MainWindow as MainWindow)?.ExitApp();
        DispatcherUnhandledException += OnUnhandled;
        AppDomain.CurrentDomain.UnhandledException += (_, ev) => Log.Error("Unhandled", ev.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, ev) => { Log.Error("Unobserved task", ev.Exception); ev.SetObserved(); };

        Log.Info($"{AppInfo.Describe()} starting{(StartInTray ? " in the tray" : "")}, data folder {Core.AppPaths.DataRoot}");
        Backup.ApplyPendingRestore(); // a restore waiting for this start
        AppServices.Init();
        if (!string.IsNullOrWhiteSpace(AppServices.Settings.MicrosoftClientId))
            Core.Security.MicrosoftAuth.ClientId = AppServices.Settings.MicrosoftClientId;

        // Drawn without the graphics card unless asked: some drivers leave WPF windows blank after the
        // screens sleep, and a mail window gains nothing from the GPU (the message viewer is separate).
        if (!AppServices.Settings.HardwareRendering || args.Contains("--software-render"))
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;

        Themes.Apply(this, AppServices.Settings.Theme, AppServices.Settings.Accent);
        ThemedChrome.Register(this, Themes.Current);
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((s, _) =>
        {
            if (s is Window w) { Themes.StyleWindow(w); ThemedChrome.Attach(w); }
        }));
        var main = new MainWindow();
        MainWindow = main;
        if (StartInTray && request is null) main.WindowState = WindowState.Minimized;
        main.Show();
        AppRequests.Listen(key, r => Dispatcher.BeginInvoke(() => main.HandleRequest(r)));
        if (request is not null) _ = Dispatcher.InvokeAsync(async () => { await Task.Delay(800); main.HandleRequest(request); });
        SetJumpList();

        // Testing aid: SADDLEBAG_SNAPSHOT=<file.png> saves a picture of the main window a few seconds after start
        // (screen-capture tools can't see windows that draw their own title bar).
        if (Environment.GetEnvironmentVariable("SADDLEBAG_SNAPSHOT") is { Length: > 0 } shot)
            _ = Dispatcher.InvokeAsync(async () => { await Task.Delay(5000); Snapshot(main, shot); });
        if (Environment.GetEnvironmentVariable("SADDLEBAG_SHOWCASE") is { Length: > 0 } showcase)
            _ = Dispatcher.InvokeAsync(async () => { await Task.Delay(2000); await main.RunShowcaseAsync(showcase); });
        if (Environment.GetEnvironmentVariable("SADDLEBAG_SELFTEST") is { Length: > 0 } selfTest)
            _ = Dispatcher.InvokeAsync(async () => { await Task.Delay(3000); await ComposeWindow.RunSelfTestAsync(selfTest); });
        if (Environment.GetEnvironmentVariable("SADDLEBAG_TOOLSTEST") is { Length: > 0 } toolsTest)
            _ = Dispatcher.InvokeAsync(async () => { await Task.Delay(4000); await main.RunToolsTestAsync(toolsTest); });
        if (Environment.GetEnvironmentVariable("SADDLEBAG_CONTACTSTEST") is { Length: > 0 } contactsTest)
            _ = Dispatcher.InvokeAsync(async () => { await Task.Delay(4000); await main.RunContactsTestAsync(contactsTest); });
    }

    /// <summary>Right-clicking Saddlebag on the taskbar: write a message, or get mail.</summary>
    private void SetJumpList()
    {
        try
        {
            var exe = Environment.ProcessPath!;
            var list = new System.Windows.Shell.JumpList { ShowRecentCategory = false, ShowFrequentCategory = false };
            list.JumpItems.Add(new System.Windows.Shell.JumpTask
            {
                Title = "Write a message", Description = "Start a new email", Arguments = AppRequests.Compose,
                ApplicationPath = exe, IconResourcePath = exe,
            });
            list.JumpItems.Add(new System.Windows.Shell.JumpTask
            {
                Title = "Get mail", Description = "Check all accounts now", Arguments = AppRequests.GetMail,
                ApplicationPath = exe, IconResourcePath = exe,
            });
            System.Windows.Shell.JumpList.SetJumpList(this, list);
            list.Apply();
        }
        catch (Exception ex) { Log.Info("Jump list: " + ex.Message); }
    }

    public static void Snapshot(Window w, string path)
    {
        try
        {
            var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(w);
            var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)(w.ActualWidth * dpi.DpiScaleX), (int)(w.ActualHeight * dpi.DpiScaleY),
                dpi.PixelsPerInchX, dpi.PixelsPerInchY, System.Windows.Media.PixelFormats.Pbgra32);
            bmp.Render(w);
            var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
            png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
            using var f = System.IO.File.Create(path);
            png.Save(f);
        }
        catch (Exception ex) { Log.Error("Snapshot", ex); }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        AppServices.Shutdown();
        if (_ownsMutex) _singleInstance?.ReleaseMutex();
        base.OnExit(e);
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("UI exception", e.Exception);
        MessageBox.Show(e.Exception.Message, "Saddlebag - something went wrong", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
