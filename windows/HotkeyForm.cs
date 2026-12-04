using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using OmniKey.Windows.Views.Pages;

namespace OmniKey.Windows
{
    internal sealed class HotkeyForm : Form
    {
        private const int WM_HOTKEY = 0x0312;
        private const uint MOD_CONTROL = 0x0002;
        private const uint MOD_NOREPEAT = 0x4000;

        private const int HOTKEY_ID_ENHANCE = 1;
        private const int HOTKEY_ID_GRAMMAR = 2;
        private const int HOTKEY_ID_TASK    = 3;

        private readonly NotifyIcon _notifyIcon;
        private readonly ApiClient _apiClient = new();
        private bool _isProcessing;
        private bool _isAuthorized;
        private int _authorizationVersion;
        private ToolStripMenuItem? _statusMenuItem;
        private ToastWindow? _toast;

        public HotkeyForm()
        {
            ShowInTaskbar  = false;
            WindowState    = FormWindowState.Minimized;
            FormBorderStyle = FormBorderStyle.FixedToolWindow;
            Opacity        = 0;

            var assembly = System.Reflection.Assembly.GetExecutingAssembly();
            using var trayIconStream = assembly.GetManifestResourceStream("OmniKey.Windows.tray.ico");
            using var appIconStream = assembly.GetManifestResourceStream("OmniKey.Windows.app.ico");
            var appIcon = trayIconStream != null
                ? new Icon(trayIconStream)
                : (appIconStream != null ? new Icon(appIconStream) : SystemIcons.Information);

            var contextMenu = BuildContextMenu();
            _notifyIcon = new NotifyIcon
            {
                Text             = "OmniKey AI",
                Icon             = appIcon,
                Visible          = true,
                ContextMenuStrip = contextMenu,
            };
            _notifyIcon.MouseClick += (_, e) =>
            {
                if (e.Button == MouseButtons.Left)
                {
                    SetForegroundWindow(Handle);
                    var workArea = Screen.GetWorkingArea(Cursor.Position);
                    contextMenu.Show(Cursor.Position.X, workArea.Bottom);
                }
            };

            Program.AuthorizationSucceeded += OnAuthorizationSucceeded;
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            RegisterHotkeys();
            _ = InitializeAuthAsync();
            _ = CheckForUpdatesBackgroundAsync();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            UnregisterHotkeys();
            Program.AuthorizationSucceeded -= OnAuthorizationSucceeded;
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _toast?.Dispose();
            _toast = null;
            base.OnFormClosing(e);
        }

        // ─── Auth initialisation ──────────────────────────────────────

        private async Task InitializeAuthAsync()
        {
            // First-launch Terms & Conditions gate. Runs synchronously on
            // the UI thread before any subscription / activation work so
            // the user cannot use OmniKey without accepting the current
            // terms. Declining terminates the process.
            if (!TermsAcceptance.HasAcceptedCurrent && !ShowTermsForm())
                return;

            int authorizationVersion = _authorizationVersion;
            bool needsOnboarding = await SelfHostedBootstrap.ShouldShowFirstRunOnboardingAsync();
            if (authorizationVersion != _authorizationVersion) return;
            if (needsOnboarding)
            {
                _isAuthorized = false;
                UpdateStatus("Setup required");
                Program.ShowMainWindow<LicensePage>();
                return;
            }

            if (ApiClient.IsSelfHosted)
            {
                // Self-hosted backend issues a JWT without a subscription key.
                // We still need to call /activate so the agent WebSocket has a
                // valid token; skip this check if it fails (server may not be
                // ready yet — the agent will retry on first use).
                UpdateStatus("Activating\u2026 (self-hosted)");
                bool ok = await SubscriptionManager.Instance.ActivateStoredKeyAsync();
                if (authorizationVersion != _authorizationVersion) return;
                _isAuthorized = ok;
                UpdateStatus(ok ? "Active (self-hosted)" : "Local sign-in required");
                if (!ok) Program.ShowMainWindow<LicensePage>();
                return;
            }

            if (SubscriptionManager.Instance.HasStoredKey)
            {
                UpdateStatus("Activating\u2026");
                bool ok = await SubscriptionManager.Instance.ActivateStoredKeyAsync();
                if (authorizationVersion != _authorizationVersion) return;
                if (ok)
                {
                    _isAuthorized = true;
                    UpdateStatus("Active");
                    return;
                }
            }

            // No key, or activation failed: send the user to the WPF setup page.
            _isAuthorized = false;
            UpdateStatus("Setup required");
            Program.ShowMainWindow<LicensePage>();
        }

