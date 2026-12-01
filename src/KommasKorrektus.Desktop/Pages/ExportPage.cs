using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using MatDesktop;
using KommasKorrektus.Desktop.Controls;
using KommasKorrektus.Desktop.Core.Business;
using KommasKorrektus.Desktop.Core.Infrastructure;
using KommasKorrektus.Desktop.Core.Models;

namespace KommasKorrektus.Desktop.Pages;

/// <summary>
/// "Exportieren" of the open document: the versions (from, to), the format (Word with tracked changes in the author's own file, clean Word, the PDF proof sheet,
/// both texts side by side, a clean PDF, plain text) and – for Word with changes – whether the open remarks go in as comments. "Exportieren …" asks where to
/// save the file; "Ordner öffnen" shows it.
/// </summary>
public sealed class ExportPage : UserControl, IWorkPage
{
    private static readonly IReadOnlyList<FormatChoice> Formats =
    [
        new(ExportFormat.DocxTracked, "file-text", "Word mit Änderungen", "In der Originaldatei der Autorin, Formatierung unverändert: jede Änderung als Überarbeitung, die sie in Word annimmt oder ablehnt."),
        new(ExportFormat.DocxClean, "file-text", "Word, bereinigt", "Der neue Text ohne Markierungen, im Layout der Originaldatei."),
        new(ExportFormat.PdfChanges, "file", "PDF-Korrekturfahne", "Ein Text: Gestrichenes rot durchgestrichen, Neues grün unterstrichen."),
        new(ExportFormat.PdfSideBySide, "copy", "PDF alt und neu nebeneinander", "Absatz für Absatz, links die Ausgangs-, rechts die Zielversion."),
        new(ExportFormat.PdfClean, "file", "PDF, bereinigt", "Der neue Text als PDF."),
        new(ExportFormat.Text, "type", "Text", "Der neue Text als einfache Textdatei (UTF-8)."),
    ];

    private readonly TextBlock _title = PageParts.Title("Exportieren");
    private readonly ComboBox _from = new() { MinWidth = 260 };
    private readonly ComboBox _to = new() { MinWidth = 260 };
    private readonly ListBox _formats = new();
    private readonly CheckBox _withRemarks = new() { Content = "Offene Anmerkungen als Word-Kommentare mitgeben", IsChecked = true };
    private readonly TextBlock _author = new TextBlock { TextWrapping = TextWrapping.Wrap }.Themed("MatText.Muted");
    private readonly InfoBar _message = new();
    private readonly Button _exportButton = PageParts.Button("download", "Exportieren …", "MatButton.Primary");
    private readonly Button _folderButton = PageParts.Button("folder-open", "Ordner öffnen");
    private readonly Control _emptyView;
    private readonly Control _formView;
    private Guid? _documentId;
    private string? _lastFolder;

