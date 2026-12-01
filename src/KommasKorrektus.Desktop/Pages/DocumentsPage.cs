using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using MatDesktop;
using KommasKorrektus.Desktop.Controls;
using KommasKorrektus.Desktop.Core.Business;
using KommasKorrektus.Desktop.Core.Infrastructure;
using KommasKorrektus.Desktop.Core.Models;
using KommasKorrektus.Desktop.Dialogs;

namespace KommasKorrektus.Desktop.Pages;

/// <summary>
/// "Dokumente" of the open project: the list (toolbar: search, kind, sort; actions: Importieren …, Neues Dokument, Im Editor öffnen, Bearbeiten … Löschen;
/// files dropped on the page are imported) and the form of one document (<see cref="DocumentForm"/>: its versions and remarks).
/// </summary>
public sealed class DocumentsPage : UserControl, IWorkPage
{
    private readonly TextBox _search = PageParts.SearchBox("Dokumente suchen");
    private readonly ComboBox _filter = PageParts.Choice("Art", ["Alle Dokumente", "Mit offenen Anmerkungen", "Word", "PDF", "Text"]);
    private readonly ComboBox _sort = PageParts.Choice("Sortierung", ["Zuletzt bearbeitet", "Nach Titel", "Nach Umfang"], 180);
    private readonly ListFrame _frame = new();
    private readonly TextBlock _title = PageParts.Title("Dokumente");
    private readonly TextBlock _subtitle = PageParts.Intro("");
    private readonly Button _importButton = PageParts.Button("upload", "Importieren …", "MatButton.Primary");
    private readonly Button _newButton = PageParts.Button("plus", "Neues Dokument");
    private readonly Button _openButton = PageParts.Button("edit", "Im Editor öffnen");
    private readonly Button _editButton = PageParts.Button("file-text", "Versionen & Details");
    private readonly Button _deleteButton = PageParts.DeleteButton();
    private readonly DocumentForm _form = new();
    private readonly Grid _listView;
    private readonly Border _dropHint;
    private Guid? _projectId;