        /// <summary>
        /// Presents the modal Terms &amp; Conditions window. Uses the WPF
        /// <see cref="Views.TermsWindow"/> so the packaged TERMS.md is
        /// rendered by the same MdXaml-backed markdown pipeline as
        /// ChatPage (headings, lists, inline formatting, links). Returns
        /// true if the user accepted; false otherwise (in which case the
        /// process exits).
        /// </summary>
        private bool ShowTermsForm()
        {
            // Hop onto the WPF dispatcher so ShowDialog() is invoked on
            // the correct thread — HotkeyForm runs on the same STA thread
            // as the WPF app, but the dispatcher.Invoke roundtrip keeps
            // the modality guarantees consistent with the rest of the
            // WPF-driven UI (see Program.Main / ShowMainWindow).
            bool? accepted = Program.WpfApp.Dispatcher.Invoke(() =>
            {
                var window = new Views.TermsWindow();
                return window.ShowDialog();
            });

            if (accepted == true) return true;

            Application.Exit();
            return false;
        }

        private void ShowLicenseForm()
        {
            using var form = new LicenseForm();
            var result = form.ShowDialog(this);

            if (result == DialogResult.OK)
                UpdateStatus("Active");
            else
                Application.Exit();
        }

        private void OnAuthorizationSucceeded()
        {
            if (IsDisposed) return;

            if (InvokeRequired)
            {
                BeginInvoke(new Action(OnAuthorizationSucceeded));
                return;
            }

            _authorizationVersion++;
            _isAuthorized = true;
            UpdateStatus(ApiClient.IsSelfHosted ? "Active (self-hosted)" : "Active");
        }

        private void UpdateStatus(string status)
        {
            if (_statusMenuItem == null) return;
            _statusMenuItem.Text  = "Status: " + status;
            _statusMenuItem.Image = CreateDotIcon(status.StartsWith("Active"));
        }

        private static Bitmap CreateDotIcon(bool active)
        {
            var bmp = new Bitmap(16, 16);
            using var g = Graphics.FromImage(bmp);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var brush = new SolidBrush(active ? NordColors.AccentGreen : NordColors.ErrorRed);
            g.FillEllipse(brush, 2, 2, 12, 12);
            return bmp;
        }

        // ─── Context menu ─────────────────────────────────────────────

