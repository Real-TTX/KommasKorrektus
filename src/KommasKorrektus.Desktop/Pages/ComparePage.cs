using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using KommasKorrektus.Core.Diff;
using KommasKorrektus.Desktop.Controls;
using KommasKorrektus.Desktop.Core.Business;
using KommasKorrektus.Desktop.Core.Infrastructure;
using KommasKorrektus.Desktop.Core.Models;

namespace KommasKorrektus.Desktop.Pages;

/// <summary>
/// "Vergleich": two versions of the open document compared word by word (the engine of the web app, VS Code's diff). The toolbar picks the versions, the view
/// (one text with deleted words struck through and new words underlined, or old and new side by side) and whether only the changes are shown (with a
/// paragraph of context); the tiles count what changed; n / p (or the buttons) walk from change to change. Rows are virtualized: a whole novel stays quick.
/// </summary>
public sealed class ComparePage : UserControl, IWorkPage
{
    private readonly TextBlock _title = PageParts.Title("Vergleich");
    private readonly ComboBox _from = new() { MinWidth = 220 };
    private readonly ComboBox _to = new() { MinWidth = 220 };
    private readonly ComboBox _view = PageParts.Choice("Ansicht", ["Ein Text", "Nebeneinander"], 160);
    private readonly ComboBox _scope = PageParts.Choice("Umfang", ["Nur Änderungen", "Ganzer Text"], 160);
    private readonly ListBox _rows = new();
    private readonly InfoBar _message = new();
    private readonly TilePanel _tiles = new();
    private readonly TextBlock _count = new TextBlock { VerticalAlignment = VerticalAlignment.Center }.Themed("MatText.Muted");
    private readonly Control _emptyView;
    private readonly Control _view_;
    private Guid? _documentId;
    private bool _isLoading;
    private List<int> _changeRows = [];

    public ComparePage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        AutomationProperties.SetName(_from, "Von Version");
        AutomationProperties.SetName(_to, "Zu Version");
        _from.SelectionChanged += (_, _) => Refresh();
        _to.SelectionChanged += (_, _) => Refresh();
        _view.SelectionChanged += (_, _) => Refresh();
        _scope.SelectionChanged += (_, _) => Refresh();

