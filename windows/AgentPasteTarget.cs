using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using System.Windows.Forms;
namespace OmniKey.Windows;
// Capture a selection rather than trusting a window handle that may be reused.
internal sealed class AgentPasteTarget
{
    private readonly IntPtr _window;
    private readonly AutomationElement? _element;
    private readonly TextPatternRange? _selection;
    private readonly string? _text;
    private readonly uint _process;
    private AgentPasteTarget(IntPtr window)
    {
        _window = window;
        GetWindowThreadProcessId(window, out _process);
        try
        {
            _element = AutomationElement.FocusedElement;
            if (_element.Current.ProcessId != _process) return;
            if (_element.TryGetCurrentPattern(TextPattern.Pattern, out var pattern))
            {
                var ranges = ((TextPattern)pattern).GetSelection();
                if (ranges.Length == 1) { _selection = ranges[0].Clone(); _text = _selection.GetText(-1); }
            }
        }
        catch { /* Unsupported controls use manual delivery. */ }
    }
    internal static AgentPasteTarget Capture(IntPtr window) => new(window);
    internal async Task<bool> TryPasteAsync(string result, TimeSpan elapsed)
    {
        IDataObject? previousClipboard = null;
        uint ownedClipboardSequence = 0;
        bool pasted = false;
        try
        {
            var deliveryStarted = System.Diagnostics.Stopwatch.GetTimestamp();
            var foreground = GetForegroundWindow();
            GetWindowThreadProcessId(foreground, out var foregroundProcess);
            GetWindowThreadProcessId(_window, out var targetProcess);
            bool safe = foreground == _window || foregroundProcess == (uint)Environment.ProcessId;
            bool available = IsWindow(_window) && targetProcess == _process && _selection != null && _element != null;
            if (!AgentCompletionPolicy.CanAutoPaste(elapsed, available, safe)) return false;
            if (!SetForegroundWindow(_window)) return false;
            await Task.Delay(150);
            if (GetForegroundWindow() != _window || !_element!.Current.IsEnabled) return false;
            if (!Automation.Compare(AutomationElement.FocusedElement, _element)) return false;
            if (!_element.TryGetCurrentPattern(TextPattern.Pattern, out var value)) return false;
            if (_element.TryGetCurrentPattern(ValuePattern.Pattern, out var editable) && ((ValuePattern)editable).Current.IsReadOnly) return false;
            var ranges = ((TextPattern)value).GetSelection();
            if (ranges.Length != 1 || ranges[0].CompareEndpoints(TextPatternRangeEndpoint.Start, _selection!, TextPatternRangeEndpoint.Start) != 0
                || ranges[0].CompareEndpoints(TextPatternRangeEndpoint.End, _selection!, TextPatternRangeEndpoint.End) != 0
                || ranges[0].GetText(-1) != _text) return false;
            if (!AgentCompletionPolicy.CanAutoPaste(elapsed + System.Diagnostics.Stopwatch.GetElapsedTime(deliveryStarted), true, true)) return false;
            previousClipboard = Clipboard.GetDataObject();
            Clipboard.SetText(result);
            ownedClipboardSequence = GetClipboardSequenceNumber();
            // No await between the final foreground check and paste.
            if (GetForegroundWindow() != _window ||
                !AgentCompletionPolicy.CanAutoPaste(elapsed + System.Diagnostics.Stopwatch.GetElapsedTime(deliveryStarted), true, true)) return false;
            SendKeys.SendWait("^v");
            pasted = true;
            return true;
        }
        catch { return false; }
        finally
        {
            // Never overwrite a clipboard update made by the user or another app.
            if (!pasted && ownedClipboardSequence != 0 && GetClipboardSequenceNumber() == ownedClipboardSequence)
            {
                try
                {
                    if (previousClipboard != null) Clipboard.SetDataObject(previousClipboard, true);
                    else Clipboard.Clear();
                }
                catch { /* The result remains available on the session page. */ }
            }
        }
    }
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
}
