using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using MatDesktop;
using KommasKorrektus.Core.Diff;
using KommasKorrektus.Core.Writing;
using KommasKorrektus.Desktop.Controls;
using KommasKorrektus.Desktop.Core.Business;
using KommasKorrektus.Desktop.Core.Infrastructure;
using KommasKorrektus.Desktop.Core.Models;

namespace KommasKorrektus.Desktop.Pages;

/// <summary>
/// The editor of the open document: the text (<see cref="ManuscriptEditor"/>) with the bar above it (Speichern, Durchgang abschließen, Suchen, Ersetzen,
/// Anmerkung, the marking of the changes, Vergleichen, the panel) and the panel beside it in tabs: "Änderungen" (what differs from the version before, walked
/// through with Alt+N / Alt+P, each taken back with one click), "Prüfung" (the check, corrected one by one or a whole rule at once), "Anmerkungen" and
/// "Stilblatt". Below: paragraph, words, characters, standard pages and whether the text is saved.
/// Saving follows the rules of the web app: saves go into the version in work, "Durchgang abschließen" closes it; the version the changes are counted from
/// is fixed when the text is opened and moves only when the pass is closed.
/// </summary>
public sealed class EditorPage : UserControl, IWorkPage
{
    private static readonly TimeSpan AnalysisDelay = TimeSpan.FromMilliseconds(150);

    private readonly ManuscriptEditor _editor = new();
    private readonly TextBlock _title = new TextBlock { FontSize = MatTokens.Type.FsLg, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _versionText = new TextBlock { VerticalAlignment = VerticalAlignment.Center }.Themed("MatText.Muted");
    private readonly Button _saveButton = PageParts.Button("save", "Speichern", "MatButton.Primary", "Speichern (Strg+S) – in die Version in Arbeit");
    private readonly Button _closePassButton = PageParts.Button("check-circle", "Durchgang abschließen", tip: "Die Version in Arbeit abschließen: die nächste Änderung beginnt eine neue");
    private readonly Button _searchButton = PageParts.IconButton("search", "Suchen (Strg+F)");
    private readonly Button _replaceButton = PageParts.IconButton("refresh", "Suchen und ersetzen (Strg+H)");
    private readonly Button _remarkButton = PageParts.IconButton("message-square", "Anmerkung (Strg+Alt+K)");
    private readonly Button _compareButton = PageParts.Button("copy", "Vergleichen", tip: "Die Version davor neben dem Text zeigen (Alt+V)");
    private readonly ManuscriptEditor _beside = new();
    private readonly Border _besideHost = new() { BorderThickness = new Thickness(0, 0, 1, 0), IsVisible = false };
    private readonly ColumnDefinition _besideColumn = new(new GridLength(0));
    private readonly TextBlock _besideCaption = new TextBlock { Margin = new Thickness(20, 10, 20, 0), IsVisible = false, TextTrimming = TextTrimming.CharacterEllipsis }.Themed("MatText.Muted");
    private readonly TextBlock _textCaption = new TextBlock { Margin = new Thickness(20, 10, 20, 0), IsVisible = false, TextTrimming = TextTrimming.CharacterEllipsis }.Themed("MatText.Muted");
    private bool _besideShown;
    private readonly Button _panelButton = PageParts.IconButton("sidebar", "Seitenleiste ein/aus");
    private readonly ComboBox _marking = PageParts.Choice("Änderungen markieren (Alt+M)", ["Änderungen: alle", "Änderungen: einfach", "Änderungen: aus"], 170);
    private readonly InfoBar _message = new();
    private readonly TextBlock _positionText = new TextBlock().Themed("MatText.Muted");
    private readonly TextBlock _saveText = new TextBlock().Themed("MatText.Muted");
    private readonly TabControl _panelTabs = new();
    private readonly Border _panel = new();
    private readonly ColumnDefinition _panelColumn = new(new GridLength(340));
    private readonly GridSplitter _splitter = new() { Width = 6, ResizeDirection = GridResizeDirection.Columns };
    private readonly TextBlock _changesHeader = new TextBlock { TextWrapping = TextWrapping.Wrap }.Themed("MatText.Muted");
    private readonly ListBox _changes = new();
    private readonly Button _takeBackButton = PageParts.Button("restore", "Zurücksetzen", tip: "Die markierte Änderung zurücknehmen");
    private readonly ComboBox _ruleFilter = new() { MinWidth = 200 };
    private readonly ListBox _findings = new();
    private readonly Button _fixButton = PageParts.Button("check", "Korrigieren", "MatButton.Primary");
    private readonly Button _fixRuleButton = PageParts.Button("check-square", "Alle dieser Regel");
    private readonly Button _skipButton = PageParts.Button("x", "Überspringen");
    private readonly TextBlock _checkHeader = new TextBlock { TextWrapping = TextWrapping.Wrap }.Themed("MatText.Muted");
    private readonly RemarkList _remarks = new(compact: true);
    private readonly Border _composer = new() { IsVisible = false };
    private readonly TextBlock _composerQuote = new TextBlock { TextWrapping = TextWrapping.Wrap, FontStyle = FontStyle.Italic }.Themed("MatText.Muted");
    private readonly TextBox _composerText = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 80, Watermark = "Was ist zu sagen?" };
    private readonly StyleSheetPanel _styleSheet = new(compact: true);
    private readonly Control _emptyView;
    private readonly Grid _editorView;
    private readonly DispatcherTimer _autosaveTimer = new();
    private readonly HashSet<(int Paragraph, int From, string Found)> _skipped = [];

    private Guid? _projectId;
    private Guid? _documentId;
    private int _baseNumber;
    private IReadOnlyList<string> _baseParagraphs = [];
    private int _referenceNumber;
    private IReadOnlyList<string> _reference = [];
    private bool _isDirty;
    private bool _isReadOnly;
    private int _textVersion;
    private int _analyzedVersion = -1;
    private IReadOnlyList<TextPlace> _places = [];
    private IReadOnlyList<ProofFinding> _allFindings = [];
    private DateTimeOffset? _savedAt;
    private (int Paragraph, string Quote)? _composerTarget;

