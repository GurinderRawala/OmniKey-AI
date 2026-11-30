using System;
namespace OmniKey.Windows.Diffs;
internal static class DiffViewPreference
{
    internal static bool Enabled { get; private set; } = true;
    internal static event EventHandler? Changed;
    internal static void Apply(bool enabled)
    {
        if (Enabled == enabled) return;
        Enabled = enabled; Changed?.Invoke(null, EventArgs.Empty);
    }
}
