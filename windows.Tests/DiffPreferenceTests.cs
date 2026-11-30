using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Xunit;
namespace OmniKey.Windows.Tests;
public sealed class DiffPreferenceTests
{
    private static string Root([CallerFilePath] string here="")=>Path.Combine(Path.GetDirectoryName(here)!,"..");
    [Fact]
    public void AgentAccessHasDiffToggleAndComfortableProfileInput()
    {
        var doc=XDocument.Load(Path.Combine(Root(),"windows","Views","Pages","SettingsPage.xaml"));
        Assert.Contains(doc.Descendants(),e=>(string?)e.Attribute("IsChecked")=="{Binding PendingDiffViewEnabled, Mode=TwoWay}");
        var profile=doc.Descendants().Single(e=>((string?)e.Attribute("Text"))?.Contains("Binding BrowserProfileName")==true);
        Assert.Equal("36",(string?)profile.Attribute("MinHeight"));Assert.Equal("8,6",(string?)profile.Attribute("Padding"));
    }
    [Fact]
    public void PersistedSettingDefaultsOnAndUpdatesOnlyWhenChanged()
    {
        string api=File.ReadAllText(Path.Combine(Root(),"windows","ApiClient.cs"));
        Assert.Contains("public bool DiffViewEnabled { get; set; } = true",api);
        Assert.Contains("body[\"diffViewEnabled\"] = diffViewEnabled.Value",api);
        string vm=File.ReadAllText(Path.Combine(Root(),"windows","ViewModels","SettingsViewModel.cs"));
        Assert.Contains("PendingDiffViewEnabled != loadedDiffViewEnabled",vm);
        Assert.Contains("DiffViewPreference.Apply(settings.DiffViewEnabled)",vm);
    }
    [Fact]
    public void DiffRequiresExplicitSelectionEvenWhenEnabled()
    {
        string page=File.ReadAllText(Path.Combine(Root(),"windows","Views","Pages","ChatPage.xaml.cs"));
        Assert.Contains("if (!Diffs.DiffViewPreference.Enabled) { CloseDiffPanel(); return; }",page);
        Assert.Contains("if (_diffMessageId is null) return;",page);
        Assert.DoesNotContain("_diffMessageId = latest.Source.Id",page);
        Assert.Contains("_diffMessageId = message.Source.Id",page);
        var xaml=XDocument.Load(Path.Combine(Root(),"windows","Views","Pages","ChatPage.xaml"));
        var cards=xaml.Descendants().Single(e=>(string?)e.Attribute("ItemsSource")=="{Binding ChangeBlocks}");
        Assert.Contains("IsDiffViewEnabled",(string?)cards.Attribute("Visibility"));
    }
}
