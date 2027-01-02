using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using OmniKey.Windows.ViewModels;
using Xunit;
namespace OmniKey.Windows.Tests;
public sealed class ChatLayoutPolishTests
{
    private static string Root([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "..");
    [Theory]
    [InlineData(0,10,0)] [InlineData(7,10,7)] [InlineData(25,10,20)] [InlineData(25,20,25)]
    [InlineData(int.MaxValue,int.MaxValue,int.MaxValue)]
    public void SessionPaginationRevealsTenMore(int total,int current,int expected) => Assert.Equal(expected,SidebarSessionPagination.NextCount(total,current));
    [Fact]
    public void SidebarAppliesLimitToExpandedSessionsAndResetsForFilter()
    {
        string source=File.ReadAllText(Path.Combine(Root(),"windows","ViewModels","ChatViewModel.cs"));
        Assert.Contains("int limit = _sessionsVisibleByGroup.GetValueOrDefault",source);
        Assert.Contains("sessions.Take(limit)",source);
        Assert.Contains("if (collapsed) continue",source);
        Assert.Contains("foreach (var s in page)",source);
        Assert.Contains("_sessionPageFilter != filter",source);
        Assert.Contains("new SessionShowMoreRow",source);
        var doc=XDocument.Load(Path.Combine(Root(),"windows","Views","Pages","ChatPage.xaml"));
        Assert.Contains(doc.Descendants(),e=>(string?)e.Attribute("Command")=="{Binding ShowMoreCommand}");
    }
    [Fact]
    public void SplitterAndDisclosureUseSharedGeometryAndAccessibleControls()
    {
        var doc=XDocument.Load(Path.Combine(Root(),"windows","Views","Pages","ChatPage.xaml"));
        var split=doc.Descendants().Single(e=>e.Name.LocalName=="GridSplitter");
        Assert.Equal("PreviousAndCurrent",(string?)split.Attribute("ResizeBehavior"));
        Assert.Equal("True",(string?)split.Attribute("Focusable"));Assert.NotNull(split.Attribute("AutomationProperties.Name"));
        Assert.Contains(doc.Descendants(),e=>(string?)e.Attribute("Style")=="{StaticResource OK.RoundedDisclosureStyle}");
        Assert.Contains(doc.Descendants(), e => e.Name.LocalName == "Border" && (string?)e.Attribute("CornerRadius") == "6" && ((string?)e.Attribute("Visibility"))?.Contains("IsExpanded") == true);
        var theme=XDocument.Load(Path.Combine(Root(),"windows","Themes","NordTheme.xaml"));
        XNamespace x="http://schemas.microsoft.com/winfx/2006/xaml";
        Assert.Equal("10",theme.Descendants().Single(e=>(string?)e.Attribute(x+"Key")=="Nord.CardRadius").Value);
        Assert.Equal("8",theme.Descendants().Single(e=>(string?)e.Attribute(x+"Key")=="Nord.DisclosureRadius").Value);
    }
}
