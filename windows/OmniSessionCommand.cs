using System;

namespace OmniKey.Windows;

internal static class OmniSessionCommand
{
    private const string Name = "/OmniSession";

    internal static bool TryParse(string input, out string request)
    {
        request = string.Empty;
        if (!input.StartsWith(Name, StringComparison.OrdinalIgnoreCase) ||
            (input.Length > Name.Length && !char.IsWhiteSpace(input[Name.Length])))
            return false;

        request = input[Name.Length..].Trim();
        return true;
    }
}
