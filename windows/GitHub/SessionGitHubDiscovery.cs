using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace OmniKey.Windows.GitHub
{
    internal sealed record SessionPullRequest(int Number, string Title, string Url, string? SourceBranch);
    internal sealed record SessionGitHubInfo(string Root, string Repository, string Branch, IReadOnlyList<SessionPullRequest> PullRequests);

    internal static class SessionGitHubDiscovery
    {
        internal static string? RepositoryFromRemote(string remote)
        {
            string value = remote.Trim();
            if (value.StartsWith("git@github.com:", StringComparison.OrdinalIgnoreCase)) value = "https://github.com/" + value[15..];
            if (!Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) || !uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)) return null;
            string path = uri.AbsolutePath.Trim('/');
            if (path.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) path = path[..^4];
            return Regex.IsMatch(path, @"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$") ? path : null;
        }

        internal static SessionGitHubInfo? Discover(IEnumerable<ChatMessage> messages)
        {
            string[] text = messages.SelectMany(m => new[] { m.Text }.Concat(m.Blocks.Select(b => b.Text))).ToArray();
            string? path = text.SelectMany(AbsolutePaths).FirstOrDefault(Directory.Exists);
            if (path is null) return null;
            string root = Git(path, "rev-parse", "--show-toplevel");
            if (!Directory.Exists(root)) return null;
            string repository = RepositoryFromRemote(Git(root, "remote", "get-url", "origin")) ?? "";
            if (repository.Length == 0) return null;
            string branch = Git(root, "branch", "--show-current");
            var pulls = new List<SessionPullRequest>();
            var regex = new Regex($@"https://github\.com/{Regex.Escape(repository)}/pull/(\d+)(?!\d)", RegexOptions.IgnoreCase);
            foreach (Match match in text.SelectMany(x => regex.Matches(x).Cast<Match>()).GroupBy(x => x.Groups[1].Value).Select(x => x.First()))
            {
                int number = int.Parse(match.Groups[1].Value);
                pulls.Add(new(number, $"Pull request #{number}", $"https://github.com/{repository}/pull/{number}", null));
            }
            return new(root, repository, branch, pulls);
        }

        private static IEnumerable<string> AbsolutePaths(string text)
        {
            foreach (Match match in Regex.Matches(text, "(?:[A-Za-z]:\\\\|/)[^\\r\\n\\\"'`<>]+"))
                yield return match.Value.TrimEnd('.', ',', ')', ']', '}');
        }

        private static string Git(string cwd, params string[] args)
        {
            try
            {
                var start = new ProcessStartInfo("git") { WorkingDirectory = cwd, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
                foreach (string arg in args) start.ArgumentList.Add(arg);
                using var process = Process.Start(start); if (process is null) return "";
                string output = process.StandardOutput.ReadToEnd();
                if (!process.WaitForExit(2000) || process.ExitCode != 0) return "";
                return output.Trim();
            }
            catch { return ""; }
        }
    }
}
