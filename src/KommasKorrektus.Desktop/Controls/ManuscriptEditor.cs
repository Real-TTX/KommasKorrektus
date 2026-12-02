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
/// The text of a document (AvaloniaEdit), one line per paragraph, laid out like a document: a sheet on the desk with the column of the chosen width
/// inside its margins, the chosen face, size and line spacing. What it shows in the text, as Word does with tracked changes:
///   - the changes against the version before (<see cref="SetChanges"/>): new words green; words taken away struck through in red where they stood –
///     drawn into the line, never part of the text (<see cref="GhostGenerator"/>) –; a bar at the margin of a changed paragraph (only the bar in the
///     simple marking);
///   - the other side of a comparison (<see cref="SetOldSide"/>, the version before beside the text): what was taken away struck through in red;
///   - what the check found (<see cref="SetFindings"/>): underlined in the warning colour;
///   - the words open remarks are about (<see cref="SetRemarks"/>): in the accent, with a dot at the margin.
/// A line break inside a paragraph (U+2028, Shift+Enter) is shown as ↵. One code base for every editor of the app (several can live side by side).
/// </summary>
public sealed class ManuscriptEditor : UserControl
{
    /// <summary>The desk above and beside the sheet, the margins of the sheet around the column and the lane of the bars (inside the left margin).</summary>
    private const double Desk = 20;
    private const double SheetMargin = 56;
    private const double SheetMarginTop = 40;
    private const double Lane = 18;

    private readonly TextEditor _editor = new();
    private readonly Border _sheet = new() { BorderThickness = new Thickness(1), IsHitTestVisible = false };
    private readonly RangeColorizer _added;
    private readonly RangeColorizer _removed;
    private readonly RangeColorizer _findings;
    private readonly RangeColorizer _remarks;
    private readonly GhostGenerator _ghosts;
    private readonly ParagraphSpacer _spacer;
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
        _editor.Background = null;   // the desk and the sheet behind it show through
        _editor.Use(TextEditor.ForegroundProperty, "Mat.Text");
        AutomationProperties.SetName(_editor, "Text des Dokuments");
        this.Use(BackgroundProperty, "Mat.Surface2");
        _sheet.Use(Border.BackgroundProperty, "Mat.Surface");
        _sheet.Use(Border.BorderBrushProperty, "Mat.Border");
        _sheet.CornerRadius = new CornerRadius(3);

