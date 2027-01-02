using System;
using System.Windows;
using System.Windows.Controls;
using OmniKey.Windows.Views;
using OmniKey.Windows.Views.Pages;

namespace OmniKey.Windows
{
    /// <summary>
    /// Entry point. Hosts both the WinForms <see cref="HotkeyForm"/> (tray
    /// icon + Win32 global hotkeys) and the WPF <see cref="MainWindow"/>
    /// (the new WPF-UI shell). The WPF dispatcher loop drives the process;
    /// the hidden HotkeyForm's WndProc receives WM_HOTKEY messages through
    /// the same loop.
    /// </summary>
    internal static class Program
    {
        private static App? _wpfApp;
        private static MainWindow? _mainWindow;
        private static TrayNoticeWindow? _trayNotice;
        private static bool _trayAvailable;
        private static bool _exiting;
        private static HotkeyForm? _hotkeyForm;

        internal static void Exit()
        {
            _exiting = true;
            _trayNotice?.Close();
            _wpfApp?.Shutdown();
        }

        internal static System.Threading.Tasks.Task<string?> GetUpdateRestartBlockerAsync()
        {
            string? reason = ChatModel.Shared.UpdateRestartBlocker;
            if (_hotkeyForm?.IsProcessing == true) reason = "A hotkey task is processing. Wait for it to finish.";
            var main = _mainWindow;
            if (main is not null && main.HasUpdateRestartSensitivePage)
                reason = "Finish or cancel open editor work and setup, then leave Settings and open Updates from the main navigation before restarting to update.";
            foreach (Window window in WpfApp.Windows)
                if (window is not MainWindow && window is not TrayNoticeWindow && window.IsVisible)
                    reason = "Close any setup or task dialogs before restarting.";
            return System.Threading.Tasks.Task.FromResult(reason);
        }

        internal static System.Threading.Tasks.Task PrepareForUpdateAsync()
        {
            // Never write sensitive composer text to disk or silently discard it on update.
            if (ChatModel.Shared.UpdateRestartBlocker is not null)
                throw new InvalidOperationException("Unfinished work blocks the restart.");
            return System.Threading.Tasks.Task.CompletedTask;
        }
        private static void ShowTrayNotice()
        {
            if (!_trayAvailable || _exiting || _wpfApp?.Dispatcher.HasShutdownStarted != false) return;
            _trayNotice?.Close();
            var notice = new TrayNoticeWindow();
            _trayNotice = notice;
            notice.Closed += (_, _) => { if (ReferenceEquals(_trayNotice, notice)) _trayNotice = null; };
            notice.Show();
        }


        internal static void RestoreWindow(Window window)
        {
            window.Show();
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            window.Activate();
            var wasTopmost = window.Topmost;
            window.Topmost = true;
            window.Topmost = wasTopmost;
        }

        public static event Action? AuthorizationSucceeded;

        public static App WpfApp =>
            _wpfApp ?? throw new InvalidOperationException("WPF application not initialized.");

