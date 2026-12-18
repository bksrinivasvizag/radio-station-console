using System.IO;
using System.Windows;
using RadioPlayer.Core.Audio;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;
using RadioPlayer.WindowsAudio;

namespace RadioPlayer;

public partial class App : Application
{
    private int _errorsLogged;
    private DateTime _errorsSince = DateTime.MinValue;

    /// <summary>
    /// The last safety net: an error nobody caught in a button, a menu or a timer no longer ends the program — on air the music,
    /// a recording and the schedules go on. It is written to errors.log in the data folder and shown in the status line.
    /// (An error on a background thread still ends a .NET program: it is written down first.)
    /// </summary>
    private void CatchErrors()
    {
        DispatcherUnhandledException += (_, e) =>
        {
            LogError("UI", e.Exception);
            e.Handled = true;
            if (!RadioPlayer.MainWindow.Made)
            {
                // the main window could not be made: say so and end, rather than run on without a window (opening it again
                // would only add another player without a window)
                var inner = e.Exception;
                while (inner.InnerException != null) inner = inner.InnerException;
                try
                {
                    MessageBox.Show($"{AppSettings.AppName} could not start:\n\n{inner.Message}\n\nThe details are in errors.log in the data folder:\n{AppSettings.DataDir}",
                        AppSettings.AppName, MessageBoxButton.OK, MessageBoxImage.Error);
                }
                catch { /* (no message box: the log has it) */ }
                Shutdown(1);
                return;
            }
            try
            {
                if (Windows.OfType<MainWindow>().FirstOrDefault() is { } main)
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
            string file = Path.Combine(AppSettings.DataDir, "errors.log");
            if (File.Exists(file) && new FileInfo(file).Length > 1_000_000) File.Delete(file);
            File.AppendAllText(file, $"==== {now:yyyy-MM-dd HH:mm:ss} {where}{Environment.NewLine}{ex}{Environment.NewLine}{Environment.NewLine}");
        }
        catch { /* (no disk: nothing more can be done) */ }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        CatchErrors();
        // Core has no sound code of its own: WASAPI / Media Foundation come from the Windows backend.
        AudioBackend.Current = new WindowsAudioBackend();
        RecordingBackend.Current = new WindowsRecordingBackend();

        // A backup the user chose to restore last time is swapped in now, before anything reads the data files.
        try
        {
            if (BackupService.ApplyPendingRestore(AppSettings.DataDir, AppSettings.AppName))
                MessageBox.Show("The backup was restored.\n\nWhat it replaced was kept as a before-restore backup in the data folder.",
                    AppSettings.AppName, MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show("The backup could not be restored: " + ex.Message, AppSettings.AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        base.OnStartup(e);
    }
}
