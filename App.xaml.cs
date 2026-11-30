using System;
using System.Threading;
using System.Windows;
namespace QuickAI
{
    public partial class App : Application
    {
        private static Mutex? _mutex;
        private const string MutexName = "Global\\QuickAI_SingleInstance_Mutex";
        // Enforce a single running instance before creating the main window.
        protected override void OnStartup(StartupEventArgs e)
        {
            _mutex = new Mutex(true, MutexName, out bool isNewInstance);
            if (!isNewInstance)
            {
                MessageBox.Show(
                    "Quick AI is already running.\n\nPlease check the system tray or close the existing instance first.",
                    "Duplicate Instance Detected",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning
                );
                _mutex = null;
                Shutdown();
                return;
            }
            base.OnStartup(e);
        }
        protected override void OnExit(ExitEventArgs e)
        {
            // Release the named mutex when the application shuts down.
            _mutex?.ReleaseMutex();
            _mutex?.Dispose();
            base.OnExit(e);
        }
    }
}