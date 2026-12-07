using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Xml.Linq;
using OmniKey.Windows.Diffs;
using Xunit;
namespace OmniKey.Windows.Tests;
public sealed class DiffPanelTests
{
    private static string Root([CallerFilePath] string here = "") => Path.GetDirectoryName(here)!;
    private static LiveTurnDiff Live(LiveDiffState state) => new("turn", 1, state,
        state is LiveDiffState.Ready or LiveDiffState.Completed ? new[] { new GitDiffRepositoryPatch { patch = "diff --git a/a b/a\n@@ -0,0 +1 @@\n+new\n" } } : Array.Empty<GitDiffRepositoryPatch>(), Array.Empty<TurnRootCoverage>());
    [Theory]
    [InlineData(0)] [InlineData(2)] [InlineData(5)] [InlineData(6)]
    public void SelectionRetainsLiveState(int value)
    {
        var state = (LiveDiffState)value;
        var selection = DiffPanelSelection.Choose("s", new[] { ((SavedSessionDiff?)null, (LiveTurnDiff?)Live(state)) });
        Assert.NotNull(selection); Assert.Equal(state, selection!.Live!.State); Assert.False(selection.UseSaved);
    }
    [Fact]
    public void CoverageDoesNotPreventOpeningValidSavedSnapshots()
    {
        var saved = new SavedSessionDiff { id = "sdiff_test", repository_count = 1, coverage = new() { new() { status = "unavailable" } } };

        var selection = DiffPanelSelection.Choose("s", new[] { ((SavedSessionDiff?)null,(LiveTurnDiff?)Live(LiveDiffState.Completed)), (saved,(LiveTurnDiff?)null) })!;
        Assert.True(selection.UseSaved); Assert.True(selection.HasPatch);
        saved.recovery_incomplete = true;
        Assert.False(selection.UseSaved);
        saved.recovery_incomplete = false;
        saved.coverage = new() { new() { status = "complete" } };
        Assert.True(selection.UseSaved);
        Assert.Null(DiffPanelSelection.Choose(null, Array.Empty<(SavedSessionDiff?,LiveTurnDiff?)>()));
    }
    [Fact]
    public void CoverageMatchesBackendCamelCaseContract()
    {
        string json = JsonSerializer.Serialize(new TurnRootCoverage { suggested_fix = "Retry" }, AgentRunner.JsonOptions);
        Assert.Contains("\"suggestedFix\":\"Retry\"", json); Assert.DoesNotContain("suggested_fix", json);
    }
    [Fact]
    public void PanelLivesRightOfChatAndDoesNotLaunchWindow()
    {
        var doc = XDocument.Load(Path.Combine(Root(), "..", "windows", "Views", "Pages", "ChatPage.xaml"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var panel = doc.Descendants().Single(e => (string?)e.Attribute(x + "Name") == "DiffHost");
        Assert.Equal("ContentControl", panel.Name.LocalName);
        Assert.Equal("Collapsed", (string?)panel.Attribute("Visibility"));
        Assert.Empty(panel.Elements());
        Assert.DoesNotContain(doc.Descendants(), e => e.Name.LocalName == "ChatDiffPanel");
        Assert.Equal("3", (string?)panel.Attribute("Grid.Column"));
        Assert.Contains(doc.Descendants(), e => (string?)e.Attribute("Click") == "OnOpenChanges");
    }
}
