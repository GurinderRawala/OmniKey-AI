using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Xunit;
namespace OmniKey.Windows.Tests;
public sealed class CompactChatTests
{
    private static string Root([CallerFilePath] string path="")=>Path.Combine(Path.GetDirectoryName(path)!,"..");
    [Fact]
    public void PaginationUsesSmallTextActionsAndHasLessForGroupsAndTools()
    {
        var page=XDocument.Load(Path.Combine(Root(),"windows","Views","Pages","ChatPage.xaml"));
        foreach(string command in new[]{"ShowMoreCommand","ShowLessCommand","ShowMoreToolsCommand","ShowLessToolsCommand","ShowMoreProgressCommand","ShowLessProgressCommand"})
        {
            var button=page.Descendants().Single(e=>(string?)e.Attribute("Command")=="{Binding "+command+"}");
            Assert.Equal("{StaticResource OK.TextActionStyle}",(string?)button.Attribute("Style"));
            Assert.NotNull(button.Attribute("AutomationProperties.Name"));
        }
        string vm=File.ReadAllText(Path.Combine(Root(),"windows","ViewModels","ChatViewModel.cs"));
        Assert.Contains("_sessionsVisibleByGroup[key] = SidebarSessionPagination.PageSize",vm);
        Assert.Contains("ShowLessTools() => VisibleToolCount = ToolActivityPagination.PageSize",vm);
    }
    [Fact]
    public void HeartbeatTracksTurnHonorsAnimationsAndReleasesSpace()
    {
        var page=XDocument.Load(Path.Combine(Root(),"windows","Views","Pages","ChatPage.xaml"));
        XNamespace x="http://schemas.microsoft.com/winfx/2006/xaml";
        var pulse=page.Descendants().Single(e=>(string?)e.Attribute(x+"Name")=="ToolRunningPulse");
        Assert.Equal("Path", pulse.Name.LocalName);
        Assert.Equal("1", (string?)pulse.Attribute("Grid.Column"));
        Assert.Equal("Top", (string?)pulse.Attribute("VerticalAlignment"));
        Assert.Contains(pulse.Descendants(),e=>(string?)e.Attribute("Binding")=="{Binding IsTurnInProgress}");
        Assert.Contains(pulse.Descendants(),e=>(string?)e.Attribute("Property")=="Visibility"&&(string?)e.Attribute("Value")=="Collapsed");
        Assert.Contains(pulse.Descendants(),e=>e.Name.LocalName=="RemoveStoryboard");
        Assert.Contains(pulse.Descendants(),e=>((string?)e.Attribute("Binding"))?.Contains("SystemParameters.ClientAreaAnimation")==true);
        Assert.Contains(pulse.Descendants(),e=>((string?)e.Attribute("Binding"))?.Contains("IsVisible")==true);
    }
}
