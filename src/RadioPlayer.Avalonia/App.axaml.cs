using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using RadioPlayer.Core.Audio;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;

namespace RadioPlayer;

public partial class App : Application
{
    private int _errorsLogged;
    private DateTime _errorsSince = DateTime.MinValue;
    private bool _mainClosed;

    public App()
    {
        // The Mac's app menu (About / Hide / Quit …), the Dock and Cmd+Tab show this name. It is set here, before the platform starts.
        Name = AppSettings.AppName;
    }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    /// <summary>The main window (null before it is made and after it closed).</summary>
    public static MainWindow? Main
        => (Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow as MainWindow;

    /// <summary>
    /// The last safety net: an error nobody caught in a button, a menu or a timer no longer ends the program — on air the music,
    /// a recording and the schedules go on. It is written to errors.log in the data folder and shown in the status line.
    /// (An error on a background thread still ends a .NET program: it is written down first.)
    /// </summary>
    private void CatchErrors()
    {
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            LogError("UI", e.Exception);
            e.Handled = true;
            try
            {
                if (Main is { } main)
                    main.ReportError($"Something went wrong ({e.Exception.Message.TrimEnd('.')}). The player keeps running — the details are in errors.log in the data folder.");
            }
            catch { /* (the report itself must never fail) */ }
        };
        TaskScheduler.UnobservedTaskException += (_, e) => { LogError("Task", e.Exception); e.SetObserved(); };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => { if (e.ExceptionObject is Exception ex) LogError("Fatal", ex); };
    }

    /// <summary>errors.log in the data folder (at most 30 a minute; the file is started again past 1 MB).</summary>
    private void LogError(string where, Exception ex)
    {
        try
        {
            var now = DateTime.Now;
            if (now - _errorsSince > TimeSpan.FromMinutes(1)) { _errorsSince = now; _errorsLogged = 0; }
            if (++_errorsLogged > 30) return;
            Directory.CreateDirectory(AppSettings.DataDir);
            string file = Path.Combine(AppSettings.DataDir, "errors.log");
            if (File.Exists(file) && new FileInfo(file).Length > 1_000_000) File.Delete(file);
            File.AppendAllText(file, $"==== {now:yyyy-MM-dd HH:mm:ss} {where}{Environment.NewLine}{ex}{Environment.NewLine}{Environment.NewLine}");
        }
        catch { /* (no disk: nothing more can be done) */ }
    }

    public override void OnFrameworkInitializationCompleted()
    {
        CatchErrors();
        // Core has no sound code of its own: WASAPI / Media Foundation come from the Windows backend, CoreAudio from the Mac backend.
#if WINDOWS_AUDIO
        AudioBackend.Current = new RadioPlayer.WindowsAudio.WindowsAudioBackend();
        RecordingBackend.Current = new RadioPlayer.WindowsAudio.WindowsRecordingBackend();
#else
        AudioBackend.Current = new RadioPlayer.MacAudio.MacAudioBackend();
        RecordingBackend.Current = new RadioPlayer.MacAudio.MacRecordingBackend();
#endif

        // A backup the user chose to restore last time is swapped in now, before anything reads the data files.
        string? restored = null, restoreFailed = null;
        try
        {
            if (BackupService.ApplyPendingRestore(AppSettings.DataDir, AppSettings.AppName))
                restored = "The backup was restored.\n\nWhat it replaced was kept as a before-restore backup in the data folder.";
        }
        catch (Exception ex)
        {
            restoreFailed = "The backup could not be restored: " + ex.Message;
        }

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // The app ends when the main window closes; the main window's Closing handler asks for the exit code first.
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            desktop.ShutdownRequested += OnShutdownRequested;

            var main = new MainWindow();
            desktop.MainWindow = main;
            main.Closed += (_, _) => _mainClosed = true;

            // MAC: the WPF app showed this before its window; a message box needs a running event loop on a Mac, so it is shown
            // over the main window as soon as that is on screen (the restore itself still happens before anything is read).
            if (restored != null || restoreFailed != null)
            {
                void Tell(object? s, EventArgs e)
                {
                    main.Opened -= Tell;
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (restored != null) Ui.Info(main, restored, AppSettings.AppName);
                        else Ui.Warn(main, restoreFailed!, AppSettings.AppName);
                    }, DispatcherPriority.Background);
                }
                main.Opened += Tell;
            }
#if RSC_TESTHOOK
            TestHook.Start();
#endif
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// The Mac's Quit (Cmd+Q, the app menu, the Dock, logging out) asks the app to end. It must go through the main window's
    /// Close, where the exit lock asks for the code and a running broadcast asks "Close and stop the broadcast?": the request
    /// is turned down here and the main window is asked to close instead (closing it ends the app).
    /// </summary>
    private void OnShutdownRequested(object? sender, ShutdownRequestedEventArgs e)
    {
        if (_mainClosed) return;                                   // the main window already agreed to close: let the app end
        if (Main is not { } main) return;
        e.Cancel = true;
        Dispatcher.UIThread.Post(() =>
        {
            if (!_mainClosed)
            {
                if (!main.IsVisible) main.Show();
                main.Activate();
                main.Close();
            }
        });
    }
}