    public DocumentsPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _frame.Margin = new Thickness(0);
        _frame.AddTools(_search, _filter, _sort);
        _search.TextChanged += (_, _) => Refresh();
        _filter.SelectionChanged += (_, _) => Refresh();
        _sort.SelectionChanged += (_, _) => Refresh();
        _frame.Rows<DocumentRow>(Row);
        _frame.SetEmpty("upload", "Noch kein Dokument", "Importiere eine Word-Datei, ein PDF oder einen Text – oder zieh die Datei einfach hierher.");
        Avalonia.Automation.AutomationProperties.SetName(_frame.List, "Dokumente");
        _frame.List.SelectionChanged += (_, _) => UpdateActions();
        _frame.List.DoubleTapped += (_, _) => OpenSelected();
        _frame.List.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                OpenSelected();
            }
        }, RoutingStrategies.Bubble, handledEventsToo: true);

        _importButton.Click += async (_, _) => await ImportAsync();
        _newButton.Click += (_, _) => ShowNew();
        _openButton.Click += (_, _) => OpenSelected();
        _editButton.Click += (_, _) =>
        {
            if (_frame.List.SelectedItem is DocumentRow row)
            {
                ShowEdit(row.Document.Id);
            }
        };
        _deleteButton.Click += async (_, _) =>
        {
            if (_frame.List.SelectedItem is DocumentRow row && await ConfirmDeleteAsync(this, row.Document))
            {
                try
                {
                    DocumentService.Delete(row.Document.Id);
                    _frame.Message.Show($"„{row.Document.Title}“ wurde gelöscht.", InfoSeverity.Success);
                }
                catch (BusinessException exception)
                {
                    _frame.Message.Show(exception.Message, InfoSeverity.Error);
                }
            }
        };
        _frame.Actions.Children.AddRange([_importButton, _newButton, _openButton, _editButton, _deleteButton]);

        _dropHint = new Border
        {
            IsVisible = false,
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(2),
            Child = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Spacing = 8,
                Children =
                {
                    new MatIcon { Icon = "upload", Size = 32, HorizontalAlignment = HorizontalAlignment.Center }.Use(MatIcon.ForegroundProperty, "Mat.AccentText"),
                    new TextBlock { Text = "Loslassen zum Importieren", FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center },
                },
            },
        };
        _dropHint.Use(Border.BorderBrushProperty, "Mat.Accent");
        _dropHint.Use(Border.BackgroundProperty, "Mat.AccentSoft");

        _listView = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*"), Margin = PageParts.PageMargin };
        _listView.Children.Add(_title);
        Grid.SetRow(_subtitle, 1);
        _listView.Children.Add(_subtitle);
        var body = new Panel { Children = { _frame, _dropHint } };
        Grid.SetRow(body, 2);
        _listView.Children.Add(body);
        Content = _listView;

        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => _dropHint.IsVisible = false);
        AddHandler(DragDrop.DropEvent, OnDrop);

        _form.Closed += (_, _) => ShowList();
        _form.OpenInEditor += (_, id) => DocumentOpened?.Invoke(this, id);
        _form.Compare += (_, request) => CompareRequested?.Invoke(this, request);
        DataEvents.Changed += (_, change) =>
        {
            if (change.ProjectId == _projectId && Content == _listView)
            {
                Ui.Post(Refresh);
            }
        };
    }

    /// <summary>A document is to be opened in the editor.</summary>
    public event EventHandler<Guid>? DocumentOpened;

    /// <summary>Two versions are to be compared (document, from, to).</summary>
    public event EventHandler<(Guid Document, int From, int To)>? CompareRequested;

    public ListBox List => _frame.List;

    public InfoBar Message => _frame.Message;

    public DocumentForm Form => _form;

    public void ShowWork(Guid? projectId, Guid? documentId)
    {
        if (projectId != _projectId)
        {
            _projectId = projectId;
            ShowList();
        }
        else if (Content == _listView)
        {
            Refresh();
        }

        if (documentId is { } open && Content == _listView)
        {
            _frame.List.SelectedItem = (_frame.List.ItemsSource as IEnumerable<DocumentRow>)?.FirstOrDefault(row => row.Document.Id == open) ?? _frame.List.SelectedItem;
        }
    }

    public void ShowList()
    {
        Content = _listView;
        Refresh();
    }

    public void ShowNew()
    {
        if (_projectId is { } projectId)
        {
            _form.LoadNew(projectId);
            Content = _form;
        }
    }

    public void ShowEdit(Guid documentId, string? tab = null)
    {
        if (DocumentService.Get(documentId) is { } document)
        {
            _form.Load(document, tab);
            Content = _form;
        }
    }

    /// <summary>Imports files into the open project (the picker, a drop, the tray); returns the last imported document.</summary>
    public async Task<Guid?> ImportFilesAsync(IEnumerable<string> paths)
    {
        if (_projectId is not { } projectId)
        {
            return null;
        }

        Guid? last = null;
        var messages = new List<string>();
        var failed = false;
        foreach (var path in paths)
        {
            try
            {
                var bytes = await File.ReadAllBytesAsync(path);
                var result = await Task.Run(() => DocumentService.Import(projectId, Path.GetFileName(path), bytes));
                last = result.Document.Id;
                var notes = result.Notes.Count > 0 ? " " + string.Join(" ", result.Notes) : "";
                messages.Add($"„{result.Document.Title}“ importiert: {Texts.Words(result.Version.Words)}.{notes}");
            }
            catch (Exception exception) when (exception is BusinessException or IOException or UnauthorizedAccessException)
            {
                failed = true;
                messages.Add($"{Path.GetFileName(path)}: {exception.Message}");
            }
        }

        Refresh();
        if (last is { } id)
        {
            _frame.List.SelectedItem = (_frame.List.ItemsSource as IEnumerable<DocumentRow>)?.FirstOrDefault(row => row.Document.Id == id);
        }

        if (messages.Count > 0)
        {
            _frame.Message.Show(string.Join(Environment.NewLine, messages), failed ? last is null ? InfoSeverity.Error : InfoSeverity.Warning : InfoSeverity.Success);
        }

        return last;
    }

    private void Refresh()
    {
        var project = _projectId is { } id ? ProjectService.Get(id) : null;
        _title.Text = project is null ? "Dokumente" : project.Title;
        _subtitle.Text = project is null
            ? "Öffne zuerst ein Projekt unter „Projekte“."
            : string.Join(" · ", new[] { project.Customer, Texts.StatusOf(project.Status), project.Deadline is { } deadline ? $"Abgabe {Texts.Date(deadline)}" : "" }
                .Where(part => part.Length > 0));
        if (project is null)
        {
            _frame.Show(Array.Empty<DocumentRow>());
            _frame.Count.Text = "";
            UpdateActions();
            return;
        }

        var remarks = RemarkService.OpenByDocument(project.Id);
        var search = (_search.Text ?? "").Trim();
        var all = DocumentService.List(project.Id).Select(document => new DocumentRow(document, remarks.GetValueOrDefault(document.Id), project.NormPageCharacters, project.IsWebLinked)).ToList();
        IEnumerable<DocumentRow> shown = all;
        if (search.Length > 0)
        {
            shown = shown.Where(row => row.Document.Title.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                                       || row.Document.FileName.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                                       || row.Document.Notes.Contains(search, StringComparison.CurrentCultureIgnoreCase));
        }

        shown = _filter.SelectedIndex switch
        {
            1 => shown.Where(row => row.OpenRemarks > 0),
            2 => shown.Where(row => row.Document.Kind == DocumentKind.Docx),
            3 => shown.Where(row => row.Document.Kind == DocumentKind.Pdf),
            4 => shown.Where(row => row.Document.Kind == DocumentKind.Text),
            _ => shown,
        };
        shown = _sort.SelectedIndex switch
        {
            1 => shown.OrderBy(row => row.Document.Title, StringComparer.CurrentCultureIgnoreCase),
            2 => shown.OrderByDescending(row => row.Document.Characters),
            _ => shown.OrderByDescending(row => row.Document.UpdateDate),
        };
        var list = shown.ToList();
        _frame.Show(list, row => row.Document.Id);
        _frame.Count.Text = list.Count == all.Count ? $"{all.Count} {(all.Count == 1 ? "Dokument" : "Dokumente")}" : $"{list.Count} von {all.Count} Dokumenten";
        UpdateActions();
    }

    private static Control Row(DocumentRow row)
    {
        var document = row.Document;
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        head.Children.Add(new TextBlock { Text = document.Title, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        head.Children.Add(PageParts.Badge(Texts.KindOf(document.Kind)));
        if (document.IsWebLinked && row.IsProjectWebLinked)
        {
            head.Children.Add(ProjectsPage.WebBadge($"Mit der Website abgeglichen (bis Version {document.WebSyncedVersion})"));
        }
        var text = new StackPanel
        {
            Spacing = 3,
            Children =
            {
                head,
                PageParts.Detail(string.Join(" · ", new[] { document.FileName, $"Version {document.CurrentVersion}", $"zuletzt {Ui.FormatTime(document.UpdateDate)}" }.Where(part => part.Length > 0))),
            },
        };
        var numbers = new StackPanel
        {
            Spacing = 3,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children =
            {
                new TextBlock { Text = Texts.Words(document.Words), FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Right },
                new TextBlock { Text = Texts.NormPages(document.Characters, row.NormPageCharacters), FontSize = MatTokens.Type.FsXs, HorizontalAlignment = HorizontalAlignment.Right }.Themed("MatText.Muted"),
            },
        };
        if (row.OpenRemarks > 0)
        {
            numbers.Children.Add(new TextBlock
            {
                Text = row.OpenRemarks == 1 ? "1 offene Anmerkung" : $"{row.OpenRemarks} offene Anmerkungen",
                FontSize = MatTokens.Type.FsXs,
                HorizontalAlignment = HorizontalAlignment.Right,
            }.Themed("MatText.Muted"));
        }

        return PageParts.Row(PageParts.RowIcon(Texts.IconOf(document.Kind)), text, numbers);
    }

    private void UpdateActions()
    {
        var project = _projectId is { } id ? ProjectService.Get(id) : null;
        var writable = project is { IsArchived: false };
        _importButton.IsEnabled = _newButton.IsEnabled = writable;
        var selected = _frame.List.SelectedItem is DocumentRow;
        _openButton.IsEnabled = _editButton.IsEnabled = selected;
        _deleteButton.IsEnabled = selected && writable;
    }

    private void OpenSelected()
    {
        if (_frame.List.SelectedItem is DocumentRow row)
        {
            DocumentOpened?.Invoke(this, row.Document.Id);
        }
    }

    private async Task ImportAsync()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanOpen: true } storage)
        {
            return;
        }

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Dokumente importieren",
            AllowMultiple = true,
            FileTypeFilter = [DocumentFileType, FilePickerFileTypes.All],
        });
        var paths = files.Select(file => file.TryGetLocalPath()).OfType<string>().ToList();
        if (paths.Count > 0)
        {
            await ImportFilesAsync(paths);
        }
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        var canDrop = _projectId is { } id && ProjectService.Get(id) is { IsArchived: false } && Content == _listView && e.DataTransfer.Contains(DataFormat.File);
        e.DragEffects = canDrop ? DragDropEffects.Copy : DragDropEffects.None;
        _dropHint.IsVisible = canDrop;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        _dropHint.IsVisible = false;
        var paths = e.DataTransfer.TryGetFiles()?.Select(file => file.TryGetLocalPath()).OfType<string>()
            .Where(path => DocumentService.Extensions.Contains(Path.GetExtension(path).ToLowerInvariant())).ToList() ?? [];
        if (paths.Count == 0)
        {
            _frame.Message.Show("Diese Dateien kann KommasKorrektus nicht importieren: Word (.docx), PDF und Text (.txt, .md) gehen.", InfoSeverity.Warning);
            return;
        }

        await ImportFilesAsync(paths);
    }

    internal static readonly FilePickerFileType DocumentFileType = new("Word, PDF, Text") { Patterns = DocumentService.Extensions.Select(extension => "*" + extension).ToList() };

    internal static Task<bool> ConfirmDeleteAsync(Control owner, Document document) =>
        ConfirmDialog.AskAsync(Ui.WindowOf(owner), "Dokument löschen?",
            $"„{document.Title}“ wird mit allen {document.CurrentVersion} Versionen, den Anmerkungen und der Originaldatei gelöscht – mit der Cloud auf all deinen Computern.",
            "Löschen", isDestructive: true);

    /// <summary>A document in the list.</summary>
    public sealed record DocumentRow(Document Document, int OpenRemarks, int NormPageCharacters, bool IsProjectWebLinked = false);
}
