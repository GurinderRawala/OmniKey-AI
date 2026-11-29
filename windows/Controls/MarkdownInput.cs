using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace OmniKey.Windows.Controls;

/// <summary>Native source editor with inline Markdown styling; source and undo stay in AvalonEdit.</summary>
public sealed class MarkdownInput : UserControl
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(nameof(Source), typeof(string), typeof(MarkdownInput),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, SourceChanged));
    public static readonly DependencyProperty PlaceholderTextProperty = DependencyProperty.Register(nameof(PlaceholderText), typeof(string), typeof(MarkdownInput),
        new PropertyMetadata("", (d, _) => ((MarkdownInput)d).UpdatePlaceholder()));
    public static readonly DependencyProperty AcceptsTabProperty = DependencyProperty.Register(nameof(AcceptsTab), typeof(bool), typeof(MarkdownInput), new PropertyMetadata(false));
    public string Source { get => (string)GetValue(SourceProperty); set => SetValue(SourceProperty, value); }
    public string PlaceholderText { get => (string)GetValue(PlaceholderTextProperty); set => SetValue(PlaceholderTextProperty, value); }
    public bool AcceptsTab { get => (bool)GetValue(AcceptsTabProperty); set => SetValue(AcceptsTabProperty, value); }

    private readonly TextEditor _editor = new() { WordWrap = true, ShowLineNumbers = false, Background = Brushes.Transparent,
        BorderThickness = new Thickness(0), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly TextBlock _placeholder = new() { IsHitTestVisible = false, Opacity = .5, Margin = new Thickness(3), TextWrapping = TextWrapping.Wrap };
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromMilliseconds(75) };
    private readonly InlineStyles _styles;
    private readonly MarkerGenerator _markers;
    private bool _updating;
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().UseAdvancedExtensions().UsePreciseSourceLocation().Build();

    public MarkdownInput()
    {
        Focusable = true;
        foreach (var property in new[] { FontFamilyProperty, FontSizeProperty, ForegroundProperty })
            System.Windows.Data.BindingOperations.SetBinding(_editor, property, new System.Windows.Data.Binding(property.Name) { Source = this });
        System.Windows.Data.BindingOperations.SetBinding(_placeholder, ForegroundProperty, new System.Windows.Data.Binding(nameof(Foreground)) { Source = this });
        var grid = new Grid(); grid.Children.Add(_editor); grid.Children.Add(_placeholder); Content = grid;
        _styles = new InlineStyles(this); _markers = new MarkerGenerator(this);
        _editor.TextArea.TextView.LineTransformers.Add(_styles);
        _editor.TextArea.TextView.ElementGenerators.Add(_markers);
        System.Windows.Data.BindingOperations.SetBinding(_editor, AutomationProperties.NameProperty,
            new System.Windows.Data.Binding { Path = new PropertyPath(AutomationProperties.NameProperty), Source = this });
        _editor.Options.EnableHyperlinks = false;
        _editor.Options.EnableEmailHyperlinks = false;
        _editor.TextChanged += (_, _) =>
        {
            if (!_updating) SetCurrentValue(SourceProperty, _editor.Text);
            _styles.Ranges.Clear(); _markers.Ranges.Clear();
            UpdatePlaceholder();
            _refresh.Stop(); _refresh.Start();
        };
        _editor.GotKeyboardFocus += (_, _) => _editor.TextArea.TextView.Redraw();
        _editor.LostKeyboardFocus += (_, _) => _editor.TextArea.TextView.Redraw();
        _editor.TextArea.Caret.PositionChanged += (_, _) => _editor.TextArea.TextView.Redraw();
        _editor.TextArea.SelectionChanged += (_, _) => _editor.TextArea.TextView.Redraw();
        _editor.PreviewKeyDown += (_, e) => { if (e.Key == Key.Tab && !AcceptsTab) { MoveFocus(new TraversalRequest(Keyboard.IsKeyDown(Key.LeftShift) || Keyboard.IsKeyDown(Key.RightShift) ? FocusNavigationDirection.Previous : FocusNavigationDirection.Next)); e.Handled = true; } };
        _refresh.Tick += (_, _) => RefreshMarkdown();
        Loaded += (_, _) => RefreshMarkdown();
        Unloaded += (_, _) => _refresh.Stop();
        GotKeyboardFocus += (_, e) => { if (ReferenceEquals(e.NewFocus, this)) _editor.Focus(); };
    }

    private static void SourceChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var input = (MarkdownInput)sender;
        string text = (string?)e.NewValue ?? "";
        if (input._editor.Text == text) return;
        input._updating = true;
        try
        {
            // Only external replacements (load/send/clear) touch the document.
            input._editor.Document.Replace(0, input._editor.Document.TextLength, text);
            input._editor.Document.UndoStack.ClearAll();
        }
        finally { input._updating = false; }
        input.UpdatePlaceholder();
        input.RefreshMarkdown();
    }

    private void UpdatePlaceholder() { _placeholder.Text = PlaceholderText; _placeholder.Visibility = string.IsNullOrEmpty(Source) ? Visibility.Visible : Visibility.Collapsed; }

    private void RefreshMarkdown()
    {
        _refresh.Stop();
        _styles.Ranges.Clear(); _markers.Ranges.Clear();
        var document = Markdig.Markdown.Parse(_editor.Text, Pipeline);
        foreach (var node in document.Descendants())
        {
            switch (node)
            {
                case HeadingBlock heading:
                    _styles.Ranges.Add(new(heading.Span.Start, heading.Span.End + 1, "heading"));
                    if (heading.Inline?.FirstChild is { } first) Hide(heading.Span.Start, first.Span.Start);
                    break;
                case EmphasisInline emphasis:
                    _styles.Ranges.Add(new(emphasis.Span.Start, emphasis.Span.End + 1, emphasis.DelimiterCount >= 2 ? "bold" : "italic"));
                    Hide(emphasis.Span.Start, emphasis.Span.Start + emphasis.DelimiterCount);
                    Hide(emphasis.Span.End + 1 - emphasis.DelimiterCount, emphasis.Span.End + 1);
                    break;
                case CodeInline code:
                    _styles.Ranges.Add(new(code.Span.Start, code.Span.End + 1, "code"));
                    Hide(code.Span.Start, code.Span.Start + code.DelimiterCount);
                    Hide(code.Span.End + 1 - code.DelimiterCount, code.Span.End + 1);
                    break;
                case LinkInline link when !link.IsImage:
                    _styles.Ranges.Add(new(link.Span.Start, link.Span.End + 1, "link"));
                    if (link.FirstChild is { } label && link.LastChild is { } last) { Hide(link.Span.Start, label.Span.Start); Hide(last.Span.End + 1, link.Span.End + 1); }
                    break;
                case FencedCodeBlock code:
                    _styles.Ranges.Add(new(code.Span.Start, code.Span.End + 1, "code"));
                    break;
            }
        }
        _markers.Ranges.Sort((a, b) => a.Start.CompareTo(b.Start));
        _editor.TextArea.TextView.Redraw();
    }

    private void Hide(int start, int end) { if (end > start) _markers.Ranges.Add(new(start, end, "marker")); }
    private sealed record Range(int Start, int End, string Kind);

    private sealed class InlineStyles(MarkdownInput owner) : DocumentColorizingTransformer
    {
        internal List<Range> Ranges { get; } = new();
        protected override void ColorizeLine(DocumentLine line)
        {
            foreach (var range in Ranges)
            {
                int start = Math.Max(line.Offset, range.Start), end = Math.Min(line.EndOffset, range.End);
                if (end <= start) continue;
                ChangeLinePart(start, end, element =>
                {
                    var current = element.TextRunProperties.Typeface;
                    element.TextRunProperties.SetTypeface(new Typeface(range.Kind == "code" ? new FontFamily("Consolas") : current.FontFamily,
                        range.Kind == "italic" ? FontStyles.Italic : current.Style,
                        range.Kind is "bold" or "heading" ? FontWeights.Bold : current.Weight, current.Stretch));
                    if (range.Kind == "heading") element.TextRunProperties.SetFontRenderingEmSize(owner.FontSize * 1.25);
                    if (range.Kind == "link") element.TextRunProperties.SetForegroundBrush(owner.TryFindResource("Nord.AccentBlueBrush") as Brush ?? Brushes.SteelBlue);
                });
            }
        }
    }

    private sealed class MarkerGenerator(MarkdownInput owner) : VisualLineElementGenerator
    {
        internal List<Range> Ranges { get; } = new();
        private bool Active(Range range)
        {
            var line = owner._editor.Document.GetLineByOffset(range.Start);
            int caret = owner._editor.CaretOffset;
            return owner._editor.IsKeyboardFocusWithin && caret >= line.Offset && caret <= line.EndOffset ||
                !owner._editor.TextArea.Selection.IsEmpty;
        }
        public override int GetFirstInterestedOffset(int startOffset) => Ranges.Where(r => r.Start >= startOffset && !Active(r)).Select(r => r.Start).DefaultIfEmpty(-1).First();
        public override VisualLineElement? ConstructElement(int offset)
        {
            var range = Ranges.FirstOrDefault(r => r.Start == offset && !Active(r));
            return range is null ? null : new FormattedTextElement("\u200B", range.End - range.Start);
        }
    }
}
