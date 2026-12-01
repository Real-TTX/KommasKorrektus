using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using TextMetrics = KommasKorrektus.Core.Writing.TextMetrics;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using AvaloniaEdit.Search;
using KommasKorrektus.Core.Diff;
using KommasKorrektus.Core.Writing;
using KommasKorrektus.Desktop.Core.Models;
using MatDesktop;

namespace KommasKorrektus.Desktop.Controls;

/// <summary>
/// The text of a document (AvaloniaEdit), one line per paragraph, laid out like a page: a column of the chosen width in the middle, the chosen face, size and line
/// spacing. What it shows in the text, as the web app's editor does:
///   - the changes against the version before (<see cref="SetChanges"/>): new words green, a red pin where words were taken away (its tool tip says what stood
///     there), a bar at the margin of a changed paragraph (only the bar in the simple marking);
///   - what the check found (<see cref="SetFindings"/>): underlined in the warning colour;
///   - the words open remarks are about (<see cref="SetRemarks"/>): in the accent, with a dot at the right margin.
/// A line break inside a paragraph (U+2028, Shift+Enter) is shown as ↵. One code base for every editor of the app (several can live side by side).
/// </summary>
public sealed class ManuscriptEditor : UserControl
{
    private readonly TextEditor _editor = new();
    private readonly Border _page = new();
    private readonly RangeColorizer _added;
    private readonly RangeColorizer _findings;
    private readonly RangeColorizer _remarks;
    private readonly MarginRenderer _pins;
    private readonly ChangeMargin _margin;
    private SearchPanel? _search;
    private bool _isLoading;

