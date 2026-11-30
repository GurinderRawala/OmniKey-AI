using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Xunit;
namespace OmniKey.Windows.Tests;
public sealed class ExplicitDiffEditorTests
{
    private static string Root([CallerFilePath] string here="")=>Path.Combine(Path.GetDirectoryName(here)!,"..");
    [Fact]
    public void SharedEditorKeepsTaskInstructionsBehavior()
    {
        XNamespace x="http://schemas.microsoft.com/winfx/2006/xaml";
        var app=XDocument.Load(Path.Combine(Root(),"windows","App.xaml"));
        var style=app.Descendants().Single(e=>(string?)e.Attribute(x+"Key")=="OK.TaskInstructionsEditorStyle");
        foreach(var pair in new[]{("AcceptsTab","True"),("FontSize","13"),("Background","Transparent"),("BorderThickness","0")})
            Assert.Contains(style.Elements(),e=>(string?)e.Attribute("Property")==pair.Item1&&(string?)e.Attribute("Value")==pair.Item2);
        var skills=XDocument.Load(Path.Combine(Root(),"windows","Views","Pages","SkillsPage.xaml"));
        var editor=skills.Descendants().Single(e=>e.Name.LocalName=="MarkdownInput");
        Assert.Equal("{Binding IsDraftEditable}",(string?)editor.Attribute("IsEnabled"));
        Assert.Equal("{Binding EditInstructions, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}",(string?)editor.Attribute("Source"));
        Assert.Equal("280",(string?)editor.Attribute("Height"));
    }

    [Fact]
    public void DiffBrowserIsCreatedOnlyByExplicitClickAndDisposedOnClose()
    {
        string source=File.ReadAllText(Path.Combine(Root(),"windows","Views","Pages","ChatPage.xaml.cs"));
        int open=source.IndexOf("private void OnOpenChanges");
        int refresh=source.IndexOf("private void OnDiffModelChanged");
        string click=source.Substring(open,refresh-open);
        Assert.Contains("new Controls.ChatDiffPanel()",click);
        Assert.Equal(1,source.Split("new Controls.ChatDiffPanel()").Length-1);
        Assert.Contains("DiffHost.Content = null",source);
        Assert.Contains("_diffPanel?.Dispose()",source);
        Assert.Contains("if (_diffMessageId is null) return;",source);
        Assert.Contains("if (_diffSessionId != ChatModel.Shared.ActiveSessionId) { CloseDiffPanel(); return; }",source);
    }

    [Fact]
    public void PromptEditorsUseSameInsetsAndTypography()
    {
        foreach(string file in new[]{"TaskInstructionsPage.xaml","SkillsPage.xaml","ScheduledJobsPage.xaml"})
        {
            var doc=XDocument.Load(Path.Combine(Root(),"windows","Views","Pages",file));
            var editor=doc.Descendants().Single(e=>e.Name.LocalName=="MarkdownInput");
            Assert.Equal("12",(string?)editor.Parent!.Attribute("Padding"));
            Assert.Equal("{StaticResource OK.TaskInstructionsEditorStyle}",(string?)editor.Attribute("Style"));
            Assert.Null(editor.Attribute("AcceptsTab"));
            Assert.Null(editor.Attribute("FontSize"));
        }
    }
    [Fact]
    public void UserCopyActionLivesInsideMessageCard()
    {
        var doc=XDocument.Load(Path.Combine(Root(),"windows","Views","Pages","ChatPage.xaml"));XNamespace x="http://schemas.microsoft.com/winfx/2006/xaml";
        var template=doc.Descendants().Single(e=>(string?)e.Attribute(x+"Key")=="UserMessageTemplate");
        var copy=template.Descendants().Single(e=>(string?)e.Attribute("Command")=="{Binding CopyVisibleTextCommand}");
        var card=Assert.Single(copy.Ancestors(),e=>e.Name.LocalName=="Border");
        Assert.Contains(card.Descendants(),e=>e.Name.LocalName=="FlowDocumentScrollViewer");
        Assert.Equal("1",(string?)copy.Attribute("Grid.Row"));
        Assert.Equal("Copy your message",(string?)copy.Attribute("AutomationProperties.Name"));
    }
}