    public EditorPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _emptyView = new StackPanel
        {
            Margin = PageParts.PageMargin,
            Spacing = 8,
            Children =
            {
                PageParts.Title("Editor"),
                PageParts.Intro("Öffne ein Dokument unter „Dokumente“ – oder importiere eins: Word, PDF oder Text."),
            },
        };
        _editorView = BuildEditorView();
        Content = _emptyView;

        _editor.TextEdited += (_, _) => OnTextEdited();
        _editor.CaretMoved += (_, _) => UpdatePosition();
        _autosaveTimer.Tick += (_, _) =>
        {
            _autosaveTimer.Stop();
            SaveNow();
        };
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        SettingsService.Changed += (_, settings) => Ui.Post(() =>
        {
            _editor.Apply(settings);
            _beside.Apply(settings);
            _marking.SelectedIndex = (int)settings.ChangeMarking;
            Analyze();
        });
        DataEvents.Changed += (_, change) => OnDataChanged(change);
        _editor.Apply(SettingsService.Get());
        _beside.Apply(SettingsService.Get());

        // The two sides scroll together, paragraph by paragraph (the side under the pointer leads – so the one that follows never answers back).
        _editor.Scrolled += (_, _) =>
        {
            if (_besideShown && !_beside.IsPointerOver)
            {
                var (paragraph, fraction) = _editor.TopParagraph;
                _beside.ScrollToParagraph(PairedParagraph(_places, paragraph, fromNew: true), fraction);
            }
        };
        _beside.Scrolled += (_, _) =>
        {
            if (_besideShown && _beside.IsPointerOver)
            {
                var (paragraph, fraction) = _beside.TopParagraph;
                _editor.ScrollToParagraph(PairedParagraph(_places, paragraph, fromNew: false), fraction);
            }
        };
    }

    /// <summary>The version before stands beside the text (<see cref="SetBeside"/>).</summary>
    public bool IsBesideShown => _besideShown;

    /// <summary>The editor of the version before (beside the text).</summary>
    public ManuscriptEditor Beside => _beside;

    /// <summary>
    /// The paragraph of the other side that stands across from <paramref name="paragraph"/>, by where paragraphs START: before a change the paragraph moved
    /// by what the changes before it put in or took away, after it (also when the change ends right at the paragraph's start) the same, and a paragraph
    /// that starts inside a change goes to the paragraphs of the other side in order (the last one when that side has fewer).
    /// </summary>
    internal static int PairedParagraph(IReadOnlyList<TextPlace> places, int paragraph, bool fromNew)
    {
        var start = new TextPosition(paragraph, 0);
        var shift = 0;
        foreach (var place in places)
        {
            var (from, to, otherFrom, otherTo) = fromNew ? (place.NewFrom, place.NewTo, place.OldFrom, place.OldTo) : (place.OldFrom, place.OldTo, place.NewFrom, place.NewTo);
            if (Before(start, from))
            {
                break;
            }

            if (Before(start, to))
            {
                return otherFrom.Paragraph + Math.Min(paragraph - from.Paragraph, otherTo.Paragraph - otherFrom.Paragraph);
            }

            shift = otherTo.Paragraph - to.Paragraph;
        }

        return Math.Max(0, paragraph + shift);

        static bool Before(TextPosition a, TextPosition b) => a.Paragraph < b.Paragraph || a.Paragraph == b.Paragraph && a.Offset < b.Offset;
    }

    /// <summary>Shows or hides the version before beside the text (remembered).</summary>
    public void SetBeside(bool shown)
    {
        _besideShown = shown;
        _besideColumn.Width = shown ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        _besideHost.IsVisible = shown;
        _besideCaption.IsVisible = shown;
        _textCaption.IsVisible = shown;
        if (_compareButton.Content is IconLabel label)
        {
            label.Icon = shown ? "x" : "copy";
            label.Text = shown ? "Vergleich schließen" : "Vergleichen";
            AutomationProperties.SetName(_compareButton, label.Text);
        }

        ToolTip.SetTip(_compareButton, shown ? "Die Version davor wieder ausblenden (Alt+V)" : "Die Version davor neben dem Text zeigen (Alt+V)");
        SettingsService.Remember(settings => settings with { ShowsVersionBeside = shown });
        if (shown)
        {
            LoadBeside();
        }
    }

    /// <summary>The version before into the editor beside the text, with what was taken away from it, scrolled to where the text stands.</summary>
    private void LoadBeside()
    {
        if (!_besideShown)
        {
            return;
        }

        _beside.Load(_reference, isReadOnly: true);
        _beside.SetOldSide(_places);
        _besideCaption.Text = $"Vorher · Version {_referenceNumber}";
        _textCaption.Text = $"Jetzt · {_versionText.Text}";
        Dispatcher.UIThread.Post(() =>
        {
            var (paragraph, fraction) = _editor.TopParagraph;
            _beside.ScrollToParagraph(PairedParagraph(_places, paragraph, fromNew: true), fraction);
        }, DispatcherPriority.Background);
    }

    public ManuscriptEditor Editor => _editor;

    public InfoBar Message => _message;

    public ListBox Changes => _changes;

    public ListBox Findings => _findings;

    public RemarkList Remarks => _remarks;

    public TabControl PanelTabs => _panelTabs;

    public bool IsDirty => _isDirty;

    /// <summary>The places of the last comparison (what the panel "Änderungen" lists).</summary>
    public IReadOnlyList<TextPlace> Places => _places;

    /// <summary>The version the changes are counted from (fixed while a pass is open).</summary>
    public int ReferenceNumber => _referenceNumber;

    /// <summary>The version the text is in (what the last load or save gave).</summary>
    public int BaseNumber => _baseNumber;

    public Guid? DocumentId => _documentId;

    /// <summary>Wants a comparison of two versions of the open document.</summary>
    public event EventHandler<(Guid Document, int From, int To)>? CompareRequested;

    public void ShowWork(Guid? projectId, Guid? documentId)
    {
        _projectId = projectId;
        if (documentId == _documentId && _documentId is not null)
        {
            return;
        }

        SaveNow();
        Load(documentId);
    }

    /// <summary>Saves what is not saved yet (leaving the page, hiding the window, the end, Strg+S). Returns false when it could not be saved.</summary>
    public bool SaveNow()
    {
        _autosaveTimer.Stop();
        if (!_isDirty || _documentId is not { } documentId || _isReadOnly)
        {
            return true;
        }

        try
        {
            var result = DocumentService.SaveText(documentId, _baseNumber, _baseParagraphs, _editor.Paragraphs);
            TimeTracker.Words(documentId, result.Delta);
            TimeTracker.Flush();
            _baseNumber = result.Version.Number;
            _baseParagraphs = result.Version.Paragraphs;
            _isDirty = false;
            _savedAt = AppClock.Now;
            if (result.IsConflict)
            {
                _message.Show($"Der Text wurde inzwischen an einem anderen Gerät geändert. Dein Text ist als Version {result.Version.Number} gespeichert, nichts ging verloren – vergleiche die beiden unter „Vergleich“.",
                    InfoSeverity.Warning);
            }

            UpdateHeader();
            return true;
        }
        catch (BusinessException exception)
        {
            _message.Show($"Nicht gespeichert: {exception.Message}", InfoSeverity.Error);
            return false;
        }
        finally
        {
            UpdateStatus();
        }
    }

    /// <summary>Closes the pass: the text is saved, the version in work is closed, the changes are counted from it from now on.</summary>
    public void ClosePass()
    {
        if (_documentId is not { } documentId || !SaveNow())
        {
            return;
        }

        try
        {
            var closed = DocumentService.ClosePass(documentId);
            SetReference(closed.Number, closed.Paragraphs);
            _baseNumber = closed.Number;
            _baseParagraphs = closed.Paragraphs;
            _message.Show($"Version {closed.Number} ist abgeschlossen. Die nächste Änderung beginnt Version {closed.Number + 1}; markiert wird ab jetzt, was sich gegenüber Version {closed.Number} ändert.",
                InfoSeverity.Success);
            UpdateHeader();
            Analyze();
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Info);
        }
    }

    /// <summary>Shows a remark: its words are selected, the panel shows the remarks.</summary>
    public void ShowRemark(Remark remark)
    {
        if (remark.DocumentId != _documentId)
        {
            return;
        }

        ShowPanelTab(2);
        _editor.SelectRemark(remark);
    }

    /// <summary>Starts a remark on the paragraph of the caret (and the selected words).</summary>
    public void StartRemark()
    {
        if (_documentId is null || _isReadOnly)
        {
            return;
        }

        var quote = _editor.SelectedText.Replace("\r", "").Split('\n')[0];
        _composerTarget = (_editor.CaretParagraph, quote.Length > 200 ? quote[..200] : quote);
        _composerQuote.Text = quote.Length > 0 ? $"Zu „{Texts.Short(quote, 80)}“ in Absatz {_editor.CaretParagraph + 1}" : $"Zu Absatz {_editor.CaretParagraph + 1}";
        _composerText.Text = "";
        _composer.IsVisible = true;
        ShowPanelTab(2);
        Dispatcher.UIThread.Post(() => _composerText.Focus(), DispatcherPriority.Loaded);
    }

    /// <summary>Goes to the next (or the previous) change after the caret.</summary>
    public void GoToChange(bool next)
    {
        if (_places.Count == 0)
        {
            return;
        }

        var caret = _editor.Editor.CaretOffset;
        var offsets = _places.Select(place => _editor.OffsetOf(place.NewFrom)).ToList();
        var index = next
            ? offsets.FindIndex(offset => offset > caret)
            : offsets.FindLastIndex(offset => offset < caret - 1);
        if (index < 0)
        {
            index = next ? 0 : offsets.Count - 1;
        }

        _changes.SelectedIndex = index;
        SelectPlace(_places[index]);
    }

    /// <summary>Takes a change back: the words of the version before stand there again (one step of undo).</summary>
    public void TakeBack(TextPlace place)
    {
        if (_isReadOnly || _analyzedVersion != _textVersion)
        {
            return;
        }

        _editor.ReplaceRange(place.NewFrom, place.NewTo, place.OldText);
        Analyze();
    }

    /// <summary>Puts in the fix of a finding (or removes the empty paragraph).</summary>
    public void Fix(ProofFinding finding)
    {
        if (_isReadOnly || _analyzedVersion != _textVersion)
        {
            return;
        }

        if (finding.Remove)
        {
            if (finding.Paragraph > 0)
            {
                var before = _editor.Paragraphs[finding.Paragraph - 1];
                _editor.ReplaceRange(new TextPosition(finding.Paragraph - 1, before.Length), new TextPosition(finding.Paragraph, 0), "");
            }
        }
        else if (finding.Fix is { } fix)
        {
            _editor.ReplaceRange(new TextPosition(finding.Paragraph, finding.From), new TextPosition(finding.Paragraph, finding.To), fix);
        }

        Analyze();
    }

    /// <summary>Puts in the fixes of every finding of a rule at once (one step of undo).</summary>
    public void FixRule(string rule)
    {
        if (_isReadOnly || _analyzedVersion != _textVersion)
        {
            return;
        }

        var byParagraph = _allFindings.Where(finding => finding.Rule == rule && finding.Fix is not null && !IsSkipped(finding)).GroupBy(finding => finding.Paragraph).ToList();
        if (byParagraph.Count == 0)
        {
            return;
        }

        var paragraphs = _editor.Paragraphs;
        var document = _editor.Editor.Document;
        document.BeginUpdate();
        try
        {
            foreach (var group in byParagraph.OrderByDescending(group => group.Key))
            {
                var fixedText = ProofCheck.Apply(paragraphs[group.Key], group);
                var line = document.GetLineByNumber(group.Key + 1);
                document.Replace(line.Offset, line.Length, fixedText);
            }
        }
        finally
        {
            document.EndUpdate();
        }

        _message.Show($"{byParagraph.Sum(group => group.Count())} Stellen korrigiert ({ProofCheck.RuleOf(rule).Title}). Strg+Z nimmt alle auf einmal zurück.", InfoSeverity.Success);
        Analyze();
    }

    private void Load(Guid? documentId)
    {
        _documentId = documentId;
        _message.Hide();
        _composer.IsVisible = false;
        _skipped.Clear();
        _isDirty = false;
        _savedAt = null;
        var document = documentId is { } id ? DocumentService.Get(id) : null;
        if (document is null)
        {
            _documentId = null;
            Content = _emptyView;
            return;
        }

        DocumentVersion latest;
        try
        {
            latest = DocumentService.Latest(document.Id);
        }
        catch (BusinessException exception)
        {
            Content = _emptyView;
            _message.Show(exception.Message, InfoSeverity.Warning);
            return;
        }

        var project = ProjectService.Get(document.ProjectId);
        _projectId = document.ProjectId;
        _isReadOnly = project is null || project.IsArchived;
        _baseNumber = latest.Number;
        _baseParagraphs = latest.Paragraphs;
        var reference = DocumentService.ReferenceOf(latest);
        SetReference(reference, reference == latest.Number ? latest.Paragraphs : DocumentService.Version(document.Id, reference).Paragraphs);
        _editor.Load(latest.Paragraphs, _isReadOnly);
        _editor.Apply(SettingsService.Get());
        _marking.SelectedIndex = (int)SettingsService.Get().ChangeMarking;
        _remarks.ShowDocument(document.Id);
        _styleSheet.ShowProject(document.ProjectId);
        if (_isReadOnly)
        {
            _message.Show($"„{project?.Title}“ ist archiviert: der Text ist schreibgeschützt. Ändere den Status des Projekts, um weiterzuarbeiten.", InfoSeverity.Info);
        }

        Content = _editorView;
        UpdateHeader();
        UpdateStatus();
        UpdatePosition();
        RefreshRemarks();
        Analyze();
        SettingsService.RememberDocument(document.ProjectId, document.Id);
        Dispatcher.UIThread.Post(_editor.FocusText, DispatcherPriority.Loaded);
    }

    private void SetReference(int number, IReadOnlyList<string> paragraphs)
    {
        _referenceNumber = number;
        _reference = paragraphs;
        LoadBeside();
    }

    private Grid BuildEditorView()
    {
        _saveButton.Click += (_, _) => SaveNow();
        _closePassButton.Click += (_, _) => ClosePass();
        _searchButton.Click += (_, _) => _editor.OpenSearch(replace: false);
        _replaceButton.Click += (_, _) => _editor.OpenSearch(replace: true);
        _remarkButton.Click += (_, _) => StartRemark();
        _compareButton.Click += (_, _) => SetBeside(!_besideShown);
        _panelButton.Click += (_, _) => TogglePanel();
        _marking.SelectionChanged += (_, _) =>
        {
            SettingsService.Remember(settings => settings with { ChangeMarking = (ChangeMarking)Math.Max(0, _marking.SelectedIndex) });
            ApplyAnalysis();
        };

        var bar = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(20, 12, 20, 8) };
        // title and version give way to the buttons (trimmed with "…"); the tool tip of the version says it all
        var heading = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(0, 0, 12, 0), ClipToBounds = true };
        _title.MaxWidth = 360;
        _versionText.Margin = new Thickness(12, 0, 0, 0);
        _versionText.TextWrapping = TextWrapping.NoWrap;
        _versionText.TextTrimming = TextTrimming.CharacterEllipsis;
        heading.Children.Add(_title);
        Grid.SetColumn(_versionText, 1);
        heading.Children.Add(_versionText);
        bar.Children.Add(heading);
        var tools = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = { _saveButton, _closePassButton, _compareButton, _marking, _searchButton, _replaceButton, _remarkButton, _panelButton },
        };
        Grid.SetColumn(tools, 1);
        bar.Children.Add(tools);

        _panel.Child = BuildPanel();
        _panel.BorderThickness = new Thickness(1, 0, 0, 0);
        _panel.Use(Border.BorderBrushProperty, "Mat.Border");
        _panel.Use(Border.BackgroundProperty, "Mat.Surface2");
        var settings = SettingsService.Get();
        _panelColumn.Width = new GridLength(settings.SidePanelWidth);

        // [the version before | the text | splitter | panel]; above the two texts what they are, while both show
        var body = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions { _besideColumn, new(GridLength.Star), new(GridLength.Auto), _panelColumn },
            RowDefinitions = new RowDefinitions("Auto,*"),
        };
        body.Use(BackgroundProperty, "Mat.Surface2");
        body.Children.Add(_besideCaption);
        Grid.SetColumn(_textCaption, 1);
        body.Children.Add(_textCaption);
        _besideHost.Child = _beside;
        _besideHost.Use(Border.BorderBrushProperty, "Mat.Border");
        AutomationProperties.SetName(_beside.Editor, "Text der Version davor");
        Grid.SetRow(_besideHost, 1);
        body.Children.Add(_besideHost);
        Grid.SetRow(_editor, 1);
        Grid.SetColumn(_editor, 1);
        body.Children.Add(_editor);
        Grid.SetColumn(_splitter, 2);
        Grid.SetRowSpan(_splitter, 2);
        _splitter.Use(BackgroundProperty, "Mat.Surface2");
        _splitter.DragCompleted += (_, _) => SettingsService.Remember(current => current with { SidePanelWidth = _panelColumn.ActualWidth });
        body.Children.Add(_splitter);
        Grid.SetColumn(_panel, 3);
        Grid.SetRowSpan(_panel, 2);
        body.Children.Add(_panel);
        SetPanelVisible(settings.IsSidePanelShown);
        if (settings.ShowsVersionBeside)
        {
            SetBeside(true);
        }

        var status = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(20, 6) };
        status.Children.Add(_positionText);
        Grid.SetColumn(_saveText, 1);
        status.Children.Add(_saveText);
        var statusBorder = new Border { Child = status, BorderThickness = new Thickness(0, 1, 0, 0) }.Use(Border.BorderBrushProperty, "Mat.Border");

        _message.Margin = new Thickness(20, 0, 20, 8);
        var view = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto") };
        view.Children.Add(bar);
        Grid.SetRow(_message, 1);
        view.Children.Add(_message);
        Grid.SetRow(body, 2);
        view.Children.Add(body);
        Grid.SetRow(statusBorder, 3);
        view.Children.Add(statusBorder);
        return view;
    }

    private Control BuildPanel()
    {
        // Änderungen
        _changes.Theme = Ui.Theme("MatList");
        _changes.ItemContainerTheme = Ui.Theme("MatCardRow");
        _changes.ItemTemplate = new FuncDataTemplate<PlaceRow>((row, _) => row is null ? new Panel() : PlaceView(row), supportsRecycling: false);
        AutomationProperties.SetName(_changes, "Änderungen");
        _changes.SelectionChanged += (_, _) =>
        {
            _takeBackButton.IsEnabled = !_isReadOnly && _changes.SelectedItem is PlaceRow;
            if (_changes.SelectedItem is PlaceRow row && _changes.IsKeyboardFocusWithin)
            {
                SelectPlace(row.Place);
            }
        };
        _changes.Tapped += (_, _) =>
        {
            if (_changes.SelectedItem is PlaceRow row)
            {
                SelectPlace(row.Place);
            }
        };
        _takeBackButton.Click += (_, _) =>
        {
            if (_changes.SelectedItem is PlaceRow row)
            {
                TakeBack(row.Place);
            }
        };
        var previous = PageParts.IconButton("chevron-up", "Vorherige Änderung (Alt+P)");
        previous.Click += (_, _) => GoToChange(next: false);
        var next = PageParts.IconButton("chevron-down", "Nächste Änderung (Alt+N)");
        next.Click += (_, _) => GoToChange(next: true);
        var comparePage = PageParts.IconButton("external", "Im Vergleich öffnen: Zahlen, Ansichten, Export");
        comparePage.Click += (_, _) =>
        {
            if (_documentId is { } id && SaveNow())
            {
                CompareRequested?.Invoke(this, (id, _referenceNumber, _baseNumber));
            }
        };
        var changesTab = PanelList(_changesHeader, _changes, new ActionBar { Children = { _takeBackButton, previous, next, comparePage } });

        // Prüfung
        _findings.Theme = Ui.Theme("MatList");
        _findings.ItemContainerTheme = Ui.Theme("MatCardRow");
        _findings.ItemTemplate = new FuncDataTemplate<ProofFinding>((finding, _) => finding is null ? new Panel() : FindingView(finding), supportsRecycling: false);
        AutomationProperties.SetName(_findings, "Prüfung");
        AutomationProperties.SetName(_ruleFilter, "Regel");
        _ruleFilter.SelectionChanged += (_, _) => ShowFindings();
        _findings.SelectionChanged += (_, _) =>
        {
            UpdateFindingActions();
            if (_findings.SelectedItem is ProofFinding finding)
            {
                _editor.Select(_editor.OffsetOf(new TextPosition(finding.Paragraph, finding.From)), _editor.OffsetOf(new TextPosition(finding.Paragraph, finding.To)));
            }
        };
        _fixButton.Click += (_, _) =>
        {
            if (_findings.SelectedItem is ProofFinding finding)
            {
                var index = _findings.SelectedIndex;
                Fix(finding);
                _findings.SelectedIndex = Math.Min(index, _findings.ItemCount - 1);
            }
        };
        _fixRuleButton.Click += (_, _) =>
        {
            if (_findings.SelectedItem is ProofFinding finding)
            {
                FixRule(finding.Rule);
            }
        };
        _skipButton.Click += (_, _) =>
        {
            if (_findings.SelectedItem is ProofFinding finding)
            {
                var index = _findings.SelectedIndex;
                _skipped.Add((finding.Paragraph, finding.From, finding.Found));
                ShowFindings();
                _findings.SelectedIndex = Math.Min(index, _findings.ItemCount - 1);
            }
        };
        var checkTab = PanelList(new StackPanel { Spacing = 8, Children = { _checkHeader, _ruleFilter } }, _findings,
            new ActionBar { Children = { _fixButton, _fixRuleButton, _skipButton } });

        // Anmerkungen
        _remarks.ShowRequested += (_, remark) => _editor.SelectRemark(remark);
        _remarks.NewButton!.Click += (_, _) => StartRemark();
        var saveRemark = PageParts.Button("save", "Speichern", "MatButton.Primary");
        saveRemark.Click += (_, _) => SaveRemark();
        var cancelRemark = PageParts.Button("x", "Abbrechen");
        cancelRemark.Click += (_, _) => _composer.IsVisible = false;
        AutomationProperties.SetName(_composerText, "Text der Anmerkung");
        _composer.Child = new StackPanel { Spacing = 8, Children = { _composerQuote, _composerText, new ActionBar { Children = { saveRemark, cancelRemark } } } };
        _composer.Themed("MatCard");
        _composer.Margin = new Thickness(0, 12, 0, 0);
        var remarksTab = new DockPanel { Margin = new Thickness(14, 0, 14, 12) };
        DockPanel.SetDock(_composer, Dock.Top);
        remarksTab.Children.Add(_composer);
        remarksTab.Children.Add(_remarks);

        // Stilblatt
        _styleSheet.Saved += (_, _) => Analyze();
        var styleTab = new Border { Margin = new Thickness(14, 0, 14, 12), Child = _styleSheet };

        _panelTabs.ItemsSource = new[]
        {
            new TabItem { Header = "Änderungen", Content = changesTab },
            new TabItem { Header = "Prüfung", Content = checkTab },
            new TabItem { Header = "Anmerkungen", Content = remarksTab },
            new TabItem { Header = "Stilblatt", Content = styleTab },
        };
        _panelTabs.Margin = new Thickness(0, 6, 0, 0);
        // the four tabs in one line from a panel of 360 on: in line with the lists below them, a little closer together than on a page
        _panelTabs.Styles.Add(new Style(x => x.OfType<TabControl>().Template().Name("PART_ItemsPresenter"))
        {
            Setters = { new Setter(MarginProperty, new Thickness(14, 0, 0, 0)) },
        });
        _panelTabs.Styles.Add(new Style(x => x.OfType<TabItem>().Template().Name("Frame"))
        {
            Setters = { new Setter(MarginProperty, new Thickness(0, 0, 10, 0)) },
        });
        _panelTabs.SelectionChanged += (_, e) =>
        {
            // SelectionChanged bubbles: the lists and choices inside the tabs raise it too (and an analysis changes them)
            if (ReferenceEquals(e.Source, _panelTabs) && _panelTabs.SelectedIndex == 1)
            {
                Analyze();
            }
        };
        return _panelTabs;
    }

    private static DockPanel PanelList(Control header, ListBox list, ActionBar actions)
    {
        header.Margin = new Thickness(0, 12, 0, 10);
        actions.Margin = new Thickness(0, 10, 0, 0);
        var panel = new DockPanel { Margin = new Thickness(14, 0, 14, 12) };
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(actions, Dock.Bottom);
        panel.Children.Add(header);
        panel.Children.Add(actions);
        panel.Children.Add(list);
        return panel;
    }

    private Control PlaceView(PlaceRow row)
    {
        var place = row.Place;
        var text = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, MaxHeight = 90 };
        if (place.OldText.Length > 0)
        {
            text.Inlines!.Add(DiffRun(place.OldText, deleted: true));
        }

        if (place.OldText.Length > 0 && place.NewText.Length > 0)
        {
            text.Inlines!.Add(new Run(" → "));
        }

        if (place.NewText.Length > 0)
        {
            text.Inlines!.Add(DiffRun(place.NewText, deleted: false));
        }

        var kind = place.OldText.Length == 0 ? "eingefügt" : place.NewText.Length == 0 ? "gestrichen" : "geändert";
        return new StackPanel { Spacing = 3, Children = { text, PageParts.Detail($"Absatz {place.NewFrom.Paragraph + 1} · {kind}") } };
    }

    private Run DiffRun(string text, bool deleted)
    {
        var run = new Run(Texts.Short(text.Replace(TextPlace.ParagraphBreak, '¶'), 120));
        run.UseResource(TextElement.ForegroundProperty, deleted ? "Mat.DangerText" : "Mat.SuccessText");
        run.UseResource(TextElement.BackgroundProperty, deleted ? "Mat.DangerBg" : "Mat.SuccessBg");
        if (deleted)
        {
            run.TextDecorations = TextDecorations.Strikethrough;
        }

        return run;
    }

    private static Control FindingView(ProofFinding finding)
    {
        // what stands there and what it becomes as small marked pieces (a quotation mark in quotation marks would not be read)
        var rule = ProofCheck.RuleOf(finding.Rule);
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap };
        if (finding.Remove)
        {
            text.Inlines!.Add(new Run("leerer Absatz"));
        }
        else
        {
            var found = new Run($" {Visible(finding.Found)} ");
            found.UseResource(TextElement.BackgroundProperty, "Mat.DangerBg");
            found.UseResource(TextElement.ForegroundProperty, "Mat.DangerText");
            text.Inlines!.Add(found);
        }

        if (finding.Fix is { } fix)
        {
            text.Inlines.Add(new Run("  →  "));
            var run = new Run(fix.Length == 0 ? " (weg) " : $" {Visible(fix)} ") { FontWeight = FontWeight.SemiBold };
            run.UseResource(TextElement.BackgroundProperty, "Mat.SuccessBg");
            run.UseResource(TextElement.ForegroundProperty, "Mat.SuccessText");
            text.Inlines.Add(run);
        }
        else if (finding.Remove)
        {
            text.Inlines.Add(new Run(" → entfernen"));
        }

        return new StackPanel { Spacing = 3, Children = { text, PageParts.Detail($"{rule.Title} · Absatz {finding.Paragraph + 1}") } };
    }

    /// <summary>Spaces a person can see: · for a space, ⍽ for a protected one.</summary>
    private static string Visible(string text) => text.Replace(' ', '·').Replace((char)0xa0, '⍽');

    private void OnTextEdited()
    {
        _textVersion++;
        _isDirty = true;
        if (_documentId is { } edited && !_isReadOnly)
        {
            TimeTracker.Activity(edited);
        }

        UpdateStatus();
        _ = AnalyzeAfterTypingAsync(_textVersion);
        var seconds = SettingsService.Get().AutosaveSeconds;
        _autosaveTimer.Stop();
        if (seconds > 0)
        {
            _autosaveTimer.Interval = TimeSpan.FromSeconds(seconds);
            _autosaveTimer.Start();
        }
    }

    /// <summary>Compares and checks the text again (at once for a small text, in the background for a long one).</summary>
    private void Analyze() => _ = AnalyzeAsync();

    /// <summary>
    /// The analysis a moment after the last keystroke: only when nothing was typed meanwhile and nothing else analysed this text already. A delay that
    /// comes back through the dispatcher's queue, not a DispatcherTimer – such a timer ticks only in the dispatcher's own loop, which a headless test
    /// never runs while it waits, so on macOS the marks of a typed change never came there.
    /// </summary>
    private async Task AnalyzeAfterTypingAsync(int version)
    {
        await Task.Delay(AnalysisDelay);
        if (version == _textVersion && _analyzedVersion != version)
        {
            await AnalyzeAsync();
        }
    }

    private async Task AnalyzeAsync()
    {
        if (_documentId is null || _projectId is not { } projectId)
        {
            return;
        }

        var version = _textVersion;
        var paragraphs = _editor.Paragraphs;
        var reference = _reference;
        var settings = SettingsService.Get();
        var check = settings.MarkCheckWhileWriting || _panelTabs.SelectedIndex == 1;
        (TextComparison Comparison, IReadOnlyList<ProofFinding> Findings, int Words, int Characters) result;
        try
        {
            result = await Task.Run(() => (DocumentDiff.CompareWithPlaces(reference, paragraphs), check ? CheckService.Check(projectId, paragraphs) : (IReadOnlyList<ProofFinding>)[],
                TextMetrics.CountWords(paragraphs), TextMetrics.CountCharacters(paragraphs)));
        }
        catch (BusinessException)
        {
            return;
        }
        catch (Exception exception)
        {
            // never lost in a task nobody awaits: the marks would just stay away without a word
            Log.Error("Der Text ließ sich nicht vergleichen und prüfen", exception);
            return;
        }

        if (version != _textVersion)
        {
            return; // typed meanwhile: the next analysis follows
        }

        _analyzedVersion = version;
        _places = result.Comparison.Places;
        _allFindings = result.Findings;
        _counts = (paragraphs.Count, result.Words, result.Characters);
        UpdatePosition();
        _changedParagraphs = result.Comparison.Rows.Where(row => row.Change != ParagraphChange.Unchanged && row.NewIndex is not null).Select(row => row.NewIndex!.Value).ToHashSet();
        ApplyAnalysis();
    }

    private HashSet<int> _changedParagraphs = [];

    private (int Paragraphs, int Words, int Characters) _counts;

    private void ApplyAnalysis()
    {
        var settings = SettingsService.Get();
        var marking = (ChangeMarking)Math.Max(0, _marking.SelectedIndex);
        _editor.SetChanges(_places, _changedParagraphs, marking);
        if (_besideShown)
        {
            _beside.SetOldSide(_places);
            _textCaption.Text = $"Jetzt · {_versionText.Text}";
        }
        _editor.SetFindings(settings.MarkCheckWhileWriting || _panelTabs.SelectedIndex == 1 ? _allFindings.Where(finding => !IsSkipped(finding)).ToList() : []);

        var selected = _changes.SelectedIndex;
        _changes.ItemsSource = _places.Select(place => new PlaceRow(place)).ToList();
        if (selected >= 0 && selected < _places.Count)
        {
            _changes.SelectedIndex = selected;
        }

        var stats = _places.Count;
        _changesHeader.Text = stats == 0
            ? $"Keine Änderungen gegenüber Version {_referenceNumber}."
            : $"{stats} {(stats == 1 ? "Stelle" : "Stellen")} geändert gegenüber Version {_referenceNumber}. Klick springt hin, „Zurücksetzen“ nimmt die Änderung zurück.";
        _takeBackButton.IsEnabled = !_isReadOnly && _changes.SelectedItem is PlaceRow;
        RefreshRuleFilter();
        ShowFindings();
    }

    private void RefreshRuleFilter()
    {
        var counts = _allFindings.Where(finding => !IsSkipped(finding)).GroupBy(finding => finding.Rule).ToDictionary(group => group.Key, group => group.Count());
        var current = _ruleFilter.SelectedItem as RuleChoice;
        var choices = new List<RuleChoice> { new(null, $"Alle Regeln ({counts.Values.Sum()})") };
        choices.AddRange(ProofCheck.Rules.Where(rule => counts.ContainsKey(rule.Id)).Select(rule => new RuleChoice(rule.Id, $"{rule.Title} ({counts[rule.Id]})")));
        _ruleFilter.ItemsSource = choices;
        _ruleFilter.SelectedItem = choices.FirstOrDefault(choice => choice.Rule == current?.Rule) ?? choices[0];
    }

    private void ShowFindings()
    {
        var rule = (_ruleFilter.SelectedItem as RuleChoice)?.Rule;
        var shown = _allFindings.Where(finding => !IsSkipped(finding) && (rule is null || finding.Rule == rule)).ToList();
        _findings.ItemsSource = shown;
        var total = _allFindings.Count(finding => !IsSkipped(finding));
        _checkHeader.Text = total == 0
            ? "Die Prüfung findet nichts: Leerzeichen, Anführungszeichen, Striche und die Namen des Stilblatts stimmen."
            : rule is null ? $"{total} {(total == 1 ? "Fund" : "Funde")}. Wähle einen aus, um ihn im Text zu sehen." : ProofCheck.RuleOf(rule).Hint;
        UpdateFindingActions();
    }

    private void UpdateFindingActions()
    {
        var finding = _findings.SelectedItem as ProofFinding;
        _fixButton.IsEnabled = !_isReadOnly && finding is not null && (finding.Fix is not null || finding.Remove);
        _fixRuleButton.IsEnabled = !_isReadOnly && finding?.Fix is not null;
        _skipButton.IsEnabled = finding is not null;
    }

    private bool IsSkipped(ProofFinding finding) => _skipped.Contains((finding.Paragraph, finding.From, finding.Found));

    private void SelectPlace(TextPlace place)
    {
        var start = _editor.OffsetOf(place.NewFrom);
        var end = _editor.OffsetOf(place.NewTo);
        _editor.Select(start, Math.Max(start, end));
    }

    /// <summary>Saves the remark that was started (<see cref="StartRemark"/>), with the text of its box or <paramref name="text"/>.</summary>
    public void SaveRemark(string? text = null)
    {
        if (_documentId is not { } documentId || _composerTarget is not { } target)
        {
            return;
        }

        try
        {
            SaveNow();
            RemarkService.Add(documentId, _baseNumber, target.Paragraph, target.Quote, text ?? _composerText.Text ?? "");
            _composer.IsVisible = false;
            _remarks.Refresh();
            RefreshRemarks();
            _editor.FocusText();
        }
        catch (BusinessException exception)
        {
            _remarks.Message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    private void RefreshRemarks()
    {
        if (_documentId is { } id && DocumentService.Get(id) is not null)
        {
            _editor.SetRemarks(RemarkService.List(id).Where(remark => !remark.IsDone).ToList());
        }
    }

    private void TogglePanel()
    {
        var shown = !_panel.IsVisible;
        SetPanelVisible(shown);
        SettingsService.Remember(settings => settings with { IsSidePanelShown = shown });
    }

    internal void SetPanelVisible(bool shown)
    {
        _panel.IsVisible = _splitter.IsVisible = shown;
        _panelColumn.Width = shown ? new GridLength(Math.Max(240, SettingsService.Get().SidePanelWidth)) : new GridLength(0);
    }

    private void ShowPanelTab(int index)
    {
        if (!_panel.IsVisible)
        {
            SetPanelVisible(true);
        }

        _panelTabs.SelectedIndex = index;
    }

    private void UpdateHeader()
    {
        if (_documentId is not { } id || DocumentService.Get(id) is not { } document)
        {
            return;
        }

        _title.Text = document.Title;
        var latest = DocumentService.Versions(id).LastOrDefault();
        _versionText.Text = latest is null ? "" : latest.IsClosed ? $"Version {latest.Number} · abgeschlossen" : $"Version {latest.Number} · in Arbeit";
        ToolTip.SetTip(_versionText, latest is null
            ? null
            : latest.IsClosed
                ? $"Version {latest.Number} ist abgeschlossen – die nächste Änderung beginnt Version {latest.Number + 1}."
                : $"Version {latest.Number} ist in Arbeit. Markiert wird, was sich gegenüber Version {_referenceNumber} geändert hat.");
        _closePassButton.IsEnabled = !_isReadOnly && (_isDirty || latest is { IsClosed: false });
        _saveButton.IsEnabled = _remarkButton.IsEnabled = _replaceButton.IsEnabled = !_isReadOnly;
    }

    private void UpdateStatus()
    {
        _saveText.Text = _isReadOnly
            ? "Schreibgeschützt"
            : _isDirty
                ? "Ungespeicherte Änderungen"
                : (_savedAt is { } saved ? $"Gespeichert {saved:HH:mm}" : "Gespeichert") + WorkedToday();
        _closePassButton.IsEnabled = !_isReadOnly && (_isDirty || (_documentId is { } id && DocumentService.Get(id) is not null && DocumentService.Versions(id).LastOrDefault() is { IsClosed: false }));
    }

    /// <summary>" · heute 12 Min. 3 s am Text": the working time of today (asked only when the text is saved, not on every keystroke).</summary>
    private string WorkedToday()
    {
        if (_documentId is not { } documentId || _projectId is not { } projectId)
        {
            return "";
        }

        var seconds = TimeTracker.TodaySeconds(documentId, projectId);
        return seconds > 0 ? $" · heute {Ui.FormatDuration(TimeSpan.FromSeconds(seconds))} am Text" : "";
    }

    /// <summary>The paragraph of the caret and the numbers of the text (counted by the last analysis, so moving the caret costs nothing).</summary>
    private void UpdatePosition()
    {
        if (_projectId is not { } projectId)
        {
            return;
        }

        var (paragraphs, words, characters) = _counts;
        var perPage = ProjectService.Get(projectId)?.NormPageCharacters ?? TextMetrics.DefaultNormPageCharacters;
        _positionText.Text = $"Absatz {_editor.CaretParagraph + 1} von {Texts.Number(Math.Max(paragraphs, _editor.ParagraphCount))} · {Texts.Words(words)} · {Texts.Number(characters)} Zeichen · {Texts.NormPages(characters, perPage)}";
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (Content != _editorView)
        {
            return;
        }

        var command = e.KeyModifiers.HasFlag(Ui.CommandKey.Modifier);
        var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        switch (e.Key)
        {
            case Key.S when command:
                e.Handled = true;
                SaveNow();
                break;
            case Key.F when command && !e.KeyModifiers.HasFlag(KeyModifiers.Shift):
                e.Handled = true;
                _editor.OpenSearch(replace: false);
                break;
            case Key.H when command:
                e.Handled = true;
                _editor.OpenSearch(replace: true);
                break;
            case Key.K when command && alt:
                e.Handled = true;
                StartRemark();
                break;
            case Key.N when alt && !command:
                e.Handled = true;
                GoToChange(next: true);
                break;
            case Key.P when alt && !command:
                e.Handled = true;
                GoToChange(next: false);
                break;
            case Key.M when alt && !command:
                e.Handled = true;
                _marking.SelectedIndex = (_marking.SelectedIndex + 1) % 3;
                break;
            case Key.V when alt && !command:
                e.Handled = true;
                SetBeside(!_besideShown);
                break;
            case Key.T when alt && !command:
                e.Handled = true;
                ShowPanelTab(1);
                break;
        }
    }

    private void OnDataChanged(DataChange change)
    {
        if (_documentId is not { } id || change.Id != id && change.Kind != EntityKind.Project)
        {
            return;
        }

        Ui.Post(() =>
        {
            if (_documentId != id)
            {
                return;
            }

            if (DocumentService.Get(id) is null)
            {
                Load(null);
                return;
            }

            switch (change.Kind)
            {
                case EntityKind.Remark:
                    RefreshRemarks();
                    break;
                case EntityKind.Version when change.IsRemote:
                    TakeRemoteText(id);
                    break;
                case EntityKind.Project:
                    if (ProjectService.Get(_projectId ?? Guid.Empty) is { } project && project.IsArchived != _isReadOnly)
                    {
                        Load(id);
                    }

                    Analyze();
                    break;
            }

            UpdateHeader();
        });
    }

    /// <summary>The cloud brought a newer text: it comes in while nothing is unsaved here; otherwise the save will keep both.</summary>
    private void TakeRemoteText(Guid documentId)
    {
        var latest = DocumentService.Latest(documentId);
        if (_isDirty)
        {
            if (latest.Number != _baseNumber || !latest.Paragraphs.SequenceEqual(_baseParagraphs, StringComparer.Ordinal))
            {
                _message.Show("Der Text wurde an einem anderen Gerät geändert. Beim Speichern wird dein Text eine eigene Version – nichts geht verloren.", InfoSeverity.Warning);
            }

            return;
        }

        if (latest.Paragraphs.SequenceEqual(_editor.Paragraphs, StringComparer.Ordinal))
        {
            _baseNumber = latest.Number;
            _baseParagraphs = latest.Paragraphs;
            return;
        }

        _baseNumber = latest.Number;
        _baseParagraphs = latest.Paragraphs;
        _editor.Replace(latest.Paragraphs);
        _isDirty = false;
        UpdateStatus();
        Analyze();
    }

    private sealed record PlaceRow(TextPlace Place);

    private sealed record RuleChoice(string? Rule, string Title)
    {
        public override string ToString() => Title;
    }
}
