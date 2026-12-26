using System;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using TuneForge.Core;

namespace TuneForge.App
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            // Unattended weekly cleanup started by Task Scheduler: no window at all.
            if (Array.IndexOf(e.Args, "--auto-clean") >= 0)
            {
                try { Maintenance.RunAutoClean(); } catch { }
                Shutdown();
                return;
            }

            // Started by TuneForge itself, with administrator rights, to install a downloaded update.
            int apply = Array.IndexOf(e.Args, "--apply-update");
            if (apply >= 0 && apply + 1 < e.Args.Length)
            {
                AppUpdates.ApplyFrom(e.Args[apply + 1]);
                Shutdown();
                return;
            }

            DispatcherUnhandledException += OnUnhandled;

            string page = null, shot = null;
            for (int i = 0; i < e.Args.Length; i++)
            {
                if (e.Args[i] == "--page" && i + 1 < e.Args.Length) page = e.Args[i + 1];
                if (e.Args[i] == "--shot" && i + 1 < e.Args.Length) shot = e.Args[i + 1];
            }
            ShellWindow w = new ShellWindow(e.Args, page, shot);
            MainWindow = w;
            w.Show();
        }

        void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            try { string dir = AppPaths.DataDir; if (dir != null) File.AppendAllText(Path.Combine(dir, "errors.log"), DateTime.Now.ToString("o") + " " + e.Exception + Environment.NewLine); } catch { }
            e.Handled = true;
            ShellWindow mw = MainWindow as ShellWindow;
            if (mw != null) mw.ShowToast("Something went wrong: " + e.Exception.Message);
        }
    }
}
