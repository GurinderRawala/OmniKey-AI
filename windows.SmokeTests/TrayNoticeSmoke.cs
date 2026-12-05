using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using OmniKey.Windows.Views;

internal static partial class Program
{
    private static void ExerciseTrayNotice()
    {
        var notice = new TrayNoticeWindow();
        try
        {
            notice.Show(); Pump();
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
            Console.WriteLine("PASS: tray notice expands, explains hidden icons, and stays inside work area.");
        }
        finally { notice.Close(); }
    }
}
