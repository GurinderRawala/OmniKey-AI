using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using OmniKey.Windows.Views;
using Wpf.Ui.Appearance;
using System.Windows.Media;

internal static partial class Program
{
    private static void ExerciseTrayNotice()
    {
        var notice = new TrayNoticeWindow();
        try
        {
            notice.Show(); Pump();
            var card = (Border)notice.Content;
            if (Math.Abs(notice.Width - 299) > 0.1 || card.LayoutTransform is not ScaleTransform scale ||
                scale.ScaleX != 0.65 || scale.ScaleY != 0.65)
                throw new Exception($"Tray scale mismatch: width={notice.Width}, min={notice.MinWidth}, transform={card.LayoutTransform.Value}.");
            if (notice.Details.FontSize * scale.ScaleY < 13 || notice.MoreButton.FontSize * scale.ScaleY < 13)
                throw new Exception("Compact tray card must retain readable body and button text.");
            if (!notice.ExtendsContentIntoTitleBar || notice.WindowCornerPreference != Wpf.Ui.Controls.WindowCornerPreference.Round)
                throw new Exception("Tray notice must use rounded, chromeless Fluent styling.");
            foreach (var theme in new[] { ApplicationTheme.Light, ApplicationTheme.Dark })
            {
                ((OmniKey.Windows.App)Application.Current).Theme.SetPreference(theme);
                Pump();
                if (((SolidColorBrush)notice.Foreground).Color != ((SolidColorBrush)notice.FindResource("Nord.PrimaryTextBrush")).Color)
                    throw new Exception("Tray notice text must follow the active app theme.");
                Capture(notice, $"tray-notice-{theme.ToString().ToLowerInvariant()}");
            }

            if (notice.ShowInTaskbar || notice.ShowActivated || notice.Details.IsVisible)
                throw new Exception("Tray notice must not activate or show expanded details initially.");
            var invoke = (IInvokeProvider)new ButtonAutomationPeer(notice.MoreButton).GetPattern(PatternInterface.Invoke);
            invoke.Invoke(); Pump();
            if (!notice.Details.IsVisible || !notice.Details.Text.Contains("Show hidden icons") ||
                !notice.Details.Text.Contains("Exit") || !Equals(notice.MoreButton.Content, "Show Less"))
                throw new Exception("Show More must explain tray location, reopening and exiting.");
            var area = SystemParameters.WorkArea;
            if (notice.Top < area.Top || notice.Top + notice.ActualHeight > area.Bottom + 1)
                throw new Exception("Expanded tray notice must fit the work area.");
            Capture(notice, "tray-notice-expanded");
            invoke.Invoke(); Pump();
            if (notice.Details.IsVisible) throw new Exception("Show Less must collapse details.");
            var dismiss = (Button)notice.FindName("DismissAction");
            ((IInvokeProvider)new ButtonAutomationPeer(dismiss).GetPattern(PatternInterface.Invoke)).Invoke();
            Pump();
            if (notice.IsVisible) throw new Exception("Got it must dismiss the tray notice.");
            Console.WriteLine("PASS: rounded Fluent tray notice follows both themes, expands guidance, fits the work area and dismisses.");
        }
        finally { notice.Close(); }
    }
}
