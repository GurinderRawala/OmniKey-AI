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
    public void LivePreviewSharesRawSourceWithoutReplacingEditor(string page, string property)
    {
        var doc = XDocument.Load(Path.Combine(Root(), "windows", "Views", "Pages", page));
        var preview = doc.Descendants().Single(e => e.Name.LocalName == "MarkdownPreview");
        Assert.Equal("{Binding " + property + "}", (string?)preview.Attribute("Source"));
        var editor = doc.Descendants().Single(e => e.Name.LocalName == "TextBox" &&
            (string?)e.Attribute("Text") == "{Binding " + property + ", UpdateSourceTrigger=PropertyChanged}");
        Assert.Equal("True", (string?)editor.Attribute("AcceptsReturn"));
        Assert.Null(editor.Attribute("IsReadOnly"));
        Assert.Equal(editor.Parent, preview.Parent);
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
