using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace OmniKey.Windows.Diffs;

internal enum LiveDiffState { Loading, Unavailable, Empty, Ready, Partial, Error, Completed }
internal sealed record LiveTurnDiff(string TurnId, int Revision, LiveDiffState State, IReadOnlyList<GitDiffRepositoryPatch> Repositories,
    IReadOnlyList<TurnRootCoverage> Coverage, string? Message = null, bool IsFinal = false)
{
    public static LiveTurnDiff From(string turnId, int revision, GitDiffResponse response, bool completed = false)
    {
        var repositories = response.repositories.ToArray();
        var coverage = (response.coverage ?? new()).ToArray();
        bool partial = coverage.Any(item => !string.Equals(item.status, "complete", StringComparison.OrdinalIgnoreCase));
        var state = response.status == "ok" && repositories.Length == 0 && coverage.Length == 0 ? LiveDiffState.Unavailable : response.status != "ok" ? LiveDiffState.Error : repositories.Length > 0 ? (partial ? LiveDiffState.Partial : completed ? LiveDiffState.Completed : LiveDiffState.Ready) : partial ? LiveDiffState.Partial : LiveDiffState.Empty;
        return new(turnId, revision, state, repositories, coverage, response.reason, completed);
    }

    public DiffLineCounts Counts => DiffLineCounts.From(Repositories.Select(item => item.patch));
    public bool HasChanges => Counts.Files > 0;
    public string Detail => State switch
    {
        LiveDiffState.Loading => "Waiting for capture…",
        LiveDiffState.Unavailable => "A project folder must be captured before editing.",
        LiveDiffState.Error => Message ?? "Changes could not be captured.",
        LiveDiffState.Partial => HasChanges
            ? $"{Counts.Files} captured files · +{Counts.Additions} −{Counts.Deletions} · some roots unavailable"
            : "Capture incomplete — this does not mean no files changed.",
        _ => $"{Counts.Files} files · +{Counts.Additions} −{Counts.Deletions}",
    };
    public string StatusText => State switch
    {
        LiveDiffState.Unavailable => "No workspace captured",
        LiveDiffState.Loading => "Checking changes.", LiveDiffState.Empty => IsFinal ? "No changes in this turn" : "No changes yet", LiveDiffState.Partial => IsFinal ? "Completed changes (partial capture)" : "Changes (partial capture)",
        LiveDiffState.Error => Message ?? "Changes unavailable", LiveDiffState.Completed => "Completed changes", _ => "Live changes",
    };
}

internal readonly record struct DiffLineCounts(int Files, int Additions, int Deletions)
{
    public static DiffLineCounts From(IEnumerable<string> patches)
    {
        int files = 0, additions = 0, deletions = 0;
        foreach (string patch in patches)
        {
            bool inHunk = false;
            foreach (string line in patch.Split('\n'))
            {
                if (line.StartsWith("diff --git ", StringComparison.Ordinal)) { files++; inHunk = false; }
                else if (line.StartsWith("@@ ", StringComparison.Ordinal)) inHunk = true;
                else if (inHunk && line.StartsWith('+')) additions++;
                else if (inHunk && line.StartsWith('-')) deletions++;
            }
        }
        return new(files, additions, deletions);
    }
}
