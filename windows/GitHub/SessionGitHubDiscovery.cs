using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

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

        internal static string EvidenceKey(IEnumerable<ChatMessage> messages)
        {
            string[] text = messages.SelectMany(m => new[] { m.Text }.Concat(m.Blocks.Select(b => b.Text))).ToArray();
            var evidence = text.SelectMany(AbsolutePaths)
                .Concat(text.SelectMany(value => Regex.Matches(value, @"https://github\.com/[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+/pull/\d+")
                    .Cast<Match>().Select(match => match.Value)))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(value => value, StringComparer.OrdinalIgnoreCase);
            return string.Join("\n", evidence);
        }

        internal static string[] SnapshotText(IEnumerable<ChatMessage> messages) =>
            messages.SelectMany(m => new[] { m.Text }.Concat(m.Blocks.Select(b => b.Text))).ToArray();

        internal static Task<SessionGitHubInfo?> DiscoverAsync(IEnumerable<ChatMessage> messages, CancellationToken token = default) =>
            DiscoverAsync(SnapshotText(messages), token);

        internal static async Task<SessionGitHubInfo?> DiscoverAsync(string[] text, CancellationToken token = default)
        {
            string root = "", repository = "";
            foreach (string path in text.SelectMany(AbsolutePaths).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                token.ThrowIfCancellationRequested();
                if (!Directory.Exists(path)) continue;
                root = await GitAsync(path, token, "rev-parse", "--show-toplevel");
                if (!Directory.Exists(root)) continue;
                repository = RepositoryFromRemote(await GitAsync(root, token, "remote", "get-url", "origin")) ?? "";
                if (repository.Length > 0) break;
            }
            if (repository.Length == 0) return null;
            string branch = await GitAsync(root, token, "branch", "--show-current");
            var pulls = new List<SessionPullRequest>();
            var regex = new Regex($@"https://github\.com/{Regex.Escape(repository)}/pull/(\d+)(?!\d)", RegexOptions.IgnoreCase);
            foreach (Match match in text.SelectMany(x => regex.Matches(x).Cast<Match>()).GroupBy(x => x.Groups[1].Value).Select(x => x.First()))
            {
                if (!int.TryParse(match.Groups[1].Value, out int number) || number <= 0) continue;
                pulls.Add(new(number, $"Pull request #{number}", $"https://github.com/{repository}/pull/{number}", null));
            }
            return new(root, repository, branch, pulls);
        }

        private static IEnumerable<string> AbsolutePaths(string text)
        {
            foreach (Match match in Regex.Matches(text, "(?:[A-Za-z]:\\\\|/)[^\\r\\n\\\"'`<>]+"))
            {
                yield return match.Value;
                string candidate = match.Value.TrimEnd('.', ',', ')', ']', '}');
                yield return candidate;
                // A quoted path can contain spaces; unquoted shell evidence may
                // instead have trailing prose. Prefer the full path, then prefixes.
                for (int end = candidate.LastIndexOf(' '); end > 0; end = candidate.LastIndexOf(' ', end - 1))
                {
                    yield return candidate[..end];
                    yield return candidate[..end].TrimEnd('.', ',', ')', ']', '}');
                }
            }
        }

        private static async Task<string> GitAsync(string cwd, CancellationToken token, params string[] args)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(2));
                // Git is a background probe, not an interactive console.
                var start = new ProcessStartInfo("git")
                {
                    WorkingDirectory = cwd,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                foreach (string arg in args) start.ArgumentList.Add(arg);
                using var process = Process.Start(start); if (process is null) return "";
                Task<string> stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
                Task<string> stderr = process.StandardError.ReadToEndAsync(timeout.Token);
                try
                {
                    await process.WaitForExitAsync(timeout.Token);
                    string output = await stdout; _ = await stderr;
                    return process.ExitCode == 0 && output.Length <= 4096 ? output.Trim() : "";
                }
                catch
                {
                    try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
                    try { await process.WaitForExitAsync(CancellationToken.None); } catch { }
                    return "";
                }
            }
            catch { return ""; }
        }

    }
}
