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
    public void PromptEditorsUseSameInsetsAndTypography()
    {
        foreach(string file in new[]{"TaskInstructionsPage.xaml","SkillsPage.xaml","ScheduledJobsPage.xaml"})
        {
            var doc=XDocument.Load(Path.Combine(Root(),"windows","Views","Pages",file));
            var editor=doc.Descendants().Single(e=>e.Name.LocalName=="MarkdownInput");
            Assert.Equal("12",(string?)editor.Parent!.Attribute("Padding"));
            Assert.Equal("13",(string?)editor.Attribute("FontSize"));
            Assert.Equal("Transparent",(string?)editor.Attribute("Background"));
        }
    }
    [Fact]
    public void UserCopyActionLivesInsideMessageCard()
    {
        var doc=XDocument.Load(Path.Combine(Root(),"windows","Views","Pages","ChatPage.xaml"));XNamespace x="http://schemas.microsoft.com/winfx/2006/xaml";
        var template=doc.Descendants().Single(e=>(string?)e.Attribute(x+"Key")=="UserMessageTemplate");
        var copy=template.Descendants().Single(e=>(string?)e.Attribute("Command")=="{Binding CopyVisibleTextCommand}");
        var card=Assert.Single(copy.Ancestors().Where(e=>e.Name.LocalName=="Border"));
        Assert.Contains(card.Descendants(),e=>e.Name.LocalName=="FlowDocumentScrollViewer");
        Assert.Equal("1",(string?)copy.Attribute("Grid.Row"));
        Assert.Equal("Copy your message",(string?)copy.Attribute("AutomationProperties.Name"));
    }
}
