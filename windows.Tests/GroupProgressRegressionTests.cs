using System.IO;
using System.Runtime.CompilerServices;
using Xunit;
namespace OmniKey.Windows.Tests;
public sealed class GroupProgressRegressionTests
{
    private static string Root([CallerFilePath] string here="")=>Path.Combine(Path.GetDirectoryName(here)!,"..");
    [Fact]
    public void EachGroupGetsItsOwnPageAndFooter()
    {
        string vm=File.ReadAllText(Path.Combine(Root(),"windows","ViewModels","ChatViewModel.cs"));
        Assert.Contains("_sessionsVisibleByGroup.GetValueOrDefault(key, SidebarSessionPagination.PageSize)",vm);
        Assert.Contains("next.Add(ShowMoreRowFor(key, sessions.Count, limit))",vm);
        Assert.Contains("_showMoreRows[key] = row = new SessionShowMoreRow(key)",vm);
        Assert.Contains("_sessionsVisibleByGroup[key]",vm);
        Assert.DoesNotContain("_visibleSessionCount",vm);
    }
    [Fact]
    public void UnchangedSidebarRowsAreNotResetOnEveryModelTick()
    {
        // Clearing SessionRows regenerates every container, which restarts the
        // running-session heartbeat storyboard from zero. ProjectFromModel runs
        // on every streamed block, so the beat never completed.
        string vm=File.ReadAllText(Path.Combine(Root(),"windows","ViewModels","ChatViewModel.cs"));
        Assert.Contains("if (ReferenceEquals(SessionRows[i], next[i])) continue;",vm);
        Assert.Contains("if (unchanged) return;",vm);
        // Reused rows must notify, otherwise in-place updates never reach the UI.
        foreach (string property in new[]{"groupName","isRunning","isActive","hasMore","canShowLess"})
            Assert.Contains("[ObservableProperty] private "+(property=="groupName"?"string "+property+" = \"\"":"bool "+property),vm);
    }
    [Fact]
    public void ProgressComesFromBackendInsteadOfLocalStatusSentences()
    {
        string runner=File.ReadAllText(Path.Combine(Root(),"windows","ChatSessionRunner.cs"));
        Assert.DoesNotContain("The latest command completed successfully.",runner);
        Assert.DoesNotContain("The latest command failed.",runner);
        Assert.Contains("action.Kind == AgentFrameKind.AgentText && action.Display is { } displayText && milestones.Add(displayText)", runner);
        string vm=File.ReadAllText(Path.Combine(Root(),"windows","ViewModels","ChatViewModel.cs"));
        Assert.Contains("_contentBlocks.SequenceEqual(ids)",vm);
        Assert.Contains("Select(b => (b.Id, b.Text))",vm);
    }
}
