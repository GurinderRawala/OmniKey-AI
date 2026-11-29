using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace OmniKey.Windows.Controls;

/// <summary>Optional formatted view of the current draft; the source editor remains authoritative.</summary>
public sealed partial class MarkdownPreview : UserControl
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(string), typeof(MarkdownPreview), new PropertyMetadata(string.Empty, OnSourceChanged));

    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromMilliseconds(180) };

    public MarkdownPreview()
    {
        InitializeComponent();
        _refresh.Tick += (_, _) => Render();
        Loaded += (_, _) => Render();
        Unloaded += (_, _) =>
        {
            _refresh.Stop();
            PreviewButton.IsChecked = false;
        };
        UpdateSource();
    }

    public string Source
    {
        get => (string)GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    private static void OnSourceChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e) =>
        ((MarkdownPreview)sender).UpdateSource();

    private void UpdateSource()
    {
        _refresh.Stop();
        bool hasSource = !string.IsNullOrWhiteSpace(Source);
        PreviewButton.IsEnabled = hasSource;
        PreviewButton.ToolTip = hasSource ? "Show or hide Markdown preview" : "Type a message to preview Markdown";
        if (!hasSource)
        {
            PreviewButton.IsChecked = false;
            MarkdownRender.Markdown.SetSource(PreviewViewer, string.Empty);
        }
        else if (PreviewButton.IsChecked == true && IsLoaded)
        {
            _refresh.Start();
        }
    }

    private void OnPreviewOpened(object sender, RoutedEventArgs e)
    {
        Render();
        // Keep the floating preview within the editor width and right-align it
        // with the icon. The popup never participates in the input layout.
        double availableWidth = (Parent as FrameworkElement)?.ActualWidth ?? 360;
        PreviewPanel.Width = Math.Max(30, Math.Min(420, availableWidth - 12));
        PreviewPopup.HorizontalOffset = PreviewButton.ActualWidth - PreviewPanel.Width;
    }

    private void OnPreviewClosed(object sender, RoutedEventArgs e)
    {
        _refresh.Stop();
        PreviewPopup.IsOpen = false;
    }

    private void OnPopupClosed(object sender, EventArgs e) => PreviewButton.IsChecked = false;

    private void OnPopupKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        PreviewButton.IsChecked = false;
        PreviewButton.Focus();
        e.Handled = true;
    }

    private void Render()
    {
        _refresh.Stop();
        if (PreviewButton.IsChecked == true)
            MarkdownRender.Markdown.SetSource(PreviewViewer, Source ?? string.Empty);
    }
}
