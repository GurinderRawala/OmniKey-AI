using System;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace OmniKey.Windows.Converters;

public sealed class WebViewBackgroundConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is Color color
        // WebView2 accepts only alpha 0 or 255; the dark editor brush is translucent.
        ? System.Drawing.Color.FromArgb(255, color.R, color.G, color.B)
        : System.Windows.DependencyProperty.UnsetValue;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
