using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Xunit;
namespace OmniKey.Windows.Tests;
public sealed class AppearanceCorrectionTests
{
    private static string Root([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "..");
    [Fact]
    public void RestoresPreviousColorsWithoutReintroducingBlueGlass()
    {
        var theme=XDocument.Load(Path.Combine(Root(),"windows","Themes","NordTheme.xaml"));
        XNamespace x="http://schemas.microsoft.com/winfx/2006/xaml";
        string Color(string key)=>theme.Descendants().Single(e=>(string?)e.Attribute(x+"Key")==key).Value;
        Assert.Equal("#FF1C1C1E",Color("Nord.WindowBackgroundTop.Dark"));
        Assert.Equal("#FF262628",Color("Nord.WindowBackgroundBottom.Dark"));
        Assert.Equal("#F72C2C2E",Color("Nord.PanelBackground.Dark"));
        Assert.Equal("#FFDCDCE0",Color("Nord.PrimaryText.Dark"));
        Assert.Equal("#FAFFFFFF",Color("Nord.PanelBackground.Light"));
        string manager=File.ReadAllText(Path.Combine(Root(),"windows","AppTheme.cs"));
        Assert.DoesNotContain("color.A = 232",manager);
    }
    [Fact]
    public void BrandingAndUpdatesFollowRequestedPlacementAndGeometry()
    {
        var shell=XDocument.Load(Path.Combine(Root(),"windows","Views","MainWindow.xaml"));
        Assert.DoesNotContain(shell.Descendants(),e=>e.Name.LocalName=="OmniAgentBrand");
        var sidebarIcon=shell.Descendants().Single(e=>e.Name.LocalName=="ImageIcon" && (string?)e.Attribute("Source")=="pack://application:,,,/OmniKey.Windows;component/app.ico");
        Assert.Contains(sidebarIcon.Ancestors(),e=>e.Name.LocalName=="TitleBar.Icon");
        Assert.DoesNotContain(shell.Descendants(),e=>e.Name.LocalName=="NavigationView.PaneHeader");
        Assert.Contains(shell.Descendants(),e=>(string?)e.Attribute("Symbol")=="ArrowSync24");
        Assert.Contains(shell.Descendants(),e=>(string?)e.Attribute("IsIndeterminate")=="{Binding Updates.IsBusy, Mode=OneWay}");
        var brand=XDocument.Load(Path.Combine(Root(),"windows","Controls","OmniAgentBrand.xaml"));
        Assert.Contains(brand.Descendants(),e=>(string?)e.Attribute("Text")=="Omni Agent");
        Assert.Contains(brand.Descendants(),e=>e.Name.LocalName=="Viewbox" && (string?)e.Attribute("Width")=="16");
        Assert.Equal("16", (string?)sidebarIcon.Attribute("Width"));

        var updates=XDocument.Load(Path.Combine(Root(),"windows","Views","Pages","UpdatesPage.xaml"));
        Assert.Equal(2,updates.Descendants().Count(e=>e.Name.LocalName=="Border" && (string?)e.Attribute("CornerRadius")=="20"));
    }
}
