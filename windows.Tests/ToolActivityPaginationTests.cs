using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using OmniKey.Windows.ViewModels;
using Xunit;

namespace OmniKey.Windows.Tests;
public sealed class ToolActivityPaginationTests
{
    private static string Root([CallerFilePath] string here = "") => Path.GetDirectoryName(here)!;
    [Theory]
    [InlineData(0, 10, 0)]
    [InlineData(9, 10, 0)]
    [InlineData(10, 10, 0)]
    [InlineData(11, 10, 1)]
    [InlineData(25, 10, 15)]
    [InlineData(25, 20, 5)]
    [InlineData(25, 30, 0)]
    public void ShowsNewestPageInChronologicalOrder(int total, int visible, int start) =>
        Assert.Equal(start, ToolActivityPagination.StartIndex(total, visible));

    [Fact]
    public void MoreRevealsFiveEarlierItemsWithoutOverflow()
    {
        Assert.Equal(5, ToolActivityPagination.PageSize);
        Assert.Equal(10, ToolActivityPagination.NextCount(25, 5));
        Assert.Equal(15, ToolActivityPagination.NextCount(25, 10));
        Assert.Equal(25, ToolActivityPagination.NextCount(25, 20));
        Assert.Equal(int.MaxValue, ToolActivityPagination.NextCount(int.MaxValue, int.MaxValue));
    }

    [Fact]
    public void ToolTitleAndSummaryUseSeparateRowsAndMorePrecedesList()
    {
        var doc = XDocument.Load(Path.Combine(Root(), "..", "windows", "Views", "Pages", "ChatPage.xaml"));
        var title = doc.Descendants().Single(e => (string?)e.Attribute("Text") == "{Binding ToolStatusLabel}");
        var rows = title.Parent!.Elements().Single(e => e.Name.LocalName == "Grid.RowDefinitions");
        Assert.Equal(2, rows.Elements().Count());
        var more = doc.Descendants().Single(e => (string?)e.Attribute("Command") == "{Binding ShowMoreToolsCommand}");
        Assert.Contains(more.Parent!.ElementsAfterSelf(), e => (string?)e.Attribute("ItemsSource") == "{Binding VisibleToolActivities}");
    }
}
