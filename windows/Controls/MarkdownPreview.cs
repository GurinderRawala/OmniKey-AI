using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace OmniKey.Windows.Controls
{
    /// <summary>A live view of Markdown that never modifies the editor's source text.</summary>
    public sealed class MarkdownPreview : Expander
    {
        public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
            nameof(Source), typeof(string), typeof(MarkdownPreview),
            new PropertyMetadata(string.Empty, OnSourceChanged));

        private readonly FlowDocumentScrollViewer _viewer = new()
        {
            MaxHeight = 180,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            IsToolBarVisible = false,
            Margin = new Thickness(8),
        };
        private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromMilliseconds(180) };

        public MarkdownPreview()
        {
            Header = "Markdown preview";
            IsExpanded = true;
            Content = _viewer;
            Visibility = Visibility.Collapsed;
            _refresh.Tick += (_, _) => Render();
            Loaded += (_, _) => Render();
            Unloaded += (_, _) => _refresh.Stop();
            Expanded += (_, _) => Render();
        }

        public string Source
        {
            get => (string)GetValue(SourceProperty);
            set => SetValue(SourceProperty, value);
        }

        private static void OnSourceChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
        {
            var preview = (MarkdownPreview)sender;
            preview.Visibility = string.IsNullOrWhiteSpace(preview.Source) ? Visibility.Collapsed : Visibility.Visible;
            preview._refresh.Stop();
            if (preview.IsLoaded) preview._refresh.Start();
        }

        private void Render()
        {
            _refresh.Stop();
            if (IsExpanded) MarkdownRender.Markdown.SetSource(_viewer, Source ?? string.Empty);
        }
    }
}
