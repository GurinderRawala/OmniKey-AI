using System;
namespace OmniKey.Windows.ViewModels;
internal static class SidebarSessionPagination
{
    internal const int PageSize = 10;
    internal static int NextCount(int total, int visible) => (int)Math.Min(Math.Max(total, 0), (long)Math.Max(PageSize, visible) + PageSize);
}
