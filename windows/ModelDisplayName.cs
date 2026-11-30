using System;

namespace OmniKey.Windows;

internal static class ModelDisplayName
{
    internal static string WithoutCustomPrefix(string label) =>
        label.StartsWith("custom:", StringComparison.OrdinalIgnoreCase) ? label[7..].TrimStart() : label;
}
