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
        Assert.Contains("SessionRows.Add(new SessionShowMoreRow(key",vm);
        Assert.Contains("_sessionsVisibleByGroup[key]",vm);
        Assert.DoesNotContain("_visibleSessionCount",vm);
    }
    [Fact]
    public void ProgressComesFromBackendInsteadOfLocalStatusSentences()
    {
        string runner=File.ReadAllText(Path.Combine(Root(),"windows","ChatSessionRunner.cs"));
        Assert.DoesNotContain("The latest command completed successfully.",runner);
        Assert.DoesNotContain("The latest command failed.",runner);
        Assert.Contains("if (action.Display is { } displayText)", runner);
        string vm=File.ReadAllText(Path.Combine(Root(),"windows","ViewModels","ChatViewModel.cs"));
        Assert.Contains("_contentBlocks.SequenceEqual(ids)",vm);
        Assert.Contains("Select(b => (b.Id, b.Text))",vm);
    }
}
