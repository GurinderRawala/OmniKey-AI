using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using OmniKey.Windows.Diffs;
using Xunit;
namespace OmniKey.Windows.Tests;
public sealed class ChatFiveFixTests
{
    private static string Root([CallerFilePath] string here="")=>Path.Combine(Path.GetDirectoryName(here)!,"..");
    private static XDocument Page(string name)=>XDocument.Load(Path.Combine(Root(),"windows","Views","Pages",name));
    [Fact]
    public void AllFilesToggleChangesOpenNotFiltering()
    {
        Assert.Contains("file.open = true",DiffViewerScript.SetAllFilesExpanded(true));
        Assert.Contains("file.open = false",DiffViewerScript.SetAllFilesExpanded(false));
        Assert.DoesNotContain("hidden",DiffViewerScript.SetAllFilesExpanded(false));
        var doc=XDocument.Load(Path.Combine(Root(),"windows","Controls","ChatDiffPanel.xaml"));
        var button=doc.Descendants().Single(e=>(string?)e.Attribute("Click")=="ToggleAllFilesClicked");
        Assert.Equal("Expand all files",(string?)button.Attribute("AutomationProperties.Name"));
    }
    [Fact]
    public void PromptFieldsBlendWithParentCards()
    {
        foreach(var name in new[]{"SkillsPage.xaml","TaskInstructionsPage.xaml","ScheduledJobsPage.xaml","MCPServersPage.xaml"})
            Assert.All(Page(name).Descendants().Where(e=>e.Name.LocalName=="MarkdownInput"),e=>
            {
                if ((string?)e.Attribute("Style") == "{StaticResource OK.TaskInstructionsEditorStyle}")
                {
                    XNamespace x="http://schemas.microsoft.com/winfx/2006/xaml";
                    var app=XDocument.Load(Path.Combine(Root(),"windows","App.xaml"));
                    var style=app.Descendants().Single(item=>(string?)item.Attribute(x+"Key")=="OK.TaskInstructionsEditorStyle");
                    Assert.Contains(style.Elements(),item=>(string?)item.Attribute("Property")=="Background"&&(string?)item.Attribute("Value")=="Transparent");
                }
                else Assert.Equal("Transparent",(string?)e.Attribute("Background"));
            });
    }
    [Fact]
    public void BrowserLabelsUseThemeForegroundAndPrRowsHaveAccessibleNavigation()
    {
        var settings=Page("SettingsPage.xaml");
        foreach(var name in new[]{"Access method","Browser","Debug profile name"})
        {
            var label=settings.Descendants().Single(e=>e.Name.LocalName=="TextBlock"&&(string?)e.Attribute("Text")==name);
            Assert.Equal("{DynamicResource Nord.PrimaryTextBrush}",(string?)label.Attribute("Foreground"));
        }
        var chat=Page("ChatPage.xaml");
        Assert.Contains(chat.Descendants(),e=>(string?)e.Attribute("Style")=="{StaticResource Chat.GitHubButtonStyle}");
        Assert.Contains(chat.Descendants(),e=>(string?)e.Attribute("Text")=="{Binding Number, StringFormat=PR #{0}}");
        Assert.Contains(chat.Descendants(),e=>(string?)e.Attribute("CommandParameter")=="{Binding Url}"&&e.Attribute("AutomationProperties.Name")!=null);
    }
}
