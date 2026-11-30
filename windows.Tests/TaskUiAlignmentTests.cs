using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Xunit;
namespace OmniKey.Windows.Tests;
public sealed class TaskUiAlignmentTests
{
    private static string Root([CallerFilePath] string here="")=>Path.Combine(Path.GetDirectoryName(here)!,"..");
    [Fact]
    public void ToolHeaderStretchesAndIncludesCommandWithoutLargerText()
    {
        var page=XDocument.Load(Path.Combine(Root(),"windows","Views","Pages","ChatPage.xaml"));
        XNamespace x="http://schemas.microsoft.com/winfx/2006/xaml";
        var disclosure=page.Descendants().Single(e=>(string?)e.Attribute(x+"Name")=="ToolsDisclosure");
        Assert.Equal("Stretch",(string?)disclosure.Attribute("HorizontalAlignment"));
        var command=disclosure.Descendants().Single(e=>(string?)e.Attribute("Text")=="{Binding ToolDisclosureCommand}");
        Assert.Equal("11",(string?)command.Attribute("FontSize"));
        var app=XDocument.Load(Path.Combine(Root(),"windows","App.xaml"));
        var toggle=app.Descendants().Single(e=>(string?)e.Attribute(x+"Name")=="HeaderToggle");
        Assert.Equal("Stretch",(string?)toggle.Attribute("HorizontalAlignment"));
    }
    [Fact]
    public void TaskInstructionsHaveInnerPadding()
    {
        var page=XDocument.Load(Path.Combine(Root(),"windows","Views","Pages","TaskInstructionsPage.xaml"));
        var editor=page.Descendants().Single(e=>e.Name.LocalName=="MarkdownInput");
        Assert.Equal("12",(string?)editor.Parent!.Attribute("Padding"));
    }
}
