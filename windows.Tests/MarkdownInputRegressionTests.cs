using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Xunit;

namespace OmniKey.Windows.Tests;

public sealed class MarkdownInputRegressionTests
{
    private static string Root([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "..");

    [Fact]
    public void FormattingCommitsWithoutPerKeystrokeOrCaretRedraws()
    {
        string source = File.ReadAllText(Path.Combine(Root(), "windows", "Controls", "MarkdownInput.cs"));
        Assert.Contains("TimeSpan.FromMilliseconds(180)", source);
        Assert.Contains("TextSegmentCollection<Range>", source);
        Assert.Contains("if (_renderedSource == _editor.Text) return;", source);
        Assert.Contains("if (_formatPending && IsLoaded && !_isComposing)", source);
        Assert.Contains("AddPreviewTextInputStartHandler", source);
        Assert.DoesNotContain("Caret.PositionChanged", source);
        Assert.DoesNotContain("SelectionChanged", source);
        Assert.DoesNotContain("ElementGenerators.Add", source);
    }

    [Theory]
    [InlineData("ChatPage.xaml", "InputText")]
    [InlineData("SkillsPage.xaml", "EditInstructions")]
    [InlineData("TaskInstructionsPage.xaml", "Instructions")]
    [InlineData("ScheduledJobsPage.xaml", "EditorPrompt")]
    [InlineData("MCPServersPage.xaml", "EditArgs")]
    [InlineData("MCPServersPage.xaml", "EditHeaders")]
    public void AllInputsBindTheRawDraftWithoutPreviewControls(string page, string property)
    {
        var doc = XDocument.Load(Path.Combine(Root(), "windows", "Views", "Pages", page));
        Assert.Single(doc.Descendants(), e => e.Name.LocalName == "MarkdownInput" &&
            (string?)e.Attribute("Source") == "{Binding " + property + ", Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}");
        Assert.DoesNotContain(doc.Descendants(), e => e.Name.LocalName == "MarkdownPreview");
    }
}
