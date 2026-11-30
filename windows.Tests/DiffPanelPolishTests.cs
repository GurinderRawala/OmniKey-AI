using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Xml.Linq;
using OmniKey.Windows.Diffs;
using Xunit;
namespace OmniKey.Windows.Tests;
public sealed class DiffPanelPolishTests
{
    private static string Root([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "..");
    [Fact]
    public void ActionsAreIconOnlyNamedAndFilterHasAccessibleLabel()
    {
        var doc = XDocument.Load(Path.Combine(Root(), "windows", "Controls", "ChatDiffPanel.xaml"));
        foreach (string action in new[] { "RetryClicked", "CloseClicked" })
        {
            var button = doc.Descendants().Single(e => (string?)e.Attribute("Click") == action);
            Assert.Null(button.Attribute("Content"));
            Assert.Single(button.Elements(), e => e.Name.LocalName == "SymbolIcon");
            Assert.NotNull(button.Attribute("ToolTip")); Assert.NotNull(button.Attribute("AutomationProperties.Name"));
        }
        Assert.Contains(doc.Descendants(), e => (string?)e.Attribute("AutomationProperties.Name") == "Filter changed files");
        Assert.Contains(doc.Descendants(), e => (string?)e.Attribute("CornerRadius") == "{DynamicResource Nord.CardRadius}");
    }
    [Theory]
    [InlineData("file.cs")]
    [InlineData("\"; window.injected = true; //")]
    [InlineData("C:\\work\\résumé.cs\n</script>")]
    public void FilterTreatsSearchAsJsonData(string query)
    {
        string script = DiffViewerScript.Filter(query);
        Assert.Contains("const query = " + JsonSerializer.Serialize(query) + ";", script);
        Assert.Contains("No matching files", script);
        Assert.Contains("file.hidden", script);
    }
    [Fact]
    public void ScrollingIsInstalledInsideShadowRootOnEveryNavigation()
    {
        Assert.Contains("host.shadowRoot", DiffViewerScript.EnhanceScrolling);
        Assert.Contains("overflow-x:auto", DiffViewerScript.EnhanceScrolling);
        Assert.Contains("tabIndex = 0", DiffViewerScript.EnhanceScrolling);
        string source = File.ReadAllText(Path.Combine(Root(), "windows", "Controls", "ChatDiffPanel.xaml.cs"));
        Assert.Contains("NavigationCompleted +=", source);
        Assert.Contains("DiffViewerScript.EnhanceScrolling", source);
        Assert.Contains("await ApplyFilterAsync()", source);
        Assert.Contains("JsonSerializer.Serialize", File.ReadAllText(Path.Combine(Root(), "windows", "Diffs", "DiffViewerScript.cs")));
    }
    [Fact]
    public void FilterVisibilityOverridesRendererDisplayRulesOnlyForFilteredElements()
    {
        string script = DiffViewerScript.Filter("test.cs");
        Assert.Contains("details.file[hidden],section.repo[hidden],#native-filter-empty[hidden]{display:none!important}", script);
        Assert.Contains("getElementById('native-filter-style')", script);
        Assert.Contains("document.head.appendChild(visibilityStyle)", script);
    }}
