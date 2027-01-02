using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Data;
using System.Collections.Generic;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace OmniKey.Windows;

internal sealed class AppTheme
{
    private readonly Application _app;
    private readonly string _path;
    private readonly ResourceDictionary _palette;
    private readonly ResourceDictionary _accent = new() { Source = new Uri("pack://application:,,,/Themes/BrandAccent.xaml") };
    private readonly Dictionary<string, ThemeColor> _colors = new();

    internal AppTheme(Application app, string path)
    {
        _app = app;
        _path = path;
        _palette = app.Resources.MergedDictionaries.Single(d => d.Source?.OriginalString.EndsWith("/NordTheme.xaml", StringComparison.Ordinal) == true);
        var original = (LinearGradientBrush)_palette["Nord.WindowBackgroundBrush"];
        var gradient = new LinearGradientBrush { StartPoint = original.StartPoint, EndPoint = original.EndPoint };
        var top = new GradientStop { Offset = 0 };
        var bottom = new GradientStop { Offset = 1 };
        gradient.GradientStops.Add(top);
        gradient.GradientStops.Add(bottom);
        foreach (var token in _palette.Keys.OfType<string>().Where(k => k.EndsWith(".Dark", StringComparison.Ordinal)).Select(k => k[..^5]).ToArray())
        {
            var source = new ThemeColor { Value = (Color)_palette[token + ".Dark"] };
            _colors.Add(token, source);
            var binding = new Binding(nameof(ThemeColor.Value)) { Source = source, Mode = BindingMode.OneWay };
            if (token is "Nord.WindowBackgroundTop" or "Nord.WindowBackgroundBottom")
            {
                BindingOperations.SetBinding(token.EndsWith("Top", StringComparison.Ordinal) ? top : bottom, GradientStop.ColorProperty, binding);
            }
            else
            {
                var brush = new SolidColorBrush();
                BindingOperations.SetBinding(brush, SolidColorBrush.ColorProperty, binding);
                _palette[token + "Brush"] = brush;
            }
        }
        _palette["Nord.WindowBackgroundBrush"] = gradient;
        Preference = ReadPreference(path);
    }

    internal event EventHandler? Changed;

    internal ApplicationTheme? Preference { get; private set; }

    internal static ApplicationTheme? ReadPreference(string path)
    {
        try
        {
            return File.ReadAllText(path).Trim() switch
            {
                "Light" => ApplicationTheme.Light,
                "Dark" => ApplicationTheme.Dark,
                _ => null,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    internal void SetPreference(ApplicationTheme theme)
    {
        if (theme is not (ApplicationTheme.Light or ApplicationTheme.Dark))
            throw new ArgumentOutOfRangeException(nameof(theme));
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path, theme.ToString());
        Preference = theme;
        Apply(SystemParameters.HighContrast);
    }

    internal void Apply(bool highContrast, bool? transparencyEnabled = null)
    {
        var theme = highContrast ? ApplicationTheme.HighContrast : Preference ?? ApplicationTheme.Dark;
        var dictionaries = _app.Resources.MergedDictionaries;
        if (highContrast) dictionaries.Remove(_accent);
        else if (!dictionaries.Contains(_accent)) dictionaries.Add(_accent);

        bool translucent = !highContrast && (transparencyEnabled ?? IsTransparencyEnabled());
        foreach (var (token, source) in _colors)
        {
            var color = highContrast ? ContrastColor(token) : (Color)_palette[token + "." + theme];
            if (!translucent && (token.Contains("Background", StringComparison.Ordinal) || token is "Nord.FinalAnswerSurface" or "Nord.UserBubble")) color.A = 255;
            if (translucent && (token is "Nord.WindowBackgroundTop" or "Nord.WindowBackgroundBottom")) color.A = 232;
            source.Value = color;
        }
        // WPF-UI selects its contrast dictionary before refreshing the system theme cache.
        if (highContrast) SystemThemeManager.UpdateSystemThemeCache();
        ApplicationThemeManager.Apply(theme, translucent ? WindowBackdropType.Mica : WindowBackdropType.None, updateAccent: false);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static bool IsTransparencyEnabled()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) || !SystemParameters.IsGlassEnabled) return false;
        try { return Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", 1) is int enabled && enabled != 0; }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return false; }
    }
    private static Color ContrastColor(string token) => token switch
    {
        "Nord.Hover" or "Nord.Press" or "Nord.BadgeFill" => SystemColors.ControlColor,
        "Nord.Border" or "Nord.BlueSectionBorder" or "Nord.PurpleSectionBorder" or
            "Nord.AmberSectionBorder" or "Nord.GreenSectionBorder" => SystemColors.WindowTextColor,
        "Nord.OnAccent" => SystemColors.WindowColor,
        "Nord.Accent" or "Nord.AccentBlue" or "Nord.AccentPurple" or "Nord.AccentAmber" or
            "Nord.AccentGreen" => SystemColors.HotTrackColor,
        "Nord.PrimaryText" or "Nord.SecondaryText" or "Nord.AssistantText" or "Nord.Error" => SystemColors.WindowTextColor,
        _ => SystemColors.WindowColor,
    };
    private sealed class ThemeColor : DependencyObject
    {
        internal static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(Color), typeof(ThemeColor));
        public Color Value { get => (Color)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    }
}
