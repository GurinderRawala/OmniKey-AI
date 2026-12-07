using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace OmniKey.Windows.Diffs
{
    internal sealed class GitDiffContext
    {
        public List<string> candidate_paths { get; set; } = new();
    }

    internal sealed class GitDiffRequest
    {
        public string request_id { get; set; } = "";
        public List<string> candidate_paths { get; set; } = new();
        public List<GitEligibleCommit>? eligible_commits { get; set; }
        public string? phase { get; set; }
        public List<GitTurnBaseline>? baselines { get; set; }
        public string? baseline_source { get; set; }
        [JsonPropertyName("display_limit")]
        public int? display_limit { get; set; }
        [JsonPropertyName("filesystem")]
        public bool? filesystem { get; set; }
        public bool? discover_worktrees { get; set; }
    }
    internal sealed class GitEligibleCommit { public string root { get; set; } = ""; public string commit { get; set; } = ""; }
    internal sealed class GitTurnBaseline { public string root { get; set; } = ""; public string? head { get; set; } [JsonPropertyName("capturedAt")] public string captured_at { get; set; } = ""; public string source { get; set; } = "turn_start"; }
    internal sealed class GitDiffRepositoryPatch
    {
        public string root { get; set; } = "";
        public string patch { get; set; } = "";
        [JsonPropertyName("scope")]
        public string scope { get; set; } = "working_tree";
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? commit { get; set; }
        [JsonPropertyName("baselineHead")] public string? baseline_head { get; set; }
        public string? head { get; set; }
        [JsonPropertyName("baselineCapturedAt")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? baseline_captured_at { get; set; }
        [JsonPropertyName("baselineSource")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? baseline_source { get; set; }
    }
    internal sealed class GitRootAlias { public string root { get; set; } = ""; public string alias { get; set; } = ""; }
    internal sealed class GitDiscoveredWorktree { public string root { get; set; } = ""; public string repository { get; set; } = ""; public string? scope { get; set; } public string? physical_scope { get; set; } }
    internal sealed class TurnRootCoverage { public string root { get; set; } = ""; public string status { get; set; } = "complete"; public string reason { get; set; } = ""; [JsonPropertyName("suggestedFix")] public string suggested_fix { get; set; } = ""; }
    internal sealed class GitDiffResponse
    {
        public string request_id { get; set; } = "";
        public string status { get; set; } = "ok";
        public List<GitDiffRepositoryPatch> repositories { get; set; } = new();
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<GitTurnBaseline>? baselines { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? reason { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<TurnRootCoverage>? coverage { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<GitRootAlias>? root_aliases { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<GitDiscoveredWorktree>? discovered_worktrees { get; set; }
    }
    internal sealed class SavedSessionDiff
    {
        [JsonPropertyName("id")]
        public string id { get; set; } = "";
        [JsonPropertyName("fileCount")]
        public int file_count { get; set; }
        [JsonPropertyName("repositoryCount")]
        public int repository_count { get; set; }
        [JsonPropertyName("createdAt")]
        public string created_at { get; set; } = "";
        [JsonPropertyName("scope")]
        public string scope { get; set; } = "working_tree";
        [JsonPropertyName("filesystem")]
        public bool? filesystem { get; set; }
        [JsonPropertyName("displayLimit")]
        public int? display_limit { get; set; }
        public List<TurnRootCoverage>? coverage { get; set; }
        public bool HasIncompleteCoverage => coverage?.Exists(item => item.status != "complete") == true;
        [JsonPropertyName("recoveryIncomplete")] public bool? recovery_incomplete { get; set; }
        [JsonPropertyName("baselineUnavailable")] public bool? baseline_unavailable { get; set; }
        public bool IsViewable => id.StartsWith("sdiff_", StringComparison.Ordinal) && id.Length <= 128 &&
            System.Linq.Enumerable.All(id, c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-') &&
            recovery_incomplete != true && baseline_unavailable != true &&
            file_count >= 0 && (repository_count > 0 || filesystem == true);
        public string Detail => HasIncompleteCoverage ? "Capture incomplete — some changes could not be verified" : $"{file_count} {(file_count == 1 ? "file" : "files")}" + (repository_count > 1 ? $" in {repository_count} repositories" : "");
    }
}