        private ContextMenuStrip BuildContextMenu()
        {
            var menu = new ContextMenuStrip();

            _statusMenuItem = new ToolStripMenuItem("Status: Checking\u2026") { Enabled = false };
            menu.Items.Add(_statusMenuItem);
            menu.Items.Add(new ToolStripSeparator());

            var agentChatItem = new ToolStripMenuItem("Agent Chat");
            agentChatItem.Click += (_, _) => Program.ShowMainWindow<ChatPage>();
            menu.Items.Add(agentChatItem);

            var taskInstructionsItem = new ToolStripMenuItem("Task Instructions");
            taskInstructionsItem.Click += (_, _) => Program.ShowMainWindow<TaskInstructionsPage>();
            menu.Items.Add(taskInstructionsItem);

            var mcpServersItem = new ToolStripMenuItem("MCP Servers");
            mcpServersItem.Click += (_, _) => Program.ShowMainWindow<MCPServersPage>();
            menu.Items.Add(mcpServersItem);

            var scheduledJobsItem = new ToolStripMenuItem("Scheduled Jobs");
            scheduledJobsItem.Click += (_, _) => Program.ShowMainWindow<ScheduledJobsPage>();
            menu.Items.Add(scheduledJobsItem);

            menu.Items.Add(new ToolStripSeparator());

            var starItem = new ToolStripMenuItem("Star on GitHub");
            starItem.Click += (_, _) => OpenExternalUrl("https://github.com/GurinderRawala/OmniKey-AI");
            menu.Items.Add(starItem);

            var feedbackItem = new ToolStripMenuItem("Share Feedback");
            feedbackItem.Click += (_, _) =>
                OpenExternalUrl("https://github.com/GurinderRawala/OmniKey-AI/discussions");
            menu.Items.Add(feedbackItem);

            menu.Items.Add(new ToolStripSeparator());

            var exitItem = new ToolStripMenuItem("Exit");
            exitItem.Click += (_, _) =>
            {
                // Shut down the WPF dispatcher loop; Program.Main's app.Run()
                // returns, then the tray icon + hotkeys are torn down.
                System.Windows.Application.Current?.Shutdown();
            };
            menu.Items.Add(exitItem);

            return menu;
        }

