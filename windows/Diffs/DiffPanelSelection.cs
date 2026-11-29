using System;
using System.Collections.Generic;
using System.Linq;

namespace OmniKey.Windows.Diffs;

internal sealed record DiffPanelSelection(string SessionId, SavedSessionDiff? Saved, LiveTurnDiff? Live)
{
    public bool UseSaved => Saved is { IsViewable: true, HasIncompleteCoverage: false };
    public string Key => UseSaved ? $"{SessionId}:{Saved!.id}" : $"{SessionId}:{Live?.TurnId}:{Live?.Revision}:{Saved?.id}";
    public bool HasPatch => Live?.HasChanges == true;
    public string Status => UseSaved ? "Saved changes" : Saved?.HasIncompleteCoverage == true && HasPatch
        ? "Final snapshot incomplete — showing locally captured changes" : Live?.StatusText ?? "No captured changes";

    public static DiffPanelSelection? Choose(string? sessionId, IEnumerable<(SavedSessionDiff? Saved, LiveTurnDiff? Live)> blocks)
    {
        if (string.IsNullOrEmpty(sessionId)) return null;
        var items = blocks.ToArray();
        if (items.Length == 0) return null;
        // This is called for one assistant message, never across unrelated turns.
        return new(sessionId, items.LastOrDefault(x => x.Saved is not null).Saved,
            items.LastOrDefault(x => x.Live is not null).Live);
    }
}
