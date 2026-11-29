using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Xunit;

namespace OmniKey.Windows.Tests;

public sealed class MarkdownEditorBindingTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static string Root([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "..");

    [Theory]
    [InlineData("SessionRowTemplate")]
    [InlineData("SessionGroupHeaderTemplate")]
    public void SidebarShowsRunningStateIndependentlyOfSelection(string key)
    {
        var doc = XDocument.Load(Path.Combine(Root(), "windows", "Views", "Pages", "ChatPage.xaml"));
        var template = doc.Descendants().Single(e => (string?)e.Attribute(X + "Key") == key);
        var ring = Assert.Single(template.Descendants(), e => e.Name.LocalName == "ProgressRing");
        Assert.Equal("{Binding IsRunning}", (string?)ring.Attribute("IsIndeterminate"));
        Assert.Equal("{Binding IsRunning, Converter={StaticResource BooleanToVisibilityConverter}}", (string?)ring.Attribute("Visibility"));
        Assert.NotNull(ring.Attribute("AutomationProperties.Name"));
        Assert.Contains(template.Descendants().Attributes(), a => a.Value.Contains("Binding IsActive"));
    }

    [Fact]
    public void SidebarUsesPerSessionRunStateIncludingCollapsedGroups()
    {
        string vm = File.ReadAllText(Path.Combine(Root(), "windows", "ViewModels", "ChatViewModel.cs"));
        Assert.Contains("session.IsRunning = _model.IsSessionRunning(session.Id)", vm);
        Assert.Contains("session.IsActive = session.Id == _model.ActiveSessionId", vm);
        Assert.Contains("IsRunning = sessions.Any(session => session.IsRunning)", vm);
        Assert.Contains("IsActive = sessions.Any(session => session.IsActive)", vm);
        string model = File.ReadAllText(Path.Combine(Root(), "windows", "ChatModel.cs"));
        Assert.Contains("_states.TryGetValue(sessionId, out var state) && state.IsRunning", model);
    }

    [Fact]
    public void RunningToolUsesLighterSurfaceAndStateBoundAnimation()
    {
        var doc = XDocument.Load(Path.Combine(Root(), "windows", "Views", "Pages", "ChatPage.xaml"));
        var style = doc.Descendants().Single(e => (string?)e.Attribute(X + "Key") == "Chat.ToolDisclosureStyle");
        Assert.Equal("{StaticResource OK.DisclosureButtonStyle}", (string?)style.Attribute("BasedOn"));
        Assert.Contains(style.Descendants(), e => (string?)e.Attribute("Property") == "Background" && (string?)e.Attribute("Value") == "#405E81AC");
        var template = doc.Descendants().Single(e => (string?)e.Attribute(X + "Key") == "TimelineRowTemplate");
        Assert.Contains(template.Descendants(), e => (string?)e.Attribute("Style") == "{StaticResource Chat.ToolDisclosureStyle}" && e.Attribute("Background") == null);
        var ring = Assert.Single(template.Descendants(), e => e.Name.LocalName == "ProgressRing");
        Assert.Equal("{Binding IsActive}", (string?)ring.Attribute("IsIndeterminate"));
        Assert.Equal("{Binding IsActive, Converter={StaticResource BooleanToVisibilityConverter}}", (string?)ring.Attribute("Visibility"));
    }

    [Fact]
    public void ProgressRowsStayVisibleAndStreamingReplacementsFollowReadingIntent()
    {
        var doc = XDocument.Load(Path.Combine(Root(), "windows", "Views", "Pages", "ChatPage.xaml"));
        var timeline = doc.Descendants().Single(e => (string?)e.Attribute("ItemsSource") == "{Binding TimelineBlocks}");
        Assert.Null(timeline.Attribute("Visibility"));
        Assert.Contains(doc.Descendants(), e => (string?)e.Attribute("Text") == "{Binding ReasoningText}");
        string page = File.ReadAllText(Path.Combine(Root(), "windows", "Views", "Pages", "ChatPage.xaml.cs"));
        Assert.Contains("NotifyCollectionChangedAction.Replace", page);
        Assert.Contains("ReferenceEquals(e.OriginalSource, TranscriptScroll)", page);
        Assert.Contains("_scrollFollow.FollowsLatest", page);
        string vm = File.ReadAllText(Path.Combine(Root(), "windows", "ViewModels", "ChatViewModel.cs"));
        Assert.Contains("ReasoningText => ProgressMilestoneText.TrySanitizeReasoning", vm);
    }

    [Fact]
    public void ChatTimelineAndSetupUseBoundedSeparateLayoutRegions()
    {
        var doc = XDocument.Load(Path.Combine(Root(), "windows", "Views", "Pages", "ChatPage.xaml"));
        var transcript = doc.Descendants().Single(e => (string?)e.Attribute(X + "Name") == "TranscriptScroll");
        Assert.Equal("Stretch", (string?)transcript.Attribute("HorizontalContentAlignment"));
        var timeline = doc.Descendants().Single(e => (string?)e.Attribute("ItemsSource") == "{Binding TimelineBlocks}");
        Assert.Null(timeline.Attribute("Visibility"));
        Assert.Contains(doc.Descendants(), e => (string?)e.Attribute("IsIndeterminate") == "{Binding IsAwaitingTool}");
        Assert.DoesNotContain(doc.Descendants(), e => (string?)e.Attribute("Text") == "{Binding ThinkingHeaderText}");
        var tools = doc.Descendants().Single(e => (string?)e.Attribute(X + "Key") == "TimelineRowTemplate");
        Assert.Contains(tools.Descendants(), e => (string?)e.Attribute("Text") == "{Binding Text, Mode=OneWay}" && (string?)e.Attribute("IsReadOnly") == "True");
        Assert.DoesNotContain(tools.Descendants(), e => e.Name.LocalName == "Button.Template");
        var setup = doc.Descendants().Single(e => e.Name.LocalName == "WrapPanel" && (string?)e.Attribute("Grid.ColumnSpan") == "4");
        Assert.Equal("0", (string?)setup.Attribute("Grid.Row"));
        Assert.Contains(setup.Parent!.Elements(), e => e.Name.LocalName == "Grid" && (string?)e.Attribute("Grid.Column") == "3" && (string?)e.Attribute("Grid.Row") == "1");
    }

    [Theory]
    [InlineData("ChatPage.xaml", "InputText")]
    [InlineData("SkillsPage.xaml", "EditInstructions")]
    [InlineData("TaskInstructionsPage.xaml", "Instructions")]
    [InlineData("ScheduledJobsPage.xaml", "EditorPrompt")]
    [InlineData("MCPServersPage.xaml", "EditArgs")]
    [InlineData("MCPServersPage.xaml", "EditHeaders")]
    public void RestoredMarkdownPreviewKeepsRawEditorSource(string page, string property)
    {
        var doc = XDocument.Load(Path.Combine(Root(), "windows", "Views", "Pages", page));
        var preview = doc.Descendants().Single(e => e.Name.LocalName == "MarkdownPreview" && (string?)e.Attribute("Source") == "{Binding " + property + "}");
        Assert.Equal("{Binding " + property + "}", (string?)preview.Attribute("Source"));
        Assert.Null(preview.Attribute("DockPanel.Dock"));
        Assert.Equal("Right", (string?)preview.Attribute("HorizontalAlignment"));
        Assert.Equal("Top", (string?)preview.Attribute("VerticalAlignment"));
        Assert.Equal("1", (string?)preview.Attribute("Panel.ZIndex"));
        var editor = doc.Descendants().Single(e => e.Name.LocalName == "TextBox" && (string?)e.Attribute("Text") == "{Binding " + property + ", UpdateSourceTrigger=PropertyChanged}");
        Assert.Equal("True", (string?)editor.Attribute("AcceptsReturn"));
        Assert.Null(editor.Attribute("IsReadOnly"));
        Assert.Equal(preview.Parent, editor.Parent);
        Assert.Equal("Grid", editor.Parent!.Name.LocalName);
        Assert.Equal("8,8,52,8", (string?)editor.Attribute("Padding"));
        Assert.Null(preview.Attribute("Grid.Row"));
        Assert.Null(editor.Attribute("Grid.Row"));
    }

    [Fact]
    public void SkillsAreVisibleWithoutOpeningThinking()
    {
        var doc = XDocument.Load(Path.Combine(Root(), "windows", "Views", "Pages", "ChatPage.xaml"));
        var notices = doc.Descendants().Single(e => (string?)e.Attribute("ItemsSource") == "{Binding SkillNotices}");
        Assert.Equal("{Binding HasSkillNotices, Converter={StaticResource BooleanToVisibilityConverter}}", (string?)notices.Attribute("Visibility"));
        Assert.Contains(notices.Descendants(), e => (string?)e.Attribute("Text") == "{Binding ExpandedSummary}");
    }

    [Fact]
    public void SidebarHasPersistentActionsButtonAndAnchoredPrCard()
    {
        var doc = XDocument.Load(Path.Combine(Root(), "windows", "Views", "Pages", "ChatPage.xaml"));
        var actions = doc.Descendants().Single(e => (string?)e.Attribute("Click") == "OnSessionActionsClick");
        Assert.Null(actions.Attribute("Visibility"));
        Assert.Equal("Chat actions", (string?)actions.Attribute("AutomationProperties.Name"));
        var popup = doc.Descendants().Single(e => e.Name.LocalName == "Popup" && (string?)e.Attribute("PlacementTarget") == "{Binding ElementName=SessionPullRequestsButton}");
        Assert.Equal("{Binding ElementName=SessionPullRequestsButton}", (string?)popup.Attribute("PlacementTarget"));
        Assert.Equal("False", (string?)popup.Attribute("StaysOpen"));
        Assert.Contains(popup.Descendants(), e => (string?)e.Attribute("ItemsSource") == "{Binding GitHubInfo.PullRequests}");
        Assert.Contains(popup.Descendants(), e => ((string?)e.Attribute("Command"))?.Contains("AncestorType=ItemsControl") == true);
    }

    [Fact]
    public void SessionMenuUsesPlacementTargetForAllCommands()
    {
        var doc = XDocument.Load(Path.Combine(Root(), "windows", "Views", "Pages", "ChatPage.xaml"));
        var menu = doc.Descendants().Single(e => e.Name.LocalName == "ContextMenu");
        foreach (var item in menu.Elements().Where(e => e.Name.LocalName == "MenuItem"))
        {
            Assert.Contains("PlacementTarget.Tag.", (string?)item.Attribute("Command"));
            Assert.Equal("{Binding}", (string?)item.Attribute("CommandParameter"));
        }
    }
    [Fact]
    public void SharedDisclosureStyleUsesWhiteForegroundAndFocusState()
    {
        var app = XDocument.Load(Path.Combine(Root(), "windows", "App.xaml"));
        var style = app.Descendants().Single(e => e.Name.LocalName == "Style" && (string?)e.Attribute(X + "Key") == "OK.DisclosureButtonStyle");
        Assert.Contains(style.Descendants(), e => e.Name.LocalName == "Setter" && (string?)e.Attribute("Property") == "Foreground" && ((string?)e.Attribute("Value"))?.Contains("OK.DisclosureForegroundBrush") == true);
        Assert.Contains(style.Descendants(), e => e.Name.LocalName == "Trigger" && (string?)e.Attribute("Property") == "IsKeyboardFocused");
        foreach (string page in new[] { "ChatPage.xaml", "SettingsPage.xaml", "AgentSessionPage.xaml" })
        {
            string text = System.IO.File.ReadAllText(Path.Combine(Root(), "windows", "Views", "Pages", page));
            Assert.Contains("OK.DisclosureButtonStyle", text);
        }
    }

    [Fact]
    public void GithubButtonLivesInRightHeaderAndProgressToolsAndLiveDiffHaveDedicatedViews()
    {
        var doc = XDocument.Load(Path.Combine(Root(), "windows", "Views", "Pages", "ChatPage.xaml"));
        var button = doc.Descendants().Single(e => (string?)e.Attribute(X + "Name") == "SessionPullRequestsButton");
        Assert.Equal("StackPanel", button.Parent!.Name.LocalName);
        Assert.Equal("1", (string?)button.Parent.Attribute("Grid.Column"));
        Assert.Contains(doc.Descendants(), e => (string?)e.Attribute("ItemsSource") == "{Binding TimelineBlocks}");
        Assert.Contains(doc.Descendants(), e => (string?)e.Attribute("Text") == "{Binding ReasoningText}");
        Assert.Contains(doc.Descendants(), e => (string?)e.Attribute("Text") == "{Binding ToolStatusLabel}");
        Assert.Contains(doc.Descendants(), e => (string?)e.Attribute("Text") == "{Binding LiveDiffStatus}");
        string vm = System.IO.File.ReadAllText(Path.Combine(Root(), "windows", "ViewModels", "ChatViewModel.cs"));
        Assert.Contains("if (_model.IsRunning && !force) return", vm);
        Assert.Contains("turnCompleted", vm);
    }
    [Fact]
    public void PreviewUsesAStableAccessibleButtonAndFramedPanel()
    {
        var doc = XDocument.Load(Path.Combine(Root(), "windows", "Controls", "MarkdownPreview.xaml"));
        var button = doc.Descendants().Single(e => (string?)e.Attribute(X + "Name") == "PreviewButton");
        Assert.Equal("ToggleButton", button.Name.LocalName);
        Assert.Equal("False", (string?)button.Attribute("IsChecked"));
        Assert.Equal("Markdown preview", (string?)button.Attribute("AutomationProperties.Name"));
        var panel = doc.Descendants().Single(e => (string?)e.Attribute(X + "Name") == "PreviewPanel");
        var popup = doc.Descendants().Single(e => (string?)e.Attribute(X + "Name") == "PreviewPopup");
        Assert.Equal(panel.Parent, popup);
        Assert.Equal("False", (string?)popup.Attribute("StaysOpen"));
        Assert.Equal("{Binding IsChecked, ElementName=PreviewButton, Mode=TwoWay}", (string?)popup.Attribute("IsOpen"));
        Assert.Equal("8", (string?)panel.Attribute("CornerRadius"));
        Assert.Contains(doc.Descendants(), e => (string?)e.Attribute("Property") == "Foreground" && (string?)e.Attribute("Value") == "White");
        foreach (string state in new[] { "IsChecked", "IsMouseOver", "IsPressed", "IsKeyboardFocused", "IsEnabled" })
            Assert.Contains(doc.Descendants(), e => e.Name.LocalName == "Trigger" && (string?)e.Attribute("Property") == state);
        Assert.DoesNotContain(doc.Descendants(), e => e.Name.LocalName == "Expander");
        Assert.Equal("Right", (string?)button.Attribute("HorizontalAlignment"));
        Assert.DoesNotContain(button.Descendants(), e => e.Name.LocalName == "TextBlock");
        Assert.Single(button.Elements(), e => e.Name.LocalName == "SymbolIcon");
        Assert.Equal("Preview Markdown", (string?)button.Attribute("ToolTip"));
        foreach (string dimension in new[] { "Width", "Height" })
            Assert.Contains(doc.Descendants(), e => (string?)e.Attribute("Property") == dimension && (string?)e.Attribute("Value") == "30");
    }
    [Fact]
    public void AllEditableMultilineInputsHavePreviewAndNoClearButtonOverrides()
    {
        foreach (string path in Directory.EnumerateFiles(Path.Combine(Root(), "windows", "Views"), "*.xaml", SearchOption.AllDirectories))
        {
            var doc = XDocument.Load(path);
            foreach (var editor in doc.Descendants().Where(e => e.Name.LocalName == "TextBox" && (string?)e.Attribute("AcceptsReturn") == "True"))
            {
                Assert.Equal("Grid", editor.Parent!.Name.LocalName);
                Assert.Single(editor.Parent.Elements(), e => e.Name.LocalName == "MarkdownPreview");
            }
            Assert.DoesNotContain(doc.Descendants(), e => (string?)e.Attribute("ClearButtonEnabled") == "True");
        }
        var app = XDocument.Load(Path.Combine(Root(), "windows", "App.xaml"));
        var style = app.Descendants().Single(e => e.Name.LocalName == "Style" && (string?)e.Attribute("TargetType") == "{x:Type ui:TextBox}");
        Assert.Equal("{StaticResource DefaultUiTextBoxStyle}", (string?)style.Attribute("BasedOn"));
        Assert.Contains(style.Elements(), e => (string?)e.Attribute("Property") == "ClearButtonEnabled" && (string?)e.Attribute("Value") == "False");
    }

    [Fact]
    public void SentUserMessagesRenderMarkdownAndKeepTheirCopyCommand()
    {
        var doc = XDocument.Load(Path.Combine(Root(), "windows", "Views", "Pages", "ChatPage.xaml"));
        var template = doc.Descendants().Single(e => (string?)e.Attribute(X + "Key") == "UserMessageTemplate");
        XNamespace markdown = "clr-namespace:OmniKey.Windows.MarkdownRender";
        var viewer = template.Descendants().Single(e => e.Name.LocalName == "FlowDocumentScrollViewer");
        Assert.Equal("{Binding Text}", (string?)viewer.Attribute(markdown + "Markdown.Source"));
        Assert.Equal("OnInnerScrollableMouseWheel", (string?)viewer.Attribute("PreviewMouseWheel"));
        Assert.Equal("Disabled", (string?)viewer.Attribute("VerticalScrollBarVisibility"));
        Assert.Contains(template.Descendants(), e => (string?)e.Attribute("Command") == "{Binding CopyVisibleTextCommand}");
    }
}
