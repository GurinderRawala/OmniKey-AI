using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Xunit;

namespace OmniKey.Windows.Tests;

public sealed class MarkdownEditorBindingTests
{
    private static string Root([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "..");

    [Theory]
    [InlineData("ChatPage.xaml", "InputText")]
    [InlineData("SkillsPage.xaml", "EditInstructions")]
    [InlineData("TaskInstructionsPage.xaml", "Instructions")]
    public void InlineMarkdownEditorPreservesTwoWaySource(string page, string property)
    {
        var doc = XDocument.Load(Path.Combine(Root(), "windows", "Views", "Pages", page));
        Assert.DoesNotContain(doc.Descendants(), e => e.Name.LocalName == "MarkdownPreview");
        var editor = doc.Descendants().Single(e => e.Name.LocalName == "MarkdownInput");
        Assert.Equal("{Binding " + property + ", Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}", (string?)editor.Attribute("Source"));
        Assert.Null(editor.Attribute("IsReadOnly"));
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
}
