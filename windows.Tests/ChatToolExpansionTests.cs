using System.IO;
using System.Runtime.CompilerServices;
using Xunit;

namespace OmniKey.Windows.Tests;

public sealed class ChatToolExpansionTests
{
    private static string Source([CallerFilePath] string here = "") => File.ReadAllText(
        Path.Combine(Path.GetDirectoryName(here)!, "..", "windows", "ViewModels", "ChatViewModel.cs"));

    [Fact]
    public void ToolDisclosureIsStoredAndRestoredByMessageId()
    {
        string source = Source();
        Assert.Contains("_toolsExpandedByMessage[row.Source.Id] = row.IsToolsExpanded;", source);
        Assert.Contains("_toolsExpandedByMessage.TryGetValue(row.Source.Id, out var toolsExpanded)", source);
        Assert.Contains("row.IsToolsExpanded = toolsExpanded;", source);
        Assert.Contains("e.PropertyName == nameof(ChatMessageRow.IsToolsExpanded)", source);
    }

    [Fact]
    public void ToolDetailsUseExistingBlockExpansionTrackingAndCleanup()
    {
        string source = Source();
        int detach = source.IndexOf("private void DetachRow(");
        int attach = source.IndexOf("private void AttachExpansionTracking(");
        int block = source.IndexOf("private void AttachBlockTracking(");
        Assert.Contains("row.ThinkingBlocks.Concat(row.ToolActivities)", source[detach..attach]);
        Assert.Contains("block.PropertyChanged -= OnBlockPropertyChanged", source[detach..attach]);
        Assert.Contains("row.ThinkingBlocks.Concat(row.ToolActivities)", source[attach..block]);
        Assert.Contains("AttachBlockTracking(block)", source[attach..block]);
    }
}
