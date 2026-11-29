using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace OmniKey.Windows.Diffs;
internal static class WorkspaceEvidence
{
    public static IEnumerable<string> AbsolutePaths(string text)
    {
        foreach (Match match in Regex.Matches(text ?? "", "(?:[A-Za-z]:\\\\|/)[^\\r\\n\\\"'`<>]+"))
            yield return match.Value.TrimEnd('.', ',', ')', ']', '}');
    }
}