    public ExportPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _formats.Theme = Ui.Theme("MatList");
        _formats.ItemContainerTheme = Ui.Theme("MatChoiceRow");
        _formats.ItemsSource = Formats;
        _formats.SelectedIndex = 0;
        _formats.ItemTemplate = new FuncDataTemplate<FormatChoice>((choice, _) => choice is null ? new Panel() : new DockPanel
        {
            Margin = new Thickness(0, 4),
            Children =
            {
                new MatIcon { Icon = choice.Icon, Size = 18, Margin = new Thickness(0, 2, 12, 0), VerticalAlignment = VerticalAlignment.Top }.Use(MatIcon.ForegroundProperty, "Mat.AccentText"),
                new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        new TextBlock { Text = choice.Name, FontWeight = FontWeight.SemiBold },
                        new TextBlock { Text = choice.Description, TextWrapping = TextWrapping.Wrap }.Themed("MatText.Muted"),
                    },
                },
            },
        });
        AutomationProperties.SetName(_formats, "Format");
        AutomationProperties.SetName(_from, "Änderungen seit Version");
        AutomationProperties.SetName(_to, "Bis Version");
        _formats.SelectionChanged += (_, _) => UpdateForm();
        _from.SelectionChanged += (_, _) => UpdateForm();
        _to.SelectionChanged += (_, _) => UpdateForm();
        _exportButton.Click += async (_, _) => await ExportAsync();
        _folderButton.IsEnabled = false;
        _folderButton.Click += (_, _) =>
        {
            if (_lastFolder is not null)
            {
                Ui.OpenExternal(_lastFolder);
            }
        };

        var form = new StackPanel
        {
            MaxWidth = 720,
            HorizontalAlignment = HorizontalAlignment.Left,
            Children =
            {
                _message,
                PageParts.Field("Änderungen seit", _from, nameof(ExportRequest.FromVersion), "Die Ausgangsversion: was danach geändert wurde, wird markiert."),
                PageParts.Field("bis", _to, nameof(ExportRequest.ToVersion), "Die Zielversion: ihr Text ist der neue."),
                PageParts.Field("Format", _formats),
                _withRemarks,
                _author,
                new ActionBar { Margin = new Thickness(0, 16, 0, 0), Children = { _exportButton, _folderButton } },
            },
        };
        _withRemarks.Margin = new Thickness(0, 4, 0, 6);
        var page = new DockPanel { Margin = PageParts.PageMargin };
        DockPanel.SetDock(_title, Dock.Top);
        page.Children.Add(_title);
        page.Children.Add(new ScrollViewer { Content = form, Margin = new Thickness(0, 8, 0, 0) });
        _formView = page;
        _emptyView = new StackPanel
        {
            Margin = PageParts.PageMargin,
            Children = { PageParts.Title("Exportieren"), PageParts.Intro("Öffne ein Dokument unter „Dokumente“: hier exportierst du es dann als Word mit Änderungen, Korrekturfahne oder Text.") },
        };
        Content = _emptyView;
        DataEvents.Changed += (_, change) =>
        {
            if (change.Kind is EntityKind.Version && change.Id == _documentId)
            {
                Ui.Post(() => Show(_documentId, null, null));
            }
        };
    }

    public ListBox FormatList => _formats;

    public InfoBar Message => _message;

    public void ShowWork(Guid? projectId, Guid? documentId)
    {
        if (documentId != _documentId)
        {
            Show(documentId, null, null);
        }
    }

    /// <summary>The form for a document, with the versions to begin with (null: from the start of the round to the newest version).</summary>
    public void Show(Guid? documentId, int? from, int? to)
    {
        _documentId = documentId;
        var document = documentId is { } id ? DocumentService.Get(id) : null;
        var versions = document is null ? [] : DocumentService.Versions(document.Id);
        if (document is null || versions.Count == 0)
        {
            Content = _emptyView;
            return;
        }

        var toNumber = to ?? versions[^1].Number;
        var fromNumber = from ?? DocumentService.RoundStart(document.Id, toNumber);
        var items = versions.Select(version => new VersionChoice(version.Number, Texts.VersionName(version))).ToList();
        _from.ItemsSource = items;
        _to.ItemsSource = items.ToList();
        _from.SelectedItem = items.FirstOrDefault(item => item.Number == fromNumber) ?? items[0];
        _to.SelectedItem = ((IEnumerable<VersionChoice>)_to.ItemsSource).FirstOrDefault(item => item.Number == toNumber) ?? items[^1];
        _title.Text = $"Exportieren · {document.Title}";
        _message.Hide();
        Content = _formView;
        UpdateForm();
    }

    private void UpdateForm()
    {
        var format = (_formats.SelectedItem as FormatChoice)?.Format ?? ExportFormat.DocxTracked;
        _withRemarks.IsVisible = format == ExportFormat.DocxTracked;
        var openRemarks = _documentId is { } id && DocumentService.Get(id) is not null ? RemarkService.List(id).Count(remark => !remark.IsDone && remark.Source.Length == 0) : 0;
        _withRemarks.Content = openRemarks == 1 ? "Die offene Anmerkung als Word-Kommentar mitgeben" : $"Die {openRemarks} offenen Anmerkungen als Word-Kommentare mitgeben";
        _withRemarks.IsEnabled = openRemarks > 0;
        _author.IsVisible = format is ExportFormat.DocxTracked;
        _author.Text = $"Als Autor der Änderungen steht „{SettingsService.AuthorName}“ in Word (Einstellungen › Allgemein).";
        _exportButton.IsEnabled = _from.SelectedItem is VersionChoice from && _to.SelectedItem is VersionChoice to && from.Number <= to.Number;
    }

    private async Task ExportAsync()
    {
        if (_documentId is not { } documentId || _from.SelectedItem is not VersionChoice from || _to.SelectedItem is not VersionChoice to
            || _formats.SelectedItem is not FormatChoice format || TopLevel.GetTopLevel(this)?.StorageProvider is not { CanSave: true } storage)
        {
            return;
        }

        (Ui.WindowOf(this) as MainWindow)?.SaveAll();
        var request = new ExportRequest(documentId, from.Number, to.Number, format.Format, _withRemarks.IsChecked == true);
        ExportResult preview;
        try
        {
            preview = await Task.Run(() => ExportService.Export(request));
        }
        catch (BusinessException exception)
        {
            if (!FormErrors.ShowError(this, exception.Field, exception.Message))
            {
                _message.Show(exception.Message, InfoSeverity.Error);
            }

            return;
        }

        var extension = ExportService.ExtensionOf(format.Format);
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export speichern",
            SuggestedFileName = preview.FileName,
            DefaultExtension = extension.TrimStart('.'),
            FileTypeChoices = [new FilePickerFileType(format.Name) { Patterns = ["*" + extension] }],
        });
        if (file?.TryGetLocalPath() is not { } path)
        {
            return;
        }

        try
        {
            await File.WriteAllBytesAsync(path, preview.Bytes);
            _lastFolder = Path.GetDirectoryName(path);
            _folderButton.IsEnabled = _lastFolder is not null;
            _message.Show($"Gespeichert: {Path.GetFileName(path)} ({Ui.FormatSize(preview.Bytes.LongLength)}).", InfoSeverity.Success);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _message.Show($"Die Datei ließ sich nicht schreiben: {exception.Message}", InfoSeverity.Error);
        }
    }

    private sealed record FormatChoice(ExportFormat Format, string Icon, string Name, string Description);

    private sealed record VersionChoice(int Number, string Name)
    {
        public override string ToString() => Name;
    }
}
