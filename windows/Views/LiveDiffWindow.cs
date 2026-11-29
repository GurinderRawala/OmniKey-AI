using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;
using OmniKey.Windows.Diffs;

namespace OmniKey.Windows.Views;

/// <summary>Native, virtualized live patch viewer; no server round trip is needed for captured bytes.</summary>
internal sealed class LiveDiffWindow : Window
{
    private readonly string _sessionId;
    private readonly string _turnId;
    private int _revision;
    private readonly TextBlock _status = new() { Margin = new Thickness(0, 0, 0, 10), TextWrapping = TextWrapping.Wrap };
    private readonly TextEditor _patch = new()
    {
        IsReadOnly = true, ShowLineNumbers = true, WordWrap = false,
        FontFamily = new FontFamily("Consolas"), FontSize = 13,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
    };

    internal LiveDiffWindow(string sessionId, LiveTurnDiff snapshot)
    {
        _sessionId = sessionId; _turnId = snapshot.TurnId;
        Title = "OmniKey AI — Turn changes";
        Width = 980; Height = 720; MinWidth = 520; MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "Nord.PanelBackgroundBrush");
        _status.SetResourceReference(TextBlock.ForegroundProperty, "Nord.PrimaryTextBrush");
        _patch.SetResourceReference(Control.ForegroundProperty, "Nord.PrimaryTextBrush");
        _patch.SetResourceReference(Control.BackgroundProperty, "Nord.EditorBackgroundBrush");
        System.Windows.Automation.AutomationProperties.SetName(_patch, "Unified file changes");
        _patch.TextArea.TextView.LineTransformers.Add(new DiffColors());
        var layout = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(_status, Dock.Top); layout.Children.Add(_status); layout.Children.Add(_patch); Content = layout;
        Apply(snapshot);
        Loaded += (_, _) => ChatModel.Shared.StateChanged += OnStateChanged;
        Closed += (_, _) => ChatModel.Shared.StateChanged -= OnStateChanged;
    }

    private void OnStateChanged(object? sender, EventArgs e)
    {
        if (ChatModel.Shared.ActiveSessionId != _sessionId) return;
        var snapshot = ChatModel.Shared.Messages.SelectMany(message => message.Blocks)
            .Select(block => block.LiveDiff).LastOrDefault(diff => diff?.TurnId == _turnId);
        if (snapshot is not null && snapshot.Revision > _revision) Apply(snapshot);
    }

    private void Apply(LiveTurnDiff snapshot)
    {
        _revision = snapshot.Revision;
        var counts = snapshot.Counts;
        string caveats = string.Join("\n", snapshot.Coverage.Where(c => c.status != "complete").Select(c => $"{c.root}: {c.reason}"));
        _status.Text = $"{snapshot.StatusText} · {counts.Files} files · +{counts.Additions} −{counts.Deletions}" +
            (caveats.Length == 0 ? "" : "\n" + caveats);
        string text = string.Join("\n", snapshot.Repositories.Select(repo => $"Repository: {repo.root}\n{repo.patch}"));
        if (string.IsNullOrEmpty(text)) text = snapshot.State == LiveDiffState.Error ? snapshot.StatusText :
            snapshot.Coverage.Count == 0 ? "Waiting for a workspace baseline. No captured files are available yet." : "No captured file changes.";
        if (_patch.Text == text) return;
        double offset = _patch.VerticalOffset;
        _patch.Text = text;
        _patch.ScrollToVerticalOffset(offset);
    }

    private sealed class DiffColors : DocumentColorizingTransformer
    {
        protected override void ColorizeLine(DocumentLine line)
        {
            if (line.Length == 0) return;
            char first = CurrentContext.Document.GetCharAt(line.Offset);
            string? key = first switch { '+' => "Nord.AccentGreenBrush", '-' => "PaletteRedBrush", '@' => "Nord.AccentBlueBrush", _ => null };
            if (key is null || Application.Current.TryFindResource(key) is not Brush brush) return;
            ChangeLinePart(line.Offset, line.EndOffset, element => element.TextRunProperties.SetForegroundBrush(brush));
        }
    }
}
