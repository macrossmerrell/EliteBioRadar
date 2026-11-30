using System;
using System.Threading;
using System.Windows;

namespace EliteBioRadar
{
    public partial class App : Application
    {
        private Mutex? _instanceMutex;

        protected override void OnStartup(StartupEventArgs e)
        {
            // Enforce single instance — prevent cache corruption from concurrent runs
            _instanceMutex = new Mutex(true, "EliteBioRadar_SingleInstance", out bool isNewInstance);
            if (!isNewInstance)
            {
                MessageBox.Show(
                    "Elite Bio Radar is already running.\n\nOnly one instance can run at a time.",
                    "Elite Bio Radar",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                Shutdown();
                return;
            }

            // Crash nets: every unhandled exception lands in Errors.log (kept across restarts) with its stack trace.
            // UI-thread exceptions are marked handled so one bad frame or click does not close the app mid-flight; the error is still logged.
            DispatcherUnhandledException += (_, args) =>
            {
                Log.Error("UNHANDLED on UI thread (kept running)", args.Exception);   // throttled: a failing render repeats every frame
                args.Handled = true;
            };
            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
                Log.Fatal(args.IsTerminating ? "background thread (app closing)" : "background thread", args.ExceptionObject as Exception);
            System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, args) =>
            {
                Log.Fatal("unobserved task", args.Exception);
                args.SetObserved();
            };

            Log.Write("App.OnStartup begin");
            base.OnStartup(e);
            Theme.Apply(AppSettings.Load().Theme);   // before any window: XAML resolves its Tb_/Tc_ colours from here
            Log.Write("App.OnStartup base done");

            try
            {
                Log.Write("Creating MainWindow...");
                var window = new MainWindow();
                Log.Write("Calling window.Show()...");
                window.Show();
                Log.Write("window.Show() returned");
            }
            catch (Exception ex)
            {
                Log.Fatal("startup", ex);
                MessageBox.Show($"Fatal startup error:\n{ex}", "Elite Bio Radar");
                Shutdown();
            }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            _instanceMutex?.ReleaseMutex();
            _instanceMutex?.Dispose();
            base.OnExit(e);
        }
    }
}