    public ManuscriptEditor()
    {
        _editor.WordWrap = true;
        _editor.ShowLineNumbers = false;
        _editor.HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
        _editor.Options.HighlightCurrentLine = false;
        _editor.Options.EnableHyperlinks = false;
        _editor.Options.EnableEmailHyperlinks = false;
        _editor.Options.AllowScrollBelowDocument = true;
        _editor.Options.EnableRectangularSelection = false;
        _editor.Options.ConvertTabsToSpaces = false;
        _editor.Padding = new Thickness(28);
        _editor.Use(TextEditor.BackgroundProperty, "Mat.Surface");
        _editor.Use(TextEditor.ForegroundProperty, "Mat.Text");
        AutomationProperties.SetName(_editor, "Text des Dokuments");

        _added = new RangeColorizer(this, (element, owner) =>
        {
            element.TextRunProperties.SetBackgroundBrush(owner.ThemeBrush("Mat.SuccessBg"));
            element.TextRunProperties.SetForegroundBrush(owner.ThemeBrush("Mat.SuccessText"));
        });
        _findings = new RangeColorizer(this, (element, owner) =>
        {
            element.TextRunProperties.SetBackgroundBrush(owner.ThemeBrush("Mat.WarningBg"));
            element.TextRunProperties.SetTextDecorations(
            [
                new TextDecoration { Location = TextDecorationLocation.Underline, Stroke = owner.ThemeBrush("Mat.Warning"), StrokeThickness = 1.5 },
            ]);
        });
        _remarks = new RangeColorizer(this, (element, owner) => element.TextRunProperties.SetBackgroundBrush(owner.ThemeBrush("Mat.AccentSoft")));
        _pins = new MarginRenderer(this);
        _margin = new ChangeMargin(this);
        _editor.TextArea.LeftMargins.Insert(0, _margin);
        var textView = _editor.TextArea.TextView;
        textView.LineTransformers.Add(_remarks);
        textView.LineTransformers.Add(_added);
        textView.LineTransformers.Add(_findings);
        textView.BackgroundRenderers.Add(_pins);
        textView.ElementGenerators.Add(new LineBreakGenerator(this));
        textView.PointerMoved += (_, e) => ShowPinTip(e.GetPosition(textView));

        _editor.TextChanged += (_, _) =>
        {
            if (!_isLoading)
            {
                TextEdited?.Invoke(this, EventArgs.Empty);
            }
        };
        _editor.TextArea.Caret.PositionChanged += (_, _) => CaretMoved?.Invoke(this, EventArgs.Empty);
        _editor.TextArea.AddHandler(KeyDownEvent, (_, e) =>
        {
            // Shift+Enter: a line break inside the paragraph (Word's soft return), not a new paragraph
            if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.Shift && !_editor.IsReadOnly)
            {
                e.Handled = true;
                _editor.TextArea.Selection.ReplaceSelectionWithText(TextMetrics.LineBreak.ToString());
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);

        // The editor fills the room (its scroll bar at the right edge); the column of the text stands in the middle by the padding.
        _page.Child = _editor;
        Content = _page;
        SizeChanged += (_, _) => PlaceColumn();
        ActualThemeVariantChanged += (_, _) => Redraw();
    }

    private int _textWidth = 780;

    /// <summary>The column of the chosen width in the middle of the room (the whole width less a margin when the column is "Ganze Breite").</summary>
    private void PlaceColumn()
    {
        var room = Bounds.Width;
        var side = _textWidth == 0 || room <= 0 ? 28 : Math.Max(28, (room - _textWidth) / 2);
        _editor.Padding = new Thickness(side, 28, side, 28);
    }

    /// <summary>The person changed the text (typing, pasting, undo, taking a change back) – not <see cref="Load"/>.</summary>
    public event EventHandler? TextEdited;

    public event EventHandler? CaretMoved;

    public TextEditor Editor => _editor;

    public bool IsReadOnly
    {
        get => _editor.IsReadOnly;
        set => _editor.IsReadOnly = value;
    }

    /// <summary>The paragraphs of the text as it is now.</summary>
    public List<string> Paragraphs => _editor.Document is { } document ? document.Lines.Select(line => document.GetText(line)).ToList() : [];

    public int ParagraphCount => _editor.Document?.LineCount ?? 0;

    /// <summary>The paragraph of the caret (0-based).</summary>
    public int CaretParagraph => _editor.TextArea.Caret.Line - 1;

    /// <summary>The selected words, or "" (the quote of a new remark).</summary>
    public string SelectedText => _editor.SelectedText;

    /// <summary>Shows a text (a new document: the undo history starts over).</summary>
    public void Load(IReadOnlyList<string> paragraphs, bool isReadOnly)
    {
        _isLoading = true;
        try
        {
            _editor.Document = new TextDocument(string.Join("\n", paragraphs));
            _editor.IsReadOnly = isReadOnly;
            _editor.CaretOffset = 0;
            _added.Set([]);
            _findings.Set([]);
            _remarks.Set([]);
            _pins.Set([]);
            _margin.Changed = new HashSet<int>();
            _margin.RemarkParagraphs = new HashSet<int>();
        }
        finally
        {
            _isLoading = false;
        }

        _search?.Close();
        Redraw();
    }

    /// <summary>Puts a text from elsewhere in (the cloud) and keeps the caret near where it was.</summary>
    public void Replace(IReadOnlyList<string> paragraphs)
    {
        var caret = _editor.CaretOffset;
        _isLoading = true;
        try
        {
            _editor.Document.Text = string.Join("\n", paragraphs);
            _editor.CaretOffset = Math.Min(caret, _editor.Document.TextLength);
        }
        finally
        {
            _isLoading = false;
        }
    }

    /// <summary>Face, size, line spacing, width of the column and the marks of the settings.</summary>
    public void Apply(AppSettings settings)
    {
        _editor.FontFamily = settings.EditorFont switch
        {
            EditorFont.Mono => new FontFamily("Courier New, Menlo, Consolas, monospace"),
            EditorFont.Sans => this.TryFindResource("Mat.Font", out var font) && font is FontFamily family ? family : FontFamily.Default,
            _ => new FontFamily("Georgia, Iowan Old Style, Cambria, Times New Roman, serif"),
        };
        _editor.FontSize = settings.EditorFontSize;
        _editor.Options.LineHeightFactor = settings.LineSpacing;
        _editor.Options.ShowEndOfLine = settings.ShowParagraphMarks;
        _editor.Options.ShowSpaces = settings.ShowParagraphMarks;
        _editor.Options.ShowTabs = settings.ShowParagraphMarks;
        _textWidth = settings.TextWidth;
        PlaceColumn();
        Redraw();
    }

    /// <summary>
    /// The changes against the version before: <paramref name="places"/> of the comparison, <paramref name="changedParagraphs"/> the new paragraphs with a change.
    /// <see cref="ChangeMarking.Simple"/> shows only the bars, <see cref="ChangeMarking.Off"/> nothing.
    /// </summary>
    public void SetChanges(IReadOnlyList<TextPlace> places, IReadOnlyCollection<int> changedParagraphs, ChangeMarking marking)
    {
        var added = new List<(int Start, int End)>();
        var pins = new List<(int Offset, string Text)>();
        if (marking == ChangeMarking.All)
        {
            foreach (var place in places)
            {
                var start = OffsetOf(place.NewFrom);
                var end = OffsetOf(place.NewTo);
                if (end > start)
                {
                    added.Add((start, end));
                }

                if (place.OldText.Length > 0)
                {
                    pins.Add((start, place.OldText));
                }
            }
        }

        _added.Set(added);
        _pins.Set(pins);
        _margin.Changed = marking == ChangeMarking.Off ? new HashSet<int>() : changedParagraphs.ToHashSet();
        Redraw();
    }

    /// <summary>The findings of the check (empty: none).</summary>
    public void SetFindings(IReadOnlyList<ProofFinding> findings)
    {
        _findings.Set(findings.Where(finding => finding.To > finding.From).Select(finding => (OffsetOf(new TextPosition(finding.Paragraph, finding.From)), OffsetOf(new TextPosition(finding.Paragraph, finding.To)))).ToList());
        Redraw();
    }

    /// <summary>The open remarks: their words in the accent, a dot at the margin of their paragraph.</summary>
    public void SetRemarks(IReadOnlyList<Remark> remarks)
    {
        var ranges = new List<(int Start, int End)>();
        foreach (var remark in remarks)
        {
            if (FindQuote(remark) is { } range)
            {
                ranges.Add(range);
            }
        }

        _remarks.Set(ranges);
        _margin.RemarkParagraphs = remarks.Select(remark => remark.Paragraph).ToHashSet();
        Redraw();
    }

    public void FocusText() => _editor.TextArea.Focus();

    /// <summary>The offset in the editor of a place of the text (paragraph, character), kept inside the text.</summary>
    public int OffsetOf(TextPosition position)
    {
        var document = _editor.Document;
        if (document is null || document.LineCount == 0)
        {
            return 0;
        }

        if (position.Paragraph >= document.LineCount)
        {
            return document.TextLength;
        }

        var line = document.GetLineByNumber(Math.Max(1, position.Paragraph + 1));
        return line.Offset + Math.Clamp(position.Offset, 0, line.Length + line.DelimiterLength);
    }

    /// <summary>Selects a stretch of the text and brings it into the middle of the view.</summary>
    public void Select(int start, int end)
    {
        var textLength = _editor.Document.TextLength;
        start = Math.Clamp(start, 0, textLength);
        end = Math.Clamp(end, start, textLength);
        _editor.Select(start, end - start);
        _editor.CaretOffset = end;
        var location = _editor.Document.GetLocation(start);
        _editor.ScrollTo(location.Line, location.Column);
        Dispatcher.UIThread.Post(() =>
        {
            CenterOn(start);
            FocusText();
        }, DispatcherPriority.Background);
    }

    /// <summary>Selects the words of a remark (or its paragraph, when the words are not there any more).</summary>
    public void SelectRemark(Remark remark)
    {
        if (FindQuote(remark) is { } range)
        {
            Select(range.Start, range.End);
            return;
        }

        var paragraph = Math.Clamp(remark.Paragraph, 0, Math.Max(0, ParagraphCount - 1));
        Select(OffsetOf(new TextPosition(paragraph, 0)), OffsetOf(new TextPosition(paragraph, 0)));
    }

    /// <summary>
    /// Replaces a stretch of the text (from, to) with <paramref name="text"/> in one step of the undo history; a paragraph break in the text is U+2029 (as the
    /// comparison writes it).
    /// </summary>
    public void ReplaceRange(TextPosition from, TextPosition to, string text)
    {
        if (_editor.IsReadOnly)
        {
            return;
        }

        var start = OffsetOf(from);
        var end = Math.Max(start, OffsetOf(to));
        _editor.Document.Replace(start, end - start, text.Replace(TextPlace.ParagraphBreak, '\n'));
        _editor.CaretOffset = Math.Min(_editor.Document.TextLength, start + text.Length);
    }

    /// <summary>Opens the search (Strg+F) or search and replace (Strg+H).</summary>
    public void OpenSearch(bool replace)
    {
        _search ??= SearchPanel.Install(_editor);
        if (_editor.SelectedText is { Length: > 0 and < 100 } selected && !selected.Contains('\n'))
        {
            _search.SearchPattern = selected;
        }

        _search.IsReplaceMode = replace && !_editor.IsReadOnly;
        _search.Open();
    }

    public void Redraw()
    {
        _editor.TextArea.TextView.Redraw();
        _margin.InvalidateVisual();
    }

    /// <summary>A brush of MatDesktop's theme for the current light or dark (the colourizers are no controls).</summary>
    internal IBrush ThemeBrush(string key) =>
        this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush ? brush : NoBrush;

    private static readonly IBrush NoBrush = new SolidColorBrush();

    private (int Start, int End)? FindQuote(Remark remark)
    {
        var document = _editor.Document;
        if (document is null || remark.Quote.Length == 0 || remark.Paragraph >= document.LineCount)
        {
            return null;
        }

        // first in its paragraph, then in the whole text (the paragraph may have moved)
        var line = document.GetLineByNumber(remark.Paragraph + 1);
        var index = document.GetText(line).IndexOf(remark.Quote, StringComparison.Ordinal);
        if (index >= 0)
        {
            return (line.Offset + index, line.Offset + index + remark.Quote.Length);
        }

        index = document.Text.IndexOf(remark.Quote, StringComparison.Ordinal);
        return index >= 0 ? (index, index + remark.Quote.Length) : null;
    }

    /// <summary>Scrolls so the line of <paramref name="offset"/> is in the middle of the view.</summary>
    private void CenterOn(int offset)
    {
        var textView = _editor.TextArea.TextView;
        if (_editor.Document is null || textView.Bounds.Height <= 0)
        {
            return;
        }

        var location = _editor.Document.GetLocation(Math.Clamp(offset, 0, _editor.Document.TextLength));
        textView.EnsureVisualLines();
        var position = textView.GetVisualPosition(new TextViewPosition(location), VisualYPosition.LineMiddle);
        _editor.ScrollToVerticalOffset(Math.Max(0, position.Y - textView.Bounds.Height / 2));
    }

    /// <summary>The tool tip of a pin: what stood there.</summary>
    private void ShowPinTip(Point point)
    {
        var pin = _pins.PinAt(point);
        var tip = pin is null ? null : $"Gestrichen: „{Texts.Short(pin.Replace(TextPlace.ParagraphBreak, '¶'), 200)}“";
        if (!Equals(ToolTip.GetTip(_editor), tip))
        {
            ToolTip.SetTip(_editor, tip);
            ToolTip.SetIsOpen(_editor, tip is not null);
        }
    }

    /// <summary>Colours stretches of the text (offsets in the editor) with one look.</summary>
    private sealed class RangeColorizer(ManuscriptEditor owner, Action<VisualLineElement, ManuscriptEditor> look) : DocumentColorizingTransformer
    {
        private IReadOnlyList<(int Start, int End)> _ranges = [];

        public void Set(IReadOnlyList<(int Start, int End)> ranges) => _ranges = ranges.OrderBy(range => range.Start).ToList();

        protected override void ColorizeLine(DocumentLine line)
        {
            if (_ranges.Count == 0 || line.Length == 0)
            {
                return;
            }

            var textLength = CurrentContext.Document.TextLength;
            foreach (var (rangeStart, rangeEnd) in _ranges)
            {
                if (rangeStart >= line.EndOffset)
                {
                    break;
                }

                var start = Math.Max(rangeStart, line.Offset);
                var end = Math.Min(Math.Min(rangeEnd, line.EndOffset), textLength);
                if (end > start)
                {
                    ChangeLinePart(start, end, element => look(element, owner));
                }
            }
        }
    }

    /// <summary>
    /// The lane at the left of the text: the bar of a changed paragraph and the accent dot of a paragraph with an open remark.
    /// </summary>
    private sealed class ChangeMargin(ManuscriptEditor owner) : AbstractMargin
    {
        public IReadOnlySet<int> Changed { get; set; } = new HashSet<int>();

        public IReadOnlySet<int> RemarkParagraphs { get; set; } = new HashSet<int>();

        protected override Size MeasureOverride(Size availableSize) => new(18, 0);

        protected override void OnTextViewChanged(TextView? oldTextView, TextView? newTextView)
        {
            if (oldTextView is not null)
            {
                oldTextView.VisualLinesChanged -= OnVisualLinesChanged;
            }

            base.OnTextViewChanged(oldTextView, newTextView);
            if (newTextView is not null)
            {
                newTextView.VisualLinesChanged += OnVisualLinesChanged;
            }

            InvalidateVisual();
        }

        public override void Render(DrawingContext context)
        {
            var textView = TextView;
            if (textView is null || textView.Document is null || !textView.VisualLinesValid)
            {
                return;
            }

            var bar = owner.ThemeBrush("Mat.Accent");
            var dot = owner.ThemeBrush("Mat.AccentText");
            foreach (var visualLine in textView.VisualLines)
            {
                var paragraph = visualLine.FirstDocumentLine.LineNumber - 1;
                var top = visualLine.VisualTop - textView.VerticalOffset;
                if (Changed.Contains(paragraph))
                {
                    context.FillRectangle(bar, new Rect(2, top, 3, visualLine.Height), 1.5f);
                }

                if (RemarkParagraphs.Contains(paragraph))
                {
                    context.DrawEllipse(dot, null, new Point(11, top + visualLine.TextLines[0].Height / 2), 3.5, 3.5);
                }
            }
        }

        private void OnVisualLinesChanged(object? sender, EventArgs e) => InvalidateVisual();
    }

    /// <summary>The red pins where words were taken away (over the text, at the place they stood).</summary>
    private sealed class MarginRenderer(ManuscriptEditor owner) : IBackgroundRenderer
    {
        private IReadOnlyList<(int Offset, string Text)> _pins = [];
        private readonly List<(Rect Area, string Text)> _drawnPins = [];

        public KnownLayer Layer => KnownLayer.Caret;

        public void Set(IReadOnlyList<(int Offset, string Text)> pins) => _pins = pins;

        public string? PinAt(Point point) => _drawnPins.FirstOrDefault(pin => pin.Area.Inflate(4).Contains(point)).Text;

        public void Draw(TextView textView, DrawingContext drawingContext)
        {
            _drawnPins.Clear();
            if (_pins.Count == 0 || textView.Document is null || !textView.VisualLinesValid || textView.VisualLines.Count == 0)
            {
                return;
            }

            var pinBrush = owner.ThemeBrush("Mat.Danger");
            var first = textView.VisualLines[0].FirstDocumentLine.Offset;
            var last = textView.VisualLines[^1].LastDocumentLine.EndOffset;
            foreach (var (offset, text) in _pins)
            {
                if (offset < first || offset > last || offset > textView.Document.TextLength)
                {
                    continue;
                }

                var location = textView.Document.GetLocation(offset);
                var position = textView.GetVisualPosition(new TextViewPosition(location), VisualYPosition.TextTop) - textView.ScrollOffset;
                var bottom = textView.GetVisualPosition(new TextViewPosition(location), VisualYPosition.TextBottom) - textView.ScrollOffset;
                var x = Math.Max(0, position.X - 1);
                drawingContext.FillRectangle(pinBrush, new Rect(x, position.Y, 2, Math.Max(4, bottom.Y - position.Y)));
                var head = new StreamGeometry();
                using (var context = head.Open())
                {
                    context.BeginFigure(new Point(x - 4, position.Y - 4), true);
                    context.LineTo(new Point(x + 6, position.Y - 4));
                    context.LineTo(new Point(x + 1, position.Y + 2));
                    context.EndFigure(true);
                }

                drawingContext.DrawGeometry(pinBrush, null, head);
                _drawnPins.Add((new Rect(x - 4, position.Y - 4, 10, bottom.Y - position.Y + 4), text));
            }
        }
    }


    /// <summary>A line break inside a paragraph (U+2028) shows as a faint ↵ (the text flows on: the paragraph is one line of the editor).</summary>
    private sealed class LineBreakGenerator(ManuscriptEditor owner) : VisualLineElementGenerator
    {
        public override int GetFirstInterestedOffset(int startOffset)
        {
            var document = CurrentContext.Document;
            var end = CurrentContext.VisualLine.LastDocumentLine.EndOffset;
            for (var offset = startOffset; offset < end; offset++)
            {
                if (document.GetCharAt(offset) == TextMetrics.LineBreak)
                {
                    return offset;
                }
            }

            return -1;
        }

        public override VisualLineElement ConstructElement(int offset)
        {
            var properties = new VisualLineElementTextRunProperties(CurrentContext.GlobalTextRunProperties);
            properties.SetForegroundBrush(owner.ThemeBrush("Mat.TextFaint"));
            var text = FormattedTextElement.PrepareText(TextFormatter.Current, " ↵ ", properties);
            return new FormattedTextElement(text, 1);
        }
    }
}
