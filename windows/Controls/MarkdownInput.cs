using System;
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

/// <summary>Native Markdown editor. Formatting commits after a newline or focus loss; typing preserves the document and undo history.</summary>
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
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private readonly InlineStyles _styles;
    private string? _renderedSource = "";
    private bool _updating;
    private bool _formatPending;
    private bool _isComposing;
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().UseAdvancedExtensions().UsePreciseSourceLocation().Build();

    public MarkdownInput()
    {
        Focusable = true;
        foreach (var property in new[] { FontFamilyProperty, FontSizeProperty, ForegroundProperty })
            System.Windows.Data.BindingOperations.SetBinding(_editor, property, new System.Windows.Data.Binding(property.Name) { Source = this });
        System.Windows.Data.BindingOperations.SetBinding(_placeholder, ForegroundProperty, new System.Windows.Data.Binding(nameof(Foreground)) { Source = this });
        var grid = new Grid(); grid.Children.Add(_editor); grid.Children.Add(_placeholder); Content = grid;
        _styles = new InlineStyles(this);
        _editor.TextArea.TextView.LineTransformers.Add(_styles);
        System.Windows.Data.BindingOperations.SetBinding(_editor, AutomationProperties.NameProperty,
            new System.Windows.Data.Binding { Path = new PropertyPath(AutomationProperties.NameProperty), Source = this });
        _editor.Options.EnableHyperlinks = false;
        _editor.Options.EnableEmailHyperlinks = false;
        _editor.TextChanged += (_, _) =>
        {
            if (!_updating) SetCurrentValue(SourceProperty, _editor.Text);
            UpdatePlaceholder();
        };
        // AvalonEdit tracks committed formatting offsets as text moves. Do not
        // clear styles or rebuild the document while the user types.
        _editor.Document.Changed += (_, e) =>
        {
            if (_updating) return;
            _renderedSource = null;
            // Enter/Shift+Enter and multiline paste commit formatting. Subsequent
            // typing postpones the pending pass instead of flashing plain text.
            if (e.InsertedText.Text.Contains('\n') || e.RemovedText.Text.Contains('\n') || _editor.Document.TextLength == 0)
                _formatPending = true;
            ScheduleFormatting();
        };
        _editor.LostKeyboardFocus += (_, _) =>
        {
            _formatPending = true;
            ScheduleFormatting();
        };
        TextCompositionManager.AddPreviewTextInputStartHandler(_editor.TextArea, (_, _) => _isComposing = true);
        TextCompositionManager.AddPreviewTextInputHandler(_editor.TextArea, (_, _) =>
        {
            _isComposing = false;
            ScheduleFormatting();
        });
        _editor.PreviewKeyDown += OnEditorKeyDown;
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

    private void OnEditorKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Tab || AcceptsTab || _isComposing) return;
        var direction = (Keyboard.Modifiers & ModifierKeys.Shift) != 0
            ? FocusNavigationDirection.Previous : FocusNavigationDirection.Next;
        _editor.TextArea.MoveFocus(new TraversalRequest(direction));
        e.Handled = true;
    }

    private void ScheduleFormatting()
    {
        _refresh.Stop();
        if (_formatPending && IsLoaded && !_isComposing) _refresh.Start();
    }

    private void UpdatePlaceholder() { _placeholder.Text = PlaceholderText; _placeholder.Visibility = string.IsNullOrEmpty(Source) ? Visibility.Visible : Visibility.Collapsed; }

    private void RefreshMarkdown()
    {
        _refresh.Stop();
        if (_isComposing) { _formatPending = true; return; }
        _formatPending = false;
        if (_renderedSource == _editor.Text) return;
        _renderedSource = _editor.Text;
        _styles.Ranges.Clear();
        var document = Markdig.Markdown.Parse(_editor.Text, Pipeline);
        foreach (var node in document.Descendants())
        {
            switch (node)
            {
                case HeadingBlock heading:
                    _styles.Ranges.Add(new(heading.Span.Start, heading.Span.End + 1, "heading"));
                    break;
                case EmphasisInline emphasis:
                    string kind = emphasis.DelimiterChar == '~' ? "strike" : emphasis.DelimiterCount >= 2 ? "bold" : "italic";
                    _styles.Ranges.Add(new(emphasis.Span.Start, emphasis.Span.End + 1, kind));
                    break;
                case CodeInline code:
                    _styles.Ranges.Add(new(code.Span.Start, code.Span.End + 1, "code"));
                    break;
                case LinkInline link when !link.IsImage:
                    _styles.Ranges.Add(new(link.Span.Start, link.Span.End + 1, "link"));
                    break;
                case QuoteBlock quote:
                    _styles.Ranges.Add(new(quote.Span.Start, quote.Span.End + 1, "quote"));
                    break;
                case CodeBlock code:
                    _styles.Ranges.Add(new(code.Span.Start, code.Span.End + 1, "code"));
                    break;
            }
        }
        _editor.TextArea.TextView.Redraw();
    }

    private sealed class Range : TextSegment
    {
        internal string Kind { get; }
        internal Range(int start, int end, string kind) { StartOffset = start; Length = end - start; Kind = kind; }
    }

    private sealed class InlineStyles(MarkdownInput owner) : DocumentColorizingTransformer
    {
        internal TextSegmentCollection<Range> Ranges { get; } = new(owner._editor.Document);
        protected override void ColorizeLine(DocumentLine line)
        {
            foreach (var range in Ranges.FindOverlappingSegments(line.Offset, line.Length))
            {
                int start = Math.Max(line.Offset, range.StartOffset), end = Math.Min(line.EndOffset, range.EndOffset);
                if (end <= start) continue;
                ChangeLinePart(start, end, element =>
                {
                    var current = element.TextRunProperties.Typeface;
                    element.TextRunProperties.SetTypeface(new Typeface(range.Kind == "code" ? new FontFamily("Consolas") : current.FontFamily,
                        range.Kind == "italic" ? FontStyles.Italic : current.Style,
                        range.Kind is "bold" or "heading" ? FontWeights.Bold : current.Weight, current.Stretch));
                    if (range.Kind == "strike") element.TextRunProperties.SetTextDecorations(TextDecorations.Strikethrough);
                    if (range.Kind == "quote") element.TextRunProperties.SetForegroundBrush(owner.TryFindResource("Nord.SecondaryTextBrush") as Brush ?? Brushes.Gray);
                    if (range.Kind == "heading") element.TextRunProperties.SetFontRenderingEmSize(owner.FontSize * 1.25);
                    if (range.Kind == "link") element.TextRunProperties.SetForegroundBrush(owner.TryFindResource("Nord.AccentBlueBrush") as Brush ?? Brushes.SteelBlue);
                });
            }
        }
    }

}
