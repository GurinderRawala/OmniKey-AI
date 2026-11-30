using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using OmniKey.Windows.ViewModels;
using Xunit;

namespace OmniKey.Windows.Tests;

public sealed class ChatSendLayoutTests
{
    private static string Root([CallerFilePath] string path = "") => Path.Combine(Path.GetDirectoryName(path)!, "..");

    [Fact]
    public void FirstSendOfMultilinePromptCannotBecomeAMultilineHeader()
    {
        string prompt = string.Join("\n", Enumerable.Repeat("x", 35)) + "\nKeep this message intact.";
        // Reproduce ChatModel's optimistic session title on first send.
        string title = prompt.Length > 60 ? prompt[..60] : prompt;
        Assert.Contains('\n', title);
        string display = ChatLabelText.SingleLine(title);
        Assert.DoesNotContain('\n', display);
        Assert.Equal(string.Join(" ", Enumerable.Repeat("x", 30)), display);
        Assert.Contains("\nKeep this message intact.", prompt);
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData(" \r\n\t ", "")]
    [InlineData("First\r\nsecond\tthird", "First second third")]
    [InlineData("First\u2028second\u2029third\u0085fourth", "First second third fourth")]
    [InlineData(" a\0b ", "a b")]
    [InlineData("Already readable", "Already readable")]
    public void SavedTitlesAndLockedSetupLabelsStayOnOneLine(string? value, string expected) =>
        Assert.Equal(expected, ChatLabelText.SingleLine(value));

    [Fact]
    public void CompactLabelsNormalizeTextButMessageBodiesDoNot()
    {
        var doc = XDocument.Load(Path.Combine(Root(), "windows", "Views", "Pages", "ChatPage.xaml"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        foreach (string property in new[] { "ActiveSessionTitle", "ActiveSessionGroup", "DisplayedTaskInstructionHeading", "DisplayedProjectGroupName" })
        {
            var label = doc.Descendants().Single(e => ((string?)e.Attribute("Text"))?.StartsWith("{Binding " + property + ",", StringComparison.Ordinal) == true);
            Assert.Contains("Converter={StaticResource ChatLabel}", (string?)label.Attribute("Text"));
        }
        var title = doc.Descendants().Single(e => (string?)e.Attribute("ToolTip") == "{Binding ActiveSessionTitle}");
        Assert.Equal("24", (string?)title.Attribute("MaxHeight"));
        Assert.Equal("NoWrap", (string?)title.Attribute("TextWrapping"));
        var sidebar = doc.Descendants().Single(e => (string?)e.Attribute(x + "Key") == "SessionRowTemplate");
        Assert.Contains(sidebar.Descendants(), e => (string?)e.Attribute("Text") == "{Binding Title, Converter={StaticResource ChatLabel}}");
        var message = doc.Descendants().Single(e => (string?)e.Attribute(x + "Key") == "UserMessageTemplate");
        Assert.Contains(message.Descendants().Attributes(), a => a.Name.LocalName == "Markdown.Source" && a.Value == "{Binding Text}");
        Assert.DoesNotContain(message.Descendants().Attributes(), a => a.Value.Contains("Converter={StaticResource ChatLabel}"));
    }
}