        /// <summary>
        /// Opens a URL in the user's default browser. Failures are swallowed:
        /// a missing browser handler must never take down the tray app.
        /// </summary>
        private static void OpenExternalUrl(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName        = url,
                    UseShellExecute = true,
                });
            }
            catch
            {
                // Nothing actionable: the menu item is purely informational.
            }
        }

        // ─── Update checking ──────────────────────────────────────────

        /// <summary>
        /// Runs silently at startup. Shows a balloon tip when an update is found.
        /// </summary>
        private async Task CheckForUpdatesBackgroundAsync()
        {
            var info = await UpdateChecker.CheckAsync();
            if (info == null) return;

            ShowBalloon("OmniKey AI", $"Update {info.Version} is available! Open Settings \u2192 Updates to install.");
        }


        // ─── Hotkey handling ──────────────────────────────────────────

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY)
            {
                int id = m.WParam.ToInt32();
                _ = HandleHotkeyAsync(id);
            }

            base.WndProc(ref m);
        }

        private async Task HandleHotkeyAsync(int id)
        {
            if (!_isAuthorized)
            {
                ShowBalloon("OmniKey AI", "Finish OmniKey setup before using shortcuts.");
                Program.ShowMainWindow<LicensePage>();
                return;
            }

            if (_isProcessing)
            {
                ShowBalloon("OmniKey AI", "Already processing a selection. Please wait\u2026");
                return;
            }

            _isProcessing = true;

            // Capture the focused window before any UI changes (balloons, forms) can shift focus.
            IntPtr originalWindow = GetForegroundWindow();

            try
            {
                var command = id switch
                {
                    HOTKEY_ID_ENHANCE => EnhanceCommand.Enhance,
                    HOTKEY_ID_GRAMMAR => EnhanceCommand.Grammar,
                    HOTKEY_ID_TASK    => EnhanceCommand.Task,
                    _                 => EnhanceCommand.Enhance,
                };

                string actionName = command switch
                {
                    EnhanceCommand.Enhance => "Enhancing Prompt",
                    EnhanceCommand.Grammar => "Fixing Grammar",
                    EnhanceCommand.Task    => "Performing Custom Task",
                    _                      => "Processing",
                };

                // Capture the selection BEFORE showing any balloon so that the
                // balloon tip (which on Windows 10/11 becomes a toast notification)
                // cannot steal keyboard focus before Ctrl+C is sent to the user's
                // window, which would cause the clipboard capture to fail.
                string? selected = await ClipboardHelper.CaptureSelectionAsync();
                if (string.IsNullOrWhiteSpace(selected) || GetForegroundWindow() != originalWindow)
                {
                    ShowBalloon("OmniKey AI", "No text selected. Please select text and try again.");
                    return;
                }

                // Check directive on raw text before any normalization so the
                // @omniAgent token is never accidentally stripped or transformed.
                if (command == EnhanceCommand.Task && AgentRunner.ContainsAgentDirective(selected))
                {
                    Program.WpfApp.Dispatcher.Invoke(() =>
                    {
                        ChatModel.Shared.PrepareHotkeyDraft(selected);
                        Program.ShowMainWindow<ChatPage>();
                    });
                    return;
                }

                ShowBalloon("OmniKey AI", actionName + "\u2026");
                string normalized = ClipboardHelper.NormalizeOriginalText(selected);

                string result;
                try
                {
                    try
                    {
                        result = await _apiClient.SendAsync(normalized, command);
                    }
                    catch (ApiException ex) when (command == EnhanceCommand.Task && ex.StatusCode == 404 &&
                        (ex.Code == "DEFAULT_TASK_INSTRUCTIONS_REQUIRED" || ex.Message == "No system prompt found for command: task"))
                    {
                        if (Program.PromptForDefaultTaskInstructions() is null) return;
                        result = await _apiClient.SendAsync(normalized, command);
                    }
                }
                catch (Exception ex)
                {
                    ShowBalloon("OmniKey AI", "Error contacting backend: " + ex.Message);
                    return;
                }

                if (string.IsNullOrWhiteSpace(result))
                {
                    ShowBalloon("OmniKey AI", "Backend returned empty response; keeping original text.");
                    return;
                }

                bool pasted = await RestoreFocusAndPasteAsync(originalWindow, result);
                ShowBalloon("OmniKey AI", pasted ? "Text updated." : "Could not paste into the original app.");
            }
            finally
            {
                _isProcessing = false;
            }
        }

        // Brings the original window back to the foreground (mirroring macOS behavior),
        // waits for it to activate, then pastes the result via Ctrl+V.
        private async Task<bool> RestoreFocusAndPasteAsync(IntPtr windowHandle, string text)
        {
            if (windowHandle == IntPtr.Zero) return false;
            if (GetForegroundWindow() != windowHandle)
            {
                if (!SetForegroundWindow(windowHandle)) return false;
                await Task.Delay(250);
            }
            return await ClipboardHelper.ReplaceSelectionAsync(text, () => GetForegroundWindow() == windowHandle);
        }

        // ─── Win32 hotkey registration ────────────────────────────────

        private void RegisterHotkeys()
        {
            RegisterHotKey(Handle, HOTKEY_ID_ENHANCE, MOD_CONTROL, (uint)Keys.E);
            RegisterHotKey(Handle, HOTKEY_ID_GRAMMAR, MOD_CONTROL, (uint)Keys.G);
            RegisterHotKey(Handle, HOTKEY_ID_TASK,    MOD_CONTROL | MOD_NOREPEAT, (uint)Keys.T);
        }

        private void UnregisterHotkeys()
        {
            UnregisterHotKey(Handle, HOTKEY_ID_ENHANCE);
            UnregisterHotKey(Handle, HOTKEY_ID_GRAMMAR);
            UnregisterHotKey(Handle, HOTKEY_ID_TASK);
        }

        /// <summary>
        /// How long hotkey feedback stays on screen. These are transient
        /// acknowledgements ("Text updated.", "Enhancing Prompt…") that the
        /// user reads at a glance, so they clear quickly instead of sitting
        /// over whatever they went back to typing in.
        /// </summary>
        private static readonly TimeSpan ToastDuration = TimeSpan.FromMilliseconds(1600);

        /// <summary>
        /// Routed through <see cref="ToastWindow"/> rather than the tray
        /// balloon: the shell ignores ShowBalloonTip's timeout on Windows
        /// 10/11 and holds the notification for the system duration (5s+),
        /// which is far too long for per-keystroke feedback. See ToastWindow
        /// for the full rationale.
        /// </summary>
        private void ShowBalloon(string title, string text)
        {
            if (IsDisposed) return;

            _toast ??= new ToastWindow();
            _toast.Show(title, text, ToastDuration);
        }

        [DllImport("user32.dll")]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);
    }
}