        [STAThread]
        private static void Main(string[] args)
        {
            Velopack.VelopackApp.Build().SetAutoApplyOnStartup(false).Run();
            bool previewOnly = Array.IndexOf(args, "--wpfui-preview") >= 0;
            // Run setup/update hooks above even while the prior desktop exits.
            using var instance = previewOnly ? null : new DesktopInstance(@"Local\OmniKeyAI.Desktop");
            if (instance is { IsPrimary: false }) return;

            // WinForms init must happen before any Form is constructed.
            System.Windows.Forms.Application.EnableVisualStyles();
            System.Windows.Forms.Application.SetCompatibleTextRenderingDefault(false);

            _wpfApp = new App();
            _wpfApp.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _wpfApp.SessionEnding += (_, _) => _exiting = true;

            if (previewOnly)
            {
                // Dev preview path: skip the tray + global hotkeys, just open the new shell.
                ShowMainWindow();
                _wpfApp.Run();
                return;
            }

            // Production path: hidden HotkeyForm owns the tray + Ctrl+E/G/T hotkeys.
            // WPF's dispatcher loop drives the process. WM_HOTKEY still reaches the
            // form's WndProc because DispatchMessage routes by HWND, regardless of
            // which framework set up the loop. The tray "Exit" menu item calls
            // Application.Current.Shutdown(), which returns from Run() below.
            var hotkeyForm = new HotkeyForm();
            _hotkeyForm = hotkeyForm;
            hotkeyForm.Show();
            hotkeyForm.WindowState = System.Windows.Forms.FormWindowState.Minimized;
            hotkeyForm.Visible = false;
            _trayAvailable = true;

            // Also open the WPF MainWindow on startup so the user lands in
            // the new shell immediately. The tray icon still owns process
            // lifetime — closing the window doesn't shut down the app.
            ShowMainWindow();

            instance!.Listen(_wpfApp.Dispatcher, () =>
            {
                if (!_exiting) ShowMainWindow();
            });
            ViewModels.UpdatesViewModel.Shared.Start();
            _wpfApp.Run();
            ViewModels.UpdatesViewModel.Shared.Stop();

            hotkeyForm.Close();
            hotkeyForm.Dispose();
        }

        /// <summary>
        /// Lazily create the singleton WPF MainWindow, bring it to the
        /// foreground, and optionally navigate to a specific page type.
        /// Safe to call from any thread; marshals onto the WPF dispatcher.
        /// </summary>
        public static void ShowMainWindow(Type? pageType = null)
        {
            if (_wpfApp == null) return;

            _wpfApp.Dispatcher.Invoke(() =>
            {
                if (_mainWindow == null)
                {
                    _mainWindow = new MainWindow();
                    _mainWindow.Closed += (_, _) => { _mainWindow = null; ShowTrayNotice(); };
                }

                if (pageType != null)
                {
                    // Defer navigation until the window is fully loaded the first
                    // time around — RootNavigation's frame isn't ready before that.
                    if (_mainWindow.IsLoaded)
                        _mainWindow.NavigateTo(pageType);
                    else
                        _mainWindow.Loaded += DeferredNavigate;
                }

                _trayNotice?.Close();
                RestoreWindow(_mainWindow);

                void DeferredNavigate(object? s, RoutedEventArgs e)
                {
                    _mainWindow!.Loaded -= DeferredNavigate;
                    _mainWindow.NavigateTo(pageType!);
                }
            });
        }

        /// <summary>Convenience generic for type-safe page navigation.</summary>
        public static void ShowMainWindow<TPage>() where TPage : Page => ShowMainWindow(typeof(TPage));

        internal static TaskTemplateDto? PromptForDefaultTaskInstructions() => _wpfApp?.Dispatcher.Invoke(() =>
        {
            var page = new TaskInstructionsPage();
            var dialog = new Window
            {
                Title = "Choose default task instructions to continue",
                Owner = _mainWindow?.IsVisible == true ? _mainWindow : null,
                WindowStartupLocation = _mainWindow?.IsVisible == true
                    ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
                Width = 680,
                Height = Math.Min(720, SystemParameters.WorkArea.Height),
            };
            var layout = new DockPanel();
            var cancel = new Button { Content = "Cancel task", IsCancel = true, Margin = new Thickness(12) };
            DockPanel.SetDock(cancel, Dock.Bottom);
            layout.Children.Add(cancel);
            layout.Children.Add(page);
            dialog.Content = layout;
            page.ValidDefaultSaved += Confirm;
            TaskTemplateDto? saved = null;
            try { return dialog.ShowDialog() == true ? saved : null; }
            finally { page.ValidDefaultSaved -= Confirm; }
            void Confirm(TaskTemplateDto template)
            {
                saved = template;
                dialog.DialogResult = true;
            }
        });

        public static void NotifyAuthorizationSucceeded() => AuthorizationSucceeded?.Invoke();
    }
}
