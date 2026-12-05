using System;
using System.Windows;
using System.Windows.Controls;

namespace OmniKey.Windows.Views
{
    /// <summary>Non-activating, dismissible guidance after the main window closes.</summary>
    internal sealed partial class TrayNoticeWindow : Wpf.Ui.Controls.FluentWindow
    {
        internal const string NoticeText = "This window will be minimized to the tray area.";
        internal const string HelpText = "The tray area is on the taskbar near the clock, usually at the bottom-right of your screen. "
            + "If the OmniKey icon is hidden, select the up arrow (Show hidden icons). "
            + "Click the OmniKey icon and choose Agent Chat to reopen the window. To quit OmniKey completely, choose Exit from its tray menu.";

        internal Button MoreButton { get; }
        internal TextBlock Details { get; }

        internal TrayNoticeWindow()
        {
            InitializeComponent();
            MoreButton = MoreAction;
            Details = HelpDescription;
            MoreButton.Click += (_, _) => {
                bool expand = GuidancePanel.Visibility != Visibility.Visible;
                GuidancePanel.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
                MoreButton.Content = expand ? "Show Less" : "Show More";
                System.Windows.Automation.AutomationProperties.SetHelpText(MoreButton,
                    expand ? "Collapse tray location guidance" : "Expand tray location guidance");
            };
            DismissAction.Click += (_, _) => Close();
            CloseAction.Click += (_, _) => Close();
            SizeChanged += (_, _) => {
                var area = SystemParameters.WorkArea;
                Left = Math.Max(area.Left, area.Right - ActualWidth - 16);
                Top = Math.Max(area.Top, area.Bottom - ActualHeight - 16);
                MaxHeight = area.Height - 32;
            };
        }
    }
}
