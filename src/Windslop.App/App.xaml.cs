using System.IO;
using System.Windows;
using Windslop.Core;

namespace Windslop.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        // An unexpected error is written to a file on this PC and shown once. Nothing is sent anywhere.
        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
            Report(args.Exception, tell: true);
            Shutdown(1);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception error) Report(error, tell: false);
        };
        base.OnStartup(e);
    }

    static void Report(Exception error, bool tell)
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Windslop", "logs");
        var file = CrashLog.Write(error, folder, AppVersion.Current, DateTime.Now);
        if (!tell) return;
        var where = file == ""
            ? "The details could not be saved to a file."
            : $"The details were saved on this PC:\n{file}\n\nNothing was sent anywhere. The file can hold folder names from this PC, so read it before you attach it to a bug report.";
        MessageBox.Show($"Windslop ran into a problem and has to close.\n\n{error.Message}\n\n{where}", "Windslop", MessageBoxButton.OK, MessageBoxImage.Error);
    }
}
