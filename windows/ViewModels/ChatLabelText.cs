using System.Text;

namespace OmniKey.Windows.ViewModels;

/// Compact labels are not message bodies: line separators must never size the
/// header, sidebar or composer. Keep the source untouched for editing/copying.
internal static class ChatLabelText
{
    internal static string SingleLine(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var result = new StringBuilder(value.Length);
        bool space = false;
        foreach (char character in value)
        {
            if (char.IsWhiteSpace(character) || char.IsControl(character))
            {
                space = result.Length > 0;
                continue;
            }
            if (space) result.Append(' ');
            space = false;
            result.Append(character);
        }
        return result.ToString();
    }
}
