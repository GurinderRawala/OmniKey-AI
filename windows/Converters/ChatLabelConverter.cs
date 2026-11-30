using System;
using System.Globalization;
using System.Windows.Data;
using OmniKey.Windows.ViewModels;

namespace OmniKey.Windows.Converters;

public sealed class ChatLabelConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        string text = ChatLabelText.SingleLine(value as string);
        return parameter is "Upper" ? text.ToUpperInvariant() : text;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
