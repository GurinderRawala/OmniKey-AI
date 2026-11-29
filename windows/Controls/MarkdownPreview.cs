using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Media;

namespace OmniKey.Windows.Controls;

/// <summary>Button-triggered Markdown preview that snapshots the latest source on demand.</summary>
public sealed class MarkdownPreview : Grid
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(string), typeof(MarkdownPreview), new PropertyMetadata(string.Empty, OnSourceChanged));

    private readonly Button _button = new()
    {
        Content = "Preview Markdown",
        HorizontalAlignment = HorizontalAlignment.Left,
        Margin = new Thickness(8, 6, 8, 4),
        Padding = new Thickness(10, 5, 10, 5),
        Foreground = Brushes.White,
    };
    private readonly FlowDocumentScrollViewer _viewer = new()
    {
        MaxHeight = 180,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        IsToolBarVisible = false,
        Margin = new Thickness(8, 2, 8, 8),
        Visibility = Visibility.Collapsed,
    };
    private bool _isPreviewVisible;

    public MarkdownPreview()
    {
        RowDefinitions.Add(new() { Height = GridLength.Auto });
        RowDefinitions.Add(new() { Height = GridLength.Auto });
        Children.Add(_button);
        SetRow(_viewer, 1);
        Children.Add(_viewer);
        _button.Click += (_, _) => TogglePreview();
        _button.SetResourceReference(Control.StyleProperty, "OK.DisclosureButtonStyle");
        _button.SetResourceReference(Control.ForegroundProperty, "OK.DisclosureForegroundBrush");
        _button.SetValue(AutomationProperties.NameProperty, "Preview Markdown");
        UpdateAvailability();
    }

    public string Source
    {
        get => (string)GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    private static void OnSourceChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e) =>
        ((MarkdownPreview)sender).UpdateAvailability();

    private void UpdateAvailability()
    {
        bool hasSource = !string.IsNullOrWhiteSpace(Source);
        Visibility = hasSource ? Visibility.Visible : Visibility.Collapsed;
        if (!hasSource)
        {
            _isPreviewVisible = false;
            _viewer.Visibility = Visibility.Collapsed;
            _button.Content = "Preview Markdown";
        }
    }

    private void TogglePreview()
    {
        if (string.IsNullOrWhiteSpace(Source)) return;
        _isPreviewVisible = !_isPreviewVisible;
        if (_isPreviewVisible)
        {
            // Snapshot only on click. Typing after opening does not replace the
            // preview until the user explicitly requests the latest input again.
            MarkdownRender.Markdown.SetSource(_viewer, Source);
            _viewer.Visibility = Visibility.Visible;
            _button.Content = "Hide Markdown preview";
            _button.SetValue(AutomationProperties.NameProperty, "Hide Markdown preview");
        }
        else
        {
            _viewer.Visibility = Visibility.Collapsed;
            _button.Content = "Preview Markdown";
            _button.SetValue(AutomationProperties.NameProperty, "Preview Markdown");
        }
    }
}
