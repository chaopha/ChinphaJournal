using System;
using System.IO;
using System.Windows;

namespace ChinphaJournal
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            AppDomain.CurrentDomain.UnhandledException += (s, ex) =>
                LogCrash(ex.ExceptionObject as Exception);

            DispatcherUnhandledException += (s, ex) =>
            {
                LogCrash(ex.Exception);
                ex.Handled = true;
                Shutdown();
            };

            base.OnStartup(e);
        }

        private static void LogCrash(Exception? ex)
        {
            if (ex == null) return;
            string path = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
                "ChinphaJournal_crash.txt");
            File.WriteAllText(path, ex.ToString());
            MessageBox.Show(ex.Message, "ChinphaJournal Crash");
        }
    }
}