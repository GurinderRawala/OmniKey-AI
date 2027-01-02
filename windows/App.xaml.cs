using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using System.ComponentModel;


namespace OmniKey.Windows
{
    public partial class App : Application
    {
        internal AppTheme Theme { get; }

        public App() : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".omnikey", "windows-app-theme.txt")) { }

        internal App(string themePath)
        {
            InitializeComponent();
            Theme = new AppTheme(this, themePath);
            Theme.Apply(SystemParameters.HighContrast);
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            SystemParameters.StaticPropertyChanged += OnSystemParametersChanged;

            // Wheel scrolling is broken by default in this app: controls that
            // swallow MouseWheel without scrolling leave pages draggable by
            // scrollbar but dead to the wheel. Installed here, once, so every
            // window and page is covered. See MouseWheelRouter.
            MouseWheelRouter.Install();

            // The app lives in the tray and must survive a recoverable failure
            // (e.g. the self-hosted backend being down while the user edits
            // Settings). Without these handlers any exception that escapes a
            // view-model — including ones raised on the dispatcher during
            // binding/property-change callbacks, outside a try/catch — tears the
            // whole process down, which looked like "the app quits when I change
            // a setting". We log the failure and keep running instead.
            DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += OnAppDomainUnhandledException;
            TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        }

        protected override void OnExit(ExitEventArgs e)
        {
            SystemParameters.StaticPropertyChanged -= OnSystemParametersChanged;
            base.OnExit(e);
        }

        private void OnSystemParametersChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(SystemParameters.HighContrast) or nameof(SystemParameters.IsGlassEnabled) or "WindowGlassBrush")
                Dispatcher.InvokeAsync(() => Theme.Apply(SystemParameters.HighContrast));
        }

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            LogException("Dispatcher", e.Exception);
            // Mark handled so the UI thread keeps pumping messages — the failed
            // action is abandoned but the app stays up in the tray.
            e.Handled = true;
        }

        private void OnAppDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            LogException("AppDomain", e.ExceptionObject as Exception);
        }

        private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
        {
            LogException("Task", e.Exception);
            // Prevent the unobserved-exception policy from escalating to a crash.
            e.SetObserved();
        }

        /// <summary>
        /// Appends an exception to <c>~/.omnikey/windows-app.log</c>. Best-effort:
        /// logging must never itself throw and take the app down.
        /// </summary>
        internal static void LogException(string source, Exception? ex)
        {
            if (ex is null) return;
            try
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    ".omnikey");
                Directory.CreateDirectory(dir);
                string line =
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{source}] {ex}\n\n";
                File.AppendAllText(Path.Combine(dir, "windows-app.log"), line);
            }
            catch
            {
                // Swallow — a logging failure must not crash the app.
            }
        }
    }
}
