using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace OmniKey.Windows.Diffs;

internal static class WorkspaceEvidence
{
    // Only literal client-local paths. Never expand variables or scan HOME/cwd.
    internal static bool IsSafeDirectory(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 4096 || value.Any(char.IsControl)) return false;
        if (value.StartsWith("\\\\", StringComparison.Ordinal) || value.StartsWith("//", StringComparison.Ordinal)) return false;
        if (!Path.IsPathFullyQualified(value)) return false;
        string normalized = value.Replace('\\', '/').TrimEnd('/');
        if (normalized.Split('/').Any(part => part is "." or "..")) return false;
        string full = Path.GetFullPath(value);
        if (string.Equals(full.TrimEnd('\\', '/'), Path.GetPathRoot(full)?.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)) return false;
        if (string.Equals(full.TrimEnd('\\', '/'), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)) return false;
        return Directory.Exists(full);
    }

    public static IEnumerable<string> AbsolutePaths(string text)
    {
        text = Regex.Replace(text ?? "", @"https?://\S+", "", RegexOptions.IgnoreCase);
        foreach (Match match in Regex.Matches(text, "(?:[A-Za-z]:[\\\\/]|/)[^\\r\\n\\\"'`<>]+"))
        {
            string candidate = match.Value.Trim();
            // Prefer the intact existing path, including spaces and parentheses.
            if (IsSafeDirectory(candidate)) { yield return candidate; continue; }
            candidate = candidate.TrimEnd('.', ',', ';', ')', ']', '}');
            if (IsSafeDirectory(candidate)) { yield return candidate; continue; }
            for (int end = candidate.LastIndexOf(' '); end > 0; end = candidate.LastIndexOf(' ', end - 1))
            {
                string prefix = candidate[..end];
                if (!IsSafeDirectory(prefix)) continue;
                yield return prefix;
                break;
            }
        }
    }

    internal static IEnumerable<string> BeforeShell(string script, string? workingDirectory, IEnumerable<string>? candidates)
    {
        var roots = new List<string>();
        if (IsSafeDirectory(workingDirectory)) roots.Add(workingDirectory!);
        if (candidates is not null) roots.AddRange(candidates.Take(8).Where(IsSafeDirectory));
        var match = Regex.Match(script, "\\A(?:[ \\t]*(?:#[^\\r\\n]*)?\\r?\\n)*[ \\t]*(?:Set-Location|cd|chdir|sl)[ \\t]+(?:(?:-LiteralPath|-Path)[ \\t]+)?(?:'(?<path>[^'\\r\\n]+)'|\"(?<path>[^\"\\r\\n]+)\"|(?<path>[^\\s;|&]+))[ \\t]*(?:;|\\r?\\n|$)", RegexOptions.IgnoreCase);
        if (match.Success)
        {
            string path = match.Groups["path"].Value;
            if (path.IndexOfAny(new[] { '$', '`', '*', '?' }) < 0 && IsSafeDirectory(path)) roots.Add(path);
        }
        return roots.Distinct(StringComparer.OrdinalIgnoreCase).Take(8);
    }

    internal static string InWorkingDirectory(string script, string? workingDirectory)
    {
        if (string.IsNullOrWhiteSpace(workingDirectory)) return script;
        if (!IsSafeDirectory(workingDirectory)) throw new InvalidOperationException("The requested working directory is not a valid local project folder.");
        // Parse the original script independently so using/param remain legal.
        return "Set-Location -LiteralPath '" + workingDirectory.Replace("'", "''") + "' -ErrorAction Stop\n& ([scriptblock]::Create('" + script.Replace("'", "''") + "'))";
    }
}