        _rows.Theme = Ui.Theme("MatList");
        _rows.ItemTemplate = new FuncDataTemplate<CompareRow>((row, _) => row is null ? new Panel() : RowView(row), supportsRecycling: false);
        _rows.ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel());
        AutomationProperties.SetName(_rows, "Vergleich");

        var previous = PageParts.Button("chevron-up", "Vorherige", tip: "Vorherige Änderung (p)");
        previous.Click += (_, _) => GoToChange(next: false);
        var next = PageParts.Button("chevron-down", "Nächste", tip: "Nächste Änderung (n)");
        next.Click += (_, _) => GoToChange(next: true);
        var export = PageParts.Button("download", "Exportieren …");
        export.Click += (_, _) =>
        {
            if (_documentId is { } id && SelectedNumbers() is { } range)
            {
                ExportRequested?.Invoke(this, (id, range.From, range.To));
            }
        };

        var toolbar = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        foreach (var control in new Control[] { Labeled("Von", _from), Labeled("zu", _to), _view, _scope })
        {
            control.Margin = new Thickness(0, 0, 10, 6);
            toolbar.Children.Add(control);
        }

        var actions = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 12, 0, 0) };
        actions.Children.Add(new ActionBar { Children = { next, previous, export } });
        Grid.SetColumn(_count, 1);
        actions.Children.Add(_count);

        var page = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,*,Auto"), Margin = PageParts.PageMargin };
        page.Children.Add(_title);
        Grid.SetRow(toolbar, 1);
        page.Children.Add(toolbar);
        Grid.SetRow(_message, 2);
        page.Children.Add(_message);
        _tiles.Margin = new Thickness(0, 0, 0, 12);
        Grid.SetRow(_tiles, 3);
        page.Children.Add(_tiles);
        Grid.SetRow(_rows, 4);
        page.Children.Add(_rows);
        Grid.SetRow(actions, 5);
        page.Children.Add(actions);
        _view_ = page;
        _emptyView = new StackPanel
        {
            Margin = PageParts.PageMargin,
            Children = { PageParts.Title("Vergleich"), PageParts.Intro("Öffne ein Dokument unter „Dokumente“: hier vergleichst du dann zwei seiner Versionen.") },
        };
        Content = _emptyView;

        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Source is TextBox || e.KeyModifiers != KeyModifiers.None)
            {
                return;
            }

            if (e.Key == Key.N)
            {
                e.Handled = true;
                GoToChange(next: true);
            }
            else if (e.Key == Key.P)
            {
                e.Handled = true;
                GoToChange(next: false);
            }
        }, RoutingStrategies.Tunnel);
        DataEvents.Changed += (_, change) =>
        {
            if (change.Kind is EntityKind.Version && change.Id == _documentId)
            {
                Ui.Post(() => Show(_documentId, null, null));
            }
        };
    }

    /// <summary>The comparison is to be exported (document, from, to).</summary>
    public event EventHandler<(Guid Document, int From, int To)>? ExportRequested;

    public ListBox Rows => _rows;

    public TilePanel Tiles => _tiles;

    public void ShowWork(Guid? projectId, Guid? documentId)
    {
        if (documentId != _documentId)
        {
            Show(documentId, null, null);
        }
        else
        {
            Show(documentId, SelectedNumbers()?.From, SelectedNumbers()?.To);
        }
    }

    /// <summary>Shows the comparison of two versions of a document (null: the version before the newest and the newest).</summary>
    public void Show(Guid? documentId, int? from, int? to)
    {
        _documentId = documentId;
        var document = documentId is { } id ? DocumentService.Get(id) : null;
        if (document is null)
        {
            Content = _emptyView;
            return;
        }

        var versions = DocumentService.Versions(document.Id);
        if (versions.Count == 0)
        {
            Content = _emptyView;
            return;
        }

        var current = SelectedNumbers();
        var toNumber = to ?? (documentId == _documentId && current is { } keep ? keep.To : versions[^1].Number);
        var fromNumber = from ?? (documentId == _documentId && current is { } kept ? kept.From : Math.Max(1, toNumber - 1));
        _isLoading = true;
        try
        {
            var items = versions.Select(version => new VersionChoice(version.Number, Texts.VersionName(version))).ToList();
            _from.ItemsSource = items;
            _to.ItemsSource = items.ToList();
            _from.SelectedItem = items.FirstOrDefault(item => item.Number == fromNumber) ?? items[0];
            _to.SelectedItem = ((IEnumerable<VersionChoice>)_to.ItemsSource).FirstOrDefault(item => item.Number == toNumber) ?? items[^1];
        }
        finally
        {
            _isLoading = false;
        }

        _title.Text = $"Vergleich · {document.Title}";
        Content = _view_;
        Refresh();
    }

    private (int From, int To)? SelectedNumbers() =>
        _from.SelectedItem is VersionChoice from && _to.SelectedItem is VersionChoice to ? (from.Number, to.Number) : null;

    private void Refresh()
    {
        if (_isLoading || _documentId is not { } documentId || SelectedNumbers() is not { } range)
        {
            return;
        }

        _message.Hide();
        TextComparison comparison;
        DiffStats stats;
        try
        {
            (comparison, stats) = DocumentService.Compare(documentId, range.From, range.To);
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
            return;
        }

        _tiles.Children.Clear();
        _tiles.Children.Add(new StatTile("plus", "Wörter neu", compact: true) { Value = Texts.Number(stats.WordsAdded) });
        _tiles.Children.Add(new StatTile("edit", "Wörter geändert", compact: true) { Value = Texts.Number(stats.WordsChanged) });
        _tiles.Children.Add(new StatTile("minus", "Wörter entfernt", compact: true) { Value = Texts.Number(stats.WordsRemoved) });
        _tiles.Children.Add(new StatTile("list", "Absätze geändert", compact: true) { Value = Texts.Number(stats.ParagraphsChanged) });

        var sideBySide = _view.SelectedIndex == 1;
        var onlyChanges = _scope.SelectedIndex == 0;
        var rows = new List<CompareRow>();
        var all = comparison.Rows;
        var keep = new bool[all.Count];
        for (var i = 0; i < all.Count; i++)
        {
            if (all[i].Change == ParagraphChange.Unchanged)
            {
                continue;
            }

            keep[i] = true;
            if (i > 0)
            {
                keep[i - 1] = true; // a paragraph of context before
            }

            if (i + 1 < all.Count)
            {
                keep[i + 1] = true; // and after
            }
        }

        var skipped = 0;
        for (var i = 0; i < all.Count; i++)
        {
            if (onlyChanges && !keep[i])
            {
                skipped++;
                continue;
            }

            if (skipped > 0)
            {
                rows.Add(new CompareRow(null, skipped, sideBySide));
                skipped = 0;
            }

            rows.Add(new CompareRow(all[i], 0, sideBySide));
        }

        if (skipped > 0 && rows.Count > 0)
        {
            rows.Add(new CompareRow(null, skipped, sideBySide));
        }

        _rows.ItemsSource = rows;
        _changeRows = rows.Select((row, index) => (row, index)).Where(pair => pair.row.Diff is { Change: not ParagraphChange.Unchanged }).Select(pair => pair.index).ToList();
        var places = comparison.Places.Count;
        _count.Text = places == 0 ? "Die beiden Versionen sind gleich." : $"{places} {(places == 1 ? "geänderte Stelle" : "geänderte Stellen")}";
        if (rows.Count == 0)
        {
            _message.Show("Die beiden Versionen sind gleich.", InfoSeverity.Info);
        }
    }

    private void GoToChange(bool next)
    {
        if (_changeRows.Count == 0)
        {
            return;
        }

        var current = _rows.SelectedIndex;
        var index = next ? _changeRows.FirstOrDefault(row => row > current, _changeRows[0]) : _changeRows.LastOrDefault(row => row < current, _changeRows[^1]);
        _rows.SelectedIndex = index;
        _rows.ScrollIntoView(index);
    }

    private static Control RowView(CompareRow row)
    {
        if (row.Diff is null)
        {
            return new TextBlock
            {
                Text = row.Skipped == 1 ? "… 1 Absatz unverändert …" : $"… {Texts.Number(row.Skipped)} Absätze unverändert …",
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 4),
            }.Themed("MatText.Faint");
        }

        var diff = row.Diff;
        var number = new TextBlock
        {
            Text = diff.NewIndex is { } index ? (index + 1).ToString() : "–",
            Width = 44,
            TextAlignment = TextAlignment.Right,
            Margin = new Thickness(0, 2, 14, 0),
            VerticalAlignment = VerticalAlignment.Top,
            FontSize = MatTokens.Type.FsXs,
        }.Themed("MatText.Faint");

        Control body;
        if (row.SideBySide)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,16,*") };
            var left = Paragraph(diff, showDeleted: true, showInserted: false, onlyOld: true);
            var right = Paragraph(diff, showDeleted: false, showInserted: true, onlyOld: false);
            grid.Children.Add(left);
            Grid.SetColumn(right, 2);
            grid.Children.Add(right);
            body = grid;
        }
        else
        {
            body = Paragraph(diff, showDeleted: true, showInserted: true, onlyOld: false);
        }

        var line = new Border { Width = 3, CornerRadius = new CornerRadius(1.5), Margin = new Thickness(0, 0, 10, 0) };
        if (diff.Change != ParagraphChange.Unchanged)
        {
            line.Use(Border.BackgroundProperty, diff.Change switch { ParagraphChange.Inserted => "Mat.Success", ParagraphChange.Deleted => "Mat.Danger", _ => "Mat.Accent" });
        }

        var dock = new DockPanel { Margin = new Thickness(0, 4) };
        DockPanel.SetDock(number, Dock.Left);
        DockPanel.SetDock(line, Dock.Left);
        dock.Children.Add(number);
        dock.Children.Add(line);
        dock.Children.Add(body);
        return dock;
    }

    /// <summary>One side of a row (or both in one text): equal runs plain, deleted ones struck through in red, new ones underlined in green.</summary>
    private static SelectableTextBlock Paragraph(ParagraphDiff diff, bool showDeleted, bool showInserted, bool onlyOld)
    {
        var text = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = 22 };
        foreach (var segment in diff.Segments)
        {
            var isDeleted = segment.Kind == EditKind.Delete;
            var isInserted = segment.Kind == EditKind.Insert;
            if ((isDeleted && !showDeleted) || (isInserted && !showInserted))
            {
                continue;
            }

            if (onlyOld && isInserted)
            {
                continue;
            }

            var run = new Run(segment.Text.Replace((char)0x2028, '↵').Replace(TextPlace.ParagraphBreak, '¶'));
            if (isDeleted)
            {
                run.TextDecorations = TextDecorations.Strikethrough;
                run.UseResource(TextElement.ForegroundProperty, "Mat.DangerText");
                run.UseResource(TextElement.BackgroundProperty, "Mat.DangerBg");
            }
            else if (isInserted)
            {
                run.TextDecorations = TextDecorations.Underline;
                run.UseResource(TextElement.ForegroundProperty, "Mat.SuccessText");
                run.UseResource(TextElement.BackgroundProperty, "Mat.SuccessBg");
            }

            text.Inlines!.Add(run);
        }

        if (diff.Change == ParagraphChange.Unchanged)
        {
            text.Opacity = 0.75;
        }

        if (text.Inlines!.Count == 0)
        {
            text.Inlines.Add(new Run(" "));
        }

        return text;
    }

    private static Control Labeled(string label, Control control) => new StackPanel
    {
        Orientation = Orientation.Horizontal,
        Spacing = 8,
        Children = { new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center }.Themed("MatText.Muted"), control },
    };

    /// <summary>A row of the comparison: a paragraph (row of the diff) or a run of unchanged ones left out.</summary>
    private sealed record CompareRow(ParagraphDiff? Diff, int Skipped, bool SideBySide);

    private sealed record VersionChoice(int Number, string Name)
    {
        public override string ToString() => Name;
    }
}
