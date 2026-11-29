using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Xunit;

namespace OmniKey.Windows.Tests;

public sealed class ChatTypingIndicatorTests
{
    private static string Root([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "..");

    [Theory]
    [InlineData("HasToolActivities")]
    [InlineData("HasProgressMilestones")]
    [InlineData("HasThinking")]
    [InlineData("HasSkillNotices")]
    [InlineData("HasFinalAnswer")]
    [InlineData("HasPlainText")]
    public void AwaitingIndicatorExcludesEveryVisibleActivityCategory(string property)
    {
        string source = File.ReadAllText(Path.Combine(Root(), "windows", "ViewModels", "ChatViewModel.cs"));
        string predicate = source.Split('\n').Single(line => line.Contains("public bool IsAwaitingFirstBlock =>"));
        Assert.Contains("IsAssistant && IsStreaming", predicate);
        Assert.Contains("!" + property, predicate);
        // Baseline/loading diff metadata must not hide the initial waiting state.
        Assert.DoesNotContain("!HasChanges", predicate);
    }

    [Fact]
    public void DotsVisibilityUsesTheAwaitingPredicate()
    {
        var page = XDocument.Load(Path.Combine(Root(), "windows", "Views", "Pages", "ChatPage.xaml"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var dot = page.Descendants().Single(e => (string?)e.Attribute(x + "Name") == "TypingDot1");
        Assert.Contains(dot.Ancestors(), e => (string?)e.Attribute("Visibility") ==
            "{Binding IsAwaitingFirstBlock, Converter={StaticResource BooleanToVisibilityConverter}}");
    }
}
