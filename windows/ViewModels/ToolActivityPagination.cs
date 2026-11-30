using System;
namespace OmniKey.Windows.ViewModels;

internal static class ToolActivityPagination
{
    internal const int PageSize = 10;
    internal static int StartIndex(int total, int visible) => Math.Max(0, total - Math.Max(PageSize, visible));
    internal static int NextCount(int total, int visible) => (int)Math.Min(Math.Max(0, total), (long)Math.Max(PageSize, visible) + PageSize);
}
