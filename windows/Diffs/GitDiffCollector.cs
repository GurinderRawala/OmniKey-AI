using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace OmniKey.Windows.Diffs
{
    internal sealed class GitDiffCollector
    {
        internal const int MaxRepositories = 8;
        internal const int MaxPatchBytes = 2 * 1024 * 1024;
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(9);
        private sealed record Manifest(Dictionary<string, byte[]> Files, bool Complete, string? Reason = null);
        private readonly SemaphoreSlim _captureGate = new(1, 1);
        private readonly Dictionary<string, GitTurnBaseline> _recordedBaselines = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, GitTurnBaseline> _liveGitBaselines = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Manifest> _filesystemBaselines = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _filesystemRoots = new(StringComparer.OrdinalIgnoreCase);

        public async Task<GitDiffResponse> CollectAsync(GitDiffRequest request, CancellationToken cancellationToken)
        {
            await _captureGate.WaitAsync(cancellationToken);
            try { return await CollectCoreAsync(request, cancellationToken); }
            finally { _captureGate.Release(); }
        }

        private async Task<GitDiffResponse> CollectCoreAsync(GitDiffRequest request, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(request.request_id) || request.candidate_paths.Count > MaxRepositories ||
                request.phase is not (null or "baseline" or "final"))
                return Unavailable(request.request_id, "Invalid diff request.");
            try
            {
                var resolved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var resolutionFailures = new List<TurnRootCoverage>();
                foreach (string candidate in request.candidate_paths.Concat(request.baselines?.Select(x => x.root) ?? Array.Empty<string>()).Concat(request.eligible_commits?.Select(x => x.root) ?? Array.Empty<string>()))
                {
                    try
                    {
                        string? root = await ResolveRootAsync(candidate, cancellationToken);
                        if (root is not null) resolved[root] = candidate;
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException or InvalidOperationException or Win32Exception)
                    {
                        resolutionFailures.Add(Coverage(candidate, "unavailable", "Capture root could not be resolved."));
                    }
                }
                // Capture only roots evidenced by this turn. Linked build/install
                // worktrees are not implicitly authorized capture targets.
                var discoveries = new List<GitDiscoveredWorktree>();
                if (resolved.Count == 0 && request.filesystem != true) return new() { request_id = request.request_id, status = "not_repository" };
                if (request.filesystem == true && request.phase == "baseline")
                    CaptureFilesystemBaselines(request.candidate_paths, cancellationToken);
                if (request.phase == "baseline")
                    return await CaptureBaselinesAsync(request, resolved, discoveries, cancellationToken);
                GitDiffResponse response = await CapturePatchesAsync(request, resolved, discoveries, cancellationToken);
                response.coverage ??= new();
                response.coverage.AddRange(resolutionFailures.Where(f => !response.coverage.Any(c => PathEquals(c.root, f.root))));
                if (request.filesystem == true) AppendFilesystemChanges(request, response, cancellationToken);
                return response;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException or InvalidOperationException or Win32Exception)
            {
                return Unavailable(request.request_id, ex is OperationCanceledException ? "Git snapshot timed out." : "Git snapshot failed.");
            }
        }

        private async Task<GitDiffResponse> CaptureBaselinesAsync(GitDiffRequest request, Dictionary<string, string> roots, List<GitDiscoveredWorktree> discoveries, CancellationToken token)
        {
            var baselines = new List<GitTurnBaseline>();
            foreach (string root in roots.Keys.Concat(request.filesystem == true ? _filesystemRoots.Keys : Array.Empty<string>())
                         .Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxRepositories))
            {
                if (_recordedBaselines.TryGetValue(root, out var recorded)) { baselines.Add(recorded); continue; }
                string head = roots.ContainsKey(root)
                    ? (await GitAsync(root, new[] { "rev-parse", "--verify", "HEAD" }, token, allowFailure: true)).Trim()
                    : "";
                var baseline = new GitTurnBaseline { root = root, head = head.Length == 40 ? head : null, captured_at = DateTimeOffset.UtcNow.ToString("O"), source = request.baseline_source ?? "turn_start" };
                baselines.Add(baseline);
                _recordedBaselines[root] = baseline;
                if (roots.ContainsKey(root)) _liveGitBaselines[root] = baseline;
            }
            return new() { request_id = request.request_id, baselines = baselines, discovered_worktrees = discoveries.Count == 0 ? null : discoveries,
                root_aliases = roots.Where(x => !StringComparer.OrdinalIgnoreCase.Equals(x.Key, Path.GetFullPath(x.Value))).Select(x => new GitRootAlias { root = x.Key, alias = Path.GetFullPath(x.Value) }).ToList() };
        }

        private static async Task<GitDiffResponse> CapturePatchesAsync(GitDiffRequest request, Dictionary<string, string> roots, List<GitDiscoveredWorktree> discoveries, CancellationToken token)
        {
            var response = new GitDiffResponse { request_id = request.request_id, coverage = new() };
            long bytes = 0;
            foreach (var root in roots.Take(MaxRepositories))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var captured = await CaptureRootPatchesAsync(request,
                        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [root.Key] = root.Value }, new(), token);
                    long size = captured.repositories.Sum(item => (long)Encoding.UTF8.GetByteCount(item.patch));
                    if (bytes + size > MaxPatchBytes) throw new InvalidOperationException("Changes exceed snapshot size limit.");
                    bytes += size;
                    response.repositories.AddRange(captured.repositories);
                    response.coverage.Add(Coverage(root.Key, "complete", "Git baseline comparison."));
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException or InvalidOperationException or Win32Exception)
                {
                    response.coverage.Add(Coverage(root.Key, "unavailable", ex is OperationCanceledException
                        ? "Git capture timed out." : "Git capture failed or exceeded a size limit."));
                }
            }
            // Legacy non-filesystem replies cannot express partial coverage safely.
            if (request.phase != "final" && request.filesystem != true && response.coverage.Any(c => c.status != "complete"))
                return Unavailable(request.request_id, "Git capture failed or exceeded a size limit.");
            return response;
        }

        private static async Task<GitDiffResponse> CaptureRootPatchesAsync(GitDiffRequest request, Dictionary<string, string> roots, List<GitDiscoveredWorktree> discoveries, CancellationToken token)
        {
            var patches = new List<GitDiffRepositoryPatch>();
            int bytes = 0;
            foreach (string root in roots.Keys.Take(MaxRepositories))
            {
                GitTurnBaseline? baseline = request.baselines?.FirstOrDefault(x => PathEquals(x.root, root));
                string currentHead = (await GitAsync(root, new[] { "rev-parse", "--verify", "HEAD" }, token, true)).Trim();
                string[] args = baseline is null
                    ? new[] { "diff", "--binary", "--no-ext-diff", currentHead.Length > 0 ? currentHead : EmptyTree, "--", "." }
                    : new[] { "diff", "--binary", "--no-ext-diff", baseline.head ?? EmptyTree, "--", "." };
                string patch = await GitAsync(root, args, token);
                string untracked = await UntrackedPatchAsync(root, token, MaxPatchBytes - bytes - Encoding.UTF8.GetByteCount(patch));
                patch += untracked;
                bytes += Encoding.UTF8.GetByteCount(patch);
                if (bytes > MaxPatchBytes) throw new InvalidOperationException("Changes exceed snapshot size limit.");
                if (baseline is null && patch.Length == 0)
                {
                    foreach (var eligible in (request.eligible_commits ?? new()).Where(item => PathEquals(item.root, root) && item.commit == currentHead).Take(1))
                    {
                        if (!System.Text.RegularExpressions.Regex.IsMatch(eligible.commit, "^[0-9a-fA-F]{40}$")) continue;
                        string commitPatch = await GitAsync(root, new[] { "show", "--format=", "--binary", "--no-ext-diff", eligible.commit, "--", "." }, token);
                        bytes += Encoding.UTF8.GetByteCount(commitPatch);
                        if (bytes > MaxPatchBytes) throw new InvalidOperationException("Changes exceed snapshot size limit.");
                        if (commitPatch.Length > 0) patches.Add(new() { root = root, patch = commitPatch, scope = "commit", commit = eligible.commit });
                    }
                    continue;
                }
                if (patch.Length == 0) continue;
                string head = (await GitAsync(root, new[] { "rev-parse", "--verify", "HEAD" }, token, true)).Trim();
                patches.Add(new() { root = root, patch = patch, scope = baseline is null ? "working_tree" : "turn", baseline_head = baseline?.head,
                    head = head.Length == 40 ? head : null, baseline_captured_at = baseline?.captured_at, baseline_source = baseline?.source });
            }
            return new() { request_id = request.request_id, repositories = patches, discovered_worktrees = discoveries.Count == 0 ? null : discoveries };
        }

        private static async Task<string?> ResolveRootAsync(string candidate, CancellationToken token)
        {
            if (string.IsNullOrWhiteSpace(candidate) || candidate.IndexOf('\0') >= 0 || !Path.IsPathFullyQualified(candidate)) return null;
            string path = File.Exists(candidate) ? Path.GetDirectoryName(candidate)! : candidate;
            string root = (await GitAsync(path, new[] { "rev-parse", "--show-toplevel" }, token, true)).Trim();
            return Path.IsPathFullyQualified(root) && Directory.Exists(root) ? Path.GetFullPath(root) : null;
        }

        private static async Task<string> UntrackedPatchAsync(string root, CancellationToken token, int budget)
        {
            string list = await GitAsync(root, new[] { "ls-files", "--others", "--exclude-standard", "-z" }, token);
            if (list.Length == 0) return "";
            if (budget <= 0) throw new InvalidOperationException("Changes exceed snapshot size limit.");
            var output = new StringBuilder();
            foreach (string relative in list.Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                string full = Path.GetFullPath(Path.Combine(root, relative));
                if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(full)) continue;
                var info = new FileInfo(full);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                if (info.Length > 512 * 1024) throw new InvalidOperationException("An untracked file exceeds the snapshot limit.");
                byte[] data = new byte[info.Length];
                await using (var stream = WorkspaceFileReader.Open(root, full, FileShare.ReadWrite))
                {
                    int offset = 0;
                    while (offset < data.Length)
                    {
                        int read = await stream.ReadAsync(data.AsMemory(offset), token);
                        if (read == 0) break;
                        offset += read;
                    }
                    if (offset != data.Length || stream.ReadByte() != -1) continue;
                }
                if (data.Contains((byte)0)) continue;
                string text = Encoding.UTF8.GetString(data);
                string section = $"diff --git a/{relative} b/{relative}\nnew file mode 100644\n--- /dev/null\n+++ b/{relative}\n" +
                    UnifiedHunk("", text);
                if (Encoding.UTF8.GetByteCount(section) > budget - Encoding.UTF8.GetByteCount(output.ToString())) throw new InvalidOperationException("Changes exceed snapshot size limit.");
                output.Append(section);
            }
            return output.ToString();
        }

        internal void BeginLiveTracking(IEnumerable<string> candidates, CancellationToken token)
        {
            _captureGate.Wait(token);
            try { CaptureFilesystemBaselines(candidates, token); }
            finally { _captureGate.Release(); }
        }

        internal GitDiffResponse CaptureLive(string requestId, CancellationToken token)
        {
            _captureGate.Wait(token);
            try { return CaptureLiveCore(requestId, token); }
            finally { _captureGate.Release(); }
        }

        private GitDiffResponse CaptureLiveCore(string requestId, CancellationToken token)
        {
            var request = new GitDiffRequest { request_id = requestId, phase = "final", baselines = _liveGitBaselines.Values.ToList() };
            var roots = _liveGitBaselines.Keys.Where(Directory.Exists).ToDictionary(root => root, root => root, StringComparer.OrdinalIgnoreCase);
            var response = Task.Run(() => CapturePatchesAsync(request, roots, new(), token), token).GetAwaiter().GetResult();
            response.coverage ??= new();
            foreach (string root in _filesystemRoots.Keys.Concat(_liveGitBaselines.Keys).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxRepositories))
            {
                token.ThrowIfCancellationRequested();
                if (roots.ContainsKey(root)) continue;
                if (!_filesystemBaselines.TryGetValue(root, out var before) || !before.Complete || !Directory.Exists(root))
                {
                    response.coverage ??= new();
                    response.coverage.Add(Coverage(root, "partial", "Starting contents are unavailable."));
                    continue;
                }
                Manifest after = ReadManifest(root, token);
                response.coverage ??= new();
                if (!after.Complete) { response.coverage.Add(Coverage(root, "partial", after.Reason ?? "Capture incomplete.")); continue; }
                try
                {
                    string patch = FilesystemPatch(root, before.Files, after.Files);
                    if (response.repositories.Sum(item => (long)Encoding.UTF8.GetByteCount(item.patch)) + Encoding.UTF8.GetByteCount(patch) > MaxPatchBytes)
                        throw new InvalidOperationException("Changes exceed snapshot size limit.");
                    if (patch.Length > 0) response.repositories.Add(new() { root = root, patch = patch, scope = "turn" });
                    response.coverage.Add(Coverage(root, "complete", "Live turn baseline comparison."));
                }
                catch (InvalidOperationException) { response.coverage.Add(Coverage(root, "unavailable", "Filesystem patch exceeds the snapshot limit.")); }
            }
            if (response.repositories.Sum(item => (long)Encoding.UTF8.GetByteCount(item.patch)) > MaxPatchBytes)
                return Unavailable(requestId, "Live changes exceed the snapshot size limit.");
            return response;
        }

        private void CaptureFilesystemBaselines(IEnumerable<string> candidates, CancellationToken token)
        {
            foreach (string candidate in candidates.Where(WorkspaceEvidence.IsSafeDirectory).Take(MaxRepositories))
            {
                string root = File.Exists(candidate) ? Path.GetDirectoryName(candidate)! : candidate;
                if (!Directory.Exists(root)) continue;
                root = Path.GetFullPath(root);
                if (_filesystemRoots.Count >= MaxRepositories && !_filesystemRoots.ContainsKey(root)) continue;
                string captureRoot = root;
                try
                {
                    string gitRoot = Task.Run(() => GitAsync(root, new[] { "rev-parse", "--show-toplevel" }, token, true), token).GetAwaiter().GetResult().Trim();
                    if (Directory.Exists(gitRoot))
                    {
                        captureRoot = Path.GetFullPath(gitRoot);
                        if (!_liveGitBaselines.ContainsKey(captureRoot))
                        {
                            string head = Task.Run(() => GitAsync(captureRoot, new[] { "rev-parse", "--verify", "HEAD" }, token, true), token).GetAwaiter().GetResult().Trim();
                            _liveGitBaselines[captureRoot] = new() { root = captureRoot, head = head.Length == 40 ? head : null,
                                captured_at = DateTimeOffset.UtcNow.ToString("O"), source = "before_tool" };
                        }
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) when (ex is IOException or Win32Exception or InvalidOperationException or UnauthorizedAccessException) { }
                _filesystemRoots[captureRoot] = captureRoot;
                if (!_liveGitBaselines.ContainsKey(captureRoot) && !_filesystemBaselines.ContainsKey(captureRoot))
                    _filesystemBaselines[captureRoot] = ReadManifest(captureRoot, token);
            }
        }

        private void AppendFilesystemChanges(GitDiffRequest request, GitDiffResponse response, CancellationToken token)
        {
            var coverage = response.coverage ?? new List<TurnRootCoverage>();
            foreach (var baseline in request.baselines ?? new())
            {
                string root = Path.GetFullPath(baseline.root);
                try
                {
                if (coverage.Any(item => PathEquals(item.root, root))) continue;
                if (!_filesystemBaselines.TryGetValue(root, out var before) || !Directory.Exists(root))
                {
                    coverage.Add(Coverage(root, "unavailable", "Starting contents were not captured."));
                    continue;
                }
                Manifest after = ReadManifest(root, token);
                if (!before.Complete || !after.Complete)
                {
                    coverage.Add(Coverage(root, "partial", before.Reason ?? after.Reason ?? "A capture limit was reached."));
                    continue;
                }
                // Git already covers tracked and untracked paths. The manifest is
                // retained as a cleanup-safe fallback, not appended a second time.
                GitDiffRepositoryPatch? existing = response.repositories.FirstOrDefault(x => PathEquals(x.root, root));
                if (existing is null)
                {
                    string patch = FilesystemPatch(root, before.Files, after.Files);
                    if (response.repositories.Sum(item => (long)Encoding.UTF8.GetByteCount(item.patch)) + Encoding.UTF8.GetByteCount(patch) > MaxPatchBytes)
                        throw new InvalidOperationException("Changes exceed snapshot size limit.");
                    if (patch.Length > 0) response.repositories.Add(new() { root = root, patch = patch, scope = "turn", baseline_head = baseline.head,
                        head = baseline.head, baseline_captured_at = baseline.captured_at, baseline_source = baseline.source });
                }
                coverage.Add(Coverage(root, "complete", "Captured from the turn baseline."));
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    coverage.Add(Coverage(root, "unavailable", "Filesystem capture failed or exceeded a size limit."));
                }
            }
            if (response.repositories.Sum(item => (long)Encoding.UTF8.GetByteCount(item.patch)) > MaxPatchBytes)
                throw new InvalidOperationException("Changes exceed snapshot size limit.");
            response.coverage = coverage;
        }

        private static TurnRootCoverage Coverage(string root, string status, string reason) => new()
        {
            root = root, status = status, reason = reason, suggested_fix = status == "complete" ? "No action needed." : "Select a smaller project folder and retry."
        };

        private static Manifest ReadManifest(string root, CancellationToken token)
        {
            var result = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            int files = 0, bytes = 0;
            var pending = new Stack<string>();
            pending.Push(root);
            try
            {
                if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0) return new(result, false, "Linked capture roots are not supported.");
                while (pending.Count > 0)
                {
                    token.ThrowIfCancellationRequested();
                    string directory = pending.Pop();
                    if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) continue;
                    foreach (string child in Directory.EnumerateDirectories(directory))
                    {
                        string name = Path.GetFileName(child);
                        if (name is not (".git" or "node_modules" or "bin" or "obj" or ".next") &&
                            (File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0) pending.Push(child);
                    }
                    foreach (string file in Directory.EnumerateFiles(directory))
                    {
                        token.ThrowIfCancellationRequested();
                        var info = new FileInfo(file);
                        if ((info.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        if (++files > 300) return new(result, false, "The file count limit was reached.");
                        if (info.Length > 512 * 1024 || bytes + info.Length > MaxPatchBytes)
                            return new(result, false, "The snapshot byte limit was reached.");
                        using var stream = WorkspaceFileReader.Open(root, file);
                        if (stream.Length > 512 * 1024 || bytes + stream.Length > MaxPatchBytes)
                            return new(result, false, "The snapshot byte limit was reached.");
                        byte[] data = new byte[stream.Length];
                        int offset = 0;
                        while (offset < data.Length)
                        {
                            token.ThrowIfCancellationRequested();
                            int count = stream.Read(data, offset, data.Length - offset);
                            if (count == 0) break;
                            offset += count;
                        }
                        if (offset != data.Length || stream.ReadByte() != -1) return new(result, false, "A file changed while it was captured.");
                        if (data.Length != info.Length) return new(result, false, "A file changed while it was captured.");
                        if (data.Contains((byte)0)) continue;
                        result[Path.GetRelativePath(root, file).Replace('\\', '/')] = data;
                        bytes += data.Length;
                    }
                }
                return new(result, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new(result, false, "A file could not be read.");
            }
        }

        private static string FilesystemPatch(string root, Dictionary<string, byte[]> before, Dictionary<string, byte[]> after)
        {
            var output = new StringBuilder();
            foreach (string path in before.Keys.Union(after.Keys).OrderBy(x => x, StringComparer.Ordinal))
            {
                before.TryGetValue(path, out var oldBytes); after.TryGetValue(path, out var newBytes);
                if (oldBytes is not null && newBytes is not null && oldBytes.SequenceEqual(newBytes)) continue;
                string oldText = oldBytes is null ? "" : Encoding.UTF8.GetString(oldBytes).Replace("\r\n", "\n");
                string newText = newBytes is null ? "" : Encoding.UTF8.GetString(newBytes).Replace("\r\n", "\n");
                output.Append($"diff --git a/{path} b/{path}\n--- {(oldBytes is null ? "/dev/null" : "a/" + path)}\n+++ {(newBytes is null ? "/dev/null" : "b/" + path)}\n");
                output.Append(UnifiedHunk(oldText, newText));
                if (Encoding.UTF8.GetByteCount(output.ToString()) > MaxPatchBytes) throw new InvalidOperationException("Changes exceed snapshot size limit.");
            }
            return output.ToString();
        }

        private static string UnifiedHunk(string before, string after)
        {
            static string[] Lines(string value)
            {
                string normalized = value.Replace("\r\n", "\n");
                return normalized.Length == 0 ? Array.Empty<string>() :
                    (normalized.EndsWith("\n", StringComparison.Ordinal) ? normalized[..^1] : normalized).Split('\n');
            }
            string[] oldLines = Lines(before), newLines = Lines(after);
            var result = new StringBuilder($"@@ -{(oldLines.Length == 0 ? 0 : 1)},{oldLines.Length} +{(newLines.Length == 0 ? 0 : 1)},{newLines.Length} @@\n");
            foreach (string line in oldLines) result.Append('-').Append(line).Append('\n');
            if (oldLines.Length > 0 && !before.EndsWith("\n", StringComparison.Ordinal)) result.Append("\\ No newline at end of file\n");
            foreach (string line in newLines) result.Append('+').Append(line).Append('\n');
            if (newLines.Length > 0 && !after.EndsWith("\n", StringComparison.Ordinal)) result.Append("\\ No newline at end of file\n");
            return result.ToString();
        }

        private static async Task<string> GitAsync(string cwd, string[] args, CancellationToken token, bool allowFailure = false)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(Timeout);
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
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Git is unavailable.");
            async Task<string> ReadOutputAsync(StreamReader reader, int limit)
            {
                try { return await ReadBoundedAsync(reader, limit, timeout.Token); }
                catch
                {
                    // A faulted reader no longer drains the pipe. Kill only our
                    // child immediately instead of waiting for a blocked Git exit.
                    try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
                    throw;
                }
            }
            Task<string> stdout = ReadOutputAsync(process.StandardOutput, MaxPatchBytes + 1);
            Task<string> stderr = ReadOutputAsync(process.StandardError, 64 * 1024);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
                string output = await stdout;
                string error = await stderr;
                if (Encoding.UTF8.GetByteCount(output) > MaxPatchBytes) throw new InvalidOperationException("Git output exceeds the snapshot limit.");
                if (process.ExitCode != 0 && !allowFailure) throw new InvalidOperationException(error);
                return process.ExitCode == 0 ? output : "";
            }
            catch
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
                timeout.Cancel();
                try { await process.WaitForExitAsync(CancellationToken.None); } catch { }
                try { await Task.WhenAll(stdout, stderr); } catch { }
                throw;
            }
        }

        private static async Task<string> ReadBoundedAsync(StreamReader reader, int maximumCharacters, CancellationToken token)
        {
            var result = new StringBuilder(Math.Min(maximumCharacters, 16 * 1024));
            char[] buffer = new char[8192];
            while (true)
            {
                int read = await reader.ReadAsync(buffer.AsMemory(), token);
                if (read == 0) return result.ToString();
                int remaining = maximumCharacters - result.Length;
                if (remaining <= 0) throw new InvalidOperationException("Process output exceeds the snapshot limit.");
                result.Append(buffer, 0, Math.Min(read, remaining));
                if (read > remaining) throw new InvalidOperationException("Process output exceeds the snapshot limit.");
            }
        }

        private static bool PathEquals(string left, string right) => StringComparer.OrdinalIgnoreCase.Equals(Path.GetFullPath(left), Path.GetFullPath(right));
        private static GitDiffResponse Unavailable(string id, string reason) => new() { request_id = id, status = "unavailable", reason = reason };
        private const string EmptyTree = "4b825dc642cb6eb9a060e54bf8d69288fbee4904";
    }
}
