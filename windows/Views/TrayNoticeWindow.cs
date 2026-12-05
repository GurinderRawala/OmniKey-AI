using System;
using System.Windows;
using System.Windows.Controls;

namespace OmniKey.Windows.Views
{
    /// <summary>Non-activating, dismissible guidance after the main window closes.</summary>
    internal sealed class TrayNoticeWindow : Window
    {
        internal const string NoticeText = "This window will be minimized to the tray area.";
        internal const string HelpText = "The tray area is on the taskbar near the clock, usually at the bottom-right of your screen. "
            + "If the OmniKey icon is hidden, select the up arrow (Show hidden icons). "
            + "Click the OmniKey icon and choose Agent Chat to reopen the window. To quit OmniKey completely, choose Exit from its tray menu.";

        internal Button MoreButton { get; }
        internal TextBlock Details { get; }

        internal TrayNoticeWindow()
        {
            Title = "OmniKey is running in the tray";
            Width = 390;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStyle = WindowStyle.ToolWindow;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            SetResourceReference(BackgroundProperty, "Nord.PanelBackgroundBrush");
            SetResourceReference(ForegroundProperty, "Nord.PrimaryTextBrush");

            var panel = new StackPanel { Margin = new Thickness(20) };
            panel.Children.Add(new TextBlock { Text = NoticeText, TextWrapping = TextWrapping.Wrap,
                FontSize = 15, FontWeight = FontWeights.SemiBold });
            Details = new TextBlock { Text = HelpText, TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 12, 0, 0), Visibility = Visibility.Collapsed };
            panel.Children.Add(Details);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 16, 0, 0) };
            MoreButton = new Button { Content = "Show More", Padding = new Thickness(12, 6, 12, 6) };
            MoreButton.Click += (_, _) => {
                bool expand = Details.Visibility != Visibility.Visible;
                Details.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
                MoreButton.Content = expand ? "Show Less" : "Show More";
            };
            var dismiss = new Button { Content = "Dismiss", Padding = new Thickness(12, 6, 12, 6),
                Margin = new Thickness(8, 0, 0, 0), IsCancel = true };
            dismiss.Click += (_, _) => Close();
            actions.Children.Add(MoreButton);
            actions.Children.Add(dismiss);
            panel.Children.Add(actions);
            Content = panel;
            SizeChanged += (_, _) => {
                var area = SystemParameters.WorkArea;
                Left = Math.Max(area.Left, area.Right - ActualWidth - 16);
                Top = Math.Max(area.Top, area.Bottom - ActualHeight - 16);
            };
        }
    }
}