        _added = new RangeColorizer(this, (element, owner) =>
        {
            element.TextRunProperties.SetBackgroundBrush(owner.ThemeBrush("Mat.SuccessBg"));
            element.TextRunProperties.SetForegroundBrush(owner.ThemeBrush("Mat.SuccessText"));
        });
        _removed = new RangeColorizer(this, (element, owner) =>
        {
            element.TextRunProperties.SetBackgroundBrush(owner.ThemeBrush("Mat.DangerBg"));
            element.TextRunProperties.SetForegroundBrush(owner.ThemeBrush("Mat.DangerText"));
            element.TextRunProperties.SetTextDecorations(TextDecorations.Strikethrough);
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
        _ghosts = new GhostGenerator(this);
        _margin = new ChangeMargin(this);
        _editor.TextArea.LeftMargins.Insert(0, _margin);
        var textView = _editor.TextArea.TextView;
        textView.LineTransformers.Add(_remarks);
        textView.LineTransformers.Add(_added);
        textView.LineTransformers.Add(_removed);
        textView.LineTransformers.Add(_findings);
        textView.ElementGenerators.Add(_spacer = new ParagraphSpacer(this));
        textView.ElementGenerators.Add(_ghosts);
        textView.ElementGenerators.Add(new LineBreakGenerator(this));
        textView.ScrollOffsetChanged += (_, _) => Scrolled?.Invoke(this, EventArgs.Empty);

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

        // The editor fills the room (its scroll bar at the right edge, over the desk); behind it lies the sheet, and the column of the text stands
        // on the sheet by the padding. The text scrolls inside the sheet's margins, as a page in Word's web layout.
        Content = new Grid { Children = { _sheet, _editor } };
        SizeChanged += (_, _) => PlaceColumn();
        ActualThemeVariantChanged += (_, _) => Redraw();
    }

    private int _textWidth = 780;

    /// <summary>
    /// The sheet in the middle of the desk, as wide as the column of the chosen width and its margins (the whole room less the desk when the column is
    /// "Ganze Breite" or the room is narrower), the column on it; in a narrow room the margins shrink before the column does.
    /// </summary>
    private void PlaceColumn()
    {
        var room = Bounds.Width;
        if (room <= 0)
        {
            return;
        }

        var widest = Math.Max(120, room - 2 * Desk);
        var margin = Math.Clamp((room - _textWidth) / 2 - Desk, 24, SheetMargin);
        var sheetWidth = _textWidth == 0 ? widest : Math.Min(widest, _textWidth + 2 * margin);
        var left = (room - sheetWidth) / 2;
        _sheet.Margin = new Thickness(left, Desk, left, 0);
        var textLeft = left + margin;
        _editor.Padding = new Thickness(textLeft - Lane, Desk + SheetMarginTop, left + margin, 0);
    }

    /// <summary>The text scrolled (its <see cref="TopParagraph"/> changed).</summary>
    public event EventHandler? Scrolled;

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
            _removed.Set([]);
            _findings.Set([]);
            _remarks.Set([]);
            _ghosts.Set([]);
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
    /// <see cref="ChangeMarking.All"/> shows them as Word does with tracked changes (what was taken away struck through where it stood, before what came
    /// in), <see cref="ChangeMarking.Simple"/> only the bars, <see cref="ChangeMarking.Off"/> nothing.
    /// </summary>
    public void SetChanges(IReadOnlyList<TextPlace> places, IReadOnlyCollection<int> changedParagraphs, ChangeMarking marking)
    {
        var added = new List<(int Start, int End)>();
        var ghosts = new List<(int Offset, string Text)>();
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
                    ghosts.Add((start, place.OldText));
                }
            }
        }

        _added.Set(added);
        _ghosts.Set(ghosts);
        _margin.Changed = marking == ChangeMarking.Off ? new HashSet<int>() : changedParagraphs.ToHashSet();
        Redraw();
    }

    /// <summary>
    /// This editor shows the version BEFORE (beside the text): what of it the <paramref name="places"/> took away struck through in red, the bar at the
    /// paragraphs they touch.
    /// </summary>
    public void SetOldSide(IReadOnlyList<TextPlace> places)
    {
        var removed = new List<(int Start, int End)>();
        var changed = new HashSet<int>();
        foreach (var place in places)
        {
            var start = OffsetOf(place.OldFrom);
            var end = OffsetOf(place.OldTo);
            if (end > start)
            {
                removed.Add((start, end));
            }

            for (var paragraph = place.OldFrom.Paragraph; paragraph <= Math.Min(place.OldTo.Paragraph, ParagraphCount - 1); paragraph++)
            {
                changed.Add(paragraph);
            }
        }

        _removed.Set(removed);
        _margin.Changed = changed;
        Redraw();
    }

    /// <summary>What was taken away, as the text shows it (struck through where it stood): offset in the text and the words. Tests read it.</summary>
    public IReadOnlyList<(int Offset, string Text)> Ghosts => _ghosts.Items;

    /// <summary>The paragraph at the top of the view and how far it is scrolled past (0 = its top, 1 = its end).</summary>
    public (int Paragraph, double Fraction) TopParagraph
    {
        get
        {
            var textView = _editor.TextArea.TextView;
            if (_editor.Document is not { LineCount: > 0 } document)
            {
                return (0, 0);
            }

            var y = textView.ScrollOffset.Y;
            var line = textView.GetDocumentLineByVisualTop(y) ?? document.GetLineByNumber(1);
            var top = textView.GetVisualTopByDocumentLine(line.LineNumber);
            var bottom = line.LineNumber < document.LineCount ? textView.GetVisualTopByDocumentLine(line.LineNumber + 1) : textView.DocumentHeight;
            return (line.LineNumber - 1, bottom > top ? Math.Clamp((y - top) / (bottom - top), 0, 1) : 0);
        }
    }

    /// <summary>Scrolls so <paramref name="paragraph"/> stands at the top of the view, <paramref name="fraction"/> of it scrolled past.</summary>
    public void ScrollToParagraph(int paragraph, double fraction)
    {
        var textView = _editor.TextArea.TextView;
        if (_editor.Document is not { LineCount: > 0 } document)
        {
            return;
        }

        var number = Math.Clamp(paragraph + 1, 1, document.LineCount);
        var top = textView.GetVisualTopByDocumentLine(number);
        var bottom = number < document.LineCount ? textView.GetVisualTopByDocumentLine(number + 1) : textView.DocumentHeight;
        _editor.ScrollToVerticalOffset(Math.Max(0, top + Math.Clamp(fraction, 0, 1) * (bottom - top)));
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
                // the room above a paragraph (ParagraphSpacer) belongs to its first line: bar and dot stand by the letters, not in the room
                var room = paragraph == 0 ? 0 : Math.Max(0, visualLine.TextLines[0].Height - textView.DefaultLineHeight * textView.Options.LineHeightFactor);
                var top = visualLine.VisualTop - textView.VerticalOffset + room;
                if (Changed.Contains(paragraph))
                {
                    context.FillRectangle(bar, new Rect(2, top, 3, visualLine.Height - room), 1.5f);
                }

                if (RemarkParagraphs.Contains(paragraph))
                {
                    context.DrawEllipse(dot, null, new Point(11, top + (visualLine.TextLines[0].Height - room) / 2), 3.5, 3.5);
                }
            }
        }

        private void OnVisualLinesChanged(object? sender, EventArgs e) => InvalidateVisual();
    }

    /// <summary>
    /// What was taken away, struck through in red at the place it stood, before what came in – an element of the line that has no length in the
    /// text (it is never typed over, saved or searched). AvaloniaEdit asks a generator at every offset up to the END of a paragraph and goes on
    /// after an element of no length, so a stretch taken away at the end of a paragraph shows too. Several at one place show as one; a long one
    /// is cut ("…").
    /// </summary>
    private sealed class GhostGenerator(ManuscriptEditor owner) : VisualLineElementGenerator
    {
        private const int MaxLength = 400;
        private List<(int Offset, string Text)> _items = [];

        public IReadOnlyList<(int Offset, string Text)> Items => _items;

        public void Set(IReadOnlyList<(int Offset, string Text)> items) =>
            _items = items.GroupBy(item => item.Offset).Select(group => (group.Key, string.Concat(group.Select(item => item.Text)))).OrderBy(item => item.Key).ToList();

        public override int GetFirstInterestedOffset(int startOffset)
        {
            var end = CurrentContext.VisualLine.LastDocumentLine.EndOffset;
            var index = FirstAtOrAfter(startOffset);
            return index < _items.Count && _items[index].Offset <= end ? _items[index].Offset : -1;
        }

        public override VisualLineElement? ConstructElement(int offset)
        {
            var index = FirstAtOrAfter(offset);
            if (index >= _items.Count || _items[index].Offset != offset)
            {
                return null;
            }

            var properties = new VisualLineElementTextRunProperties(CurrentContext.GlobalTextRunProperties);
            properties.SetForegroundBrush(owner.ThemeBrush("Mat.DangerText"));
            properties.SetBackgroundBrush(owner.ThemeBrush("Mat.DangerBg"));
            properties.SetTextDecorations(TextDecorations.Strikethrough);
            return new GhostElement(Shown(_items[index].Text), properties);
        }

        /// <summary>Paragraph breaks as ¶, line breaks as ↵, at most <see cref="MaxLength"/> characters.</summary>
        private static string Shown(string text)
        {
            var shown = text.Replace(TextPlace.ParagraphBreak.ToString(), "¶ ", StringComparison.Ordinal).Replace(TextMetrics.LineBreak.ToString(), "↵ ", StringComparison.Ordinal);
            return shown.Length > MaxLength ? shown[..MaxLength] + " …" : shown;
        }

        private int FirstAtOrAfter(int offset)
        {
            int low = 0, high = _items.Count;
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (_items[middle].Offset < offset)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }

            return low;
        }
    }

    /// <summary>
    /// Words that are shown but not in the text: plain characters of the line (the same height and wrapping as the text around them), with a length
    /// on the screen and none in the document – the caret steps over them as one, a click on them lands where they stand.
    /// </summary>
    private sealed class GhostElement(string text, TextRunProperties properties) : VisualLineElement(text.Length, 0)
    {
        public override TextRun CreateTextRun(int startVisualColumn, ITextRunConstructionContext context) =>
            new TextCharacters(text.AsMemory(Math.Clamp(startVisualColumn - VisualColumn, 0, text.Length)), properties);
    }

    /// <summary>
    /// The room between paragraphs, as on a page: at the start of every paragraph but the first an invisible character of no width and no length in the
    /// text, in a larger size – the first line of the paragraph grows, mostly above its letters. (AvaloniaEdit knows no spacing between paragraphs. An
    /// inline control would do it too, but it switches the line spacing off for the whole paragraph: a text run keeps every line as high as the
    /// others.) The character is the soft hyphen, which every text face has: a zero-width space is missing in Georgia, and looking for a face that
    /// has it at every line made the first editor of a run so slow that the tests on macOS timed out.
    /// </summary>
    private sealed class ParagraphSpacer(ManuscriptEditor owner) : VisualLineElementGenerator
    {
        public override int GetFirstInterestedOffset(int startOffset)
        {
            var line = CurrentContext.VisualLine.FirstDocumentLine;
            return line.LineNumber > 1 && startOffset <= line.Offset ? line.Offset : -1;
        }

        public override VisualLineElement ConstructElement(int offset)
        {
            // a character of no width in a larger size: text like the rest (an inline control would switch AvaloniaEdit's line spacing off for the
            // whole paragraph), higher above the line than below it, as letters are
            var properties = new VisualLineElementTextRunProperties(CurrentContext.GlobalTextRunProperties);
            properties.SetFontRenderingEmSize(properties.FontRenderingEmSize + owner.ParagraphSpacing * owner.SpacerScale);
            return new GhostElement(SoftHyphen, properties);
        }

        private static readonly string SoftHyphen = ((char)0x00AD).ToString();
    }

    /// <summary>How much larger the spacer's size is than the room it should make (the line's own spacing takes part of it).</summary>
    internal double SpacerScale { get; set; } = 1.2;

    /// <summary>The room between two paragraphs (half a line of the chosen size).</summary>
    private double ParagraphSpacing => Math.Round(_editor.FontSize * 0.6);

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
