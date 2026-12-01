using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using MatDesktop;
using KommasKorrektus.Desktop.Core.Business;
using KommasKorrektus.Desktop.Core.Infrastructure;
using KommasKorrektus.Desktop.Core.Models;
using KommasKorrektus.Desktop.Dialogs;

namespace KommasKorrektus.Desktop.Controls;

/// <summary>
/// The versions of a document, newest first (toolbar: kind; actions: Mit Vorgänger vergleichen, Durchgang abschließen, Datei vom Kunden …, Wiederherstellen).
/// A version is a pass over the text: the editor's saves go into the version in work until the pass is closed; a file the customer sent back is a version
/// of its own (the next round). Nothing is ever deleted.
/// </summary>
public sealed class VersionList : UserControl
{
    private readonly ComboBox _filter = PageParts.Choice("Anzeige", ["Alle Versionen", "Abgeschlossene Durchgänge", "Dateien vom Kunden"], 220);
    private readonly ListFrame _frame = new(margin: new Thickness(0, 12, 0, 0));
    private readonly Button _compareButton = PageParts.Button("copy", "Mit Vorgänger vergleichen", "MatButton.Primary");
    private readonly Button _closeButton = PageParts.Button("check-circle", "Durchgang abschließen");
    private readonly Button _customerButton = PageParts.Button("upload", "Datei vom Kunden …");
    private readonly Button _restoreButton = PageParts.Button("restore", "Wiederherstellen");
    private Guid? _documentId;

    public VersionList()
    {
        _frame.AddTools(_filter);
        _filter.SelectionChanged += (_, _) => Refresh();
        _frame.Rows<DocumentVersion>(Row);
        Avalonia.Automation.AutomationProperties.SetName(_frame.List, "Versionen");
        _frame.List.SelectionChanged += (_, _) => UpdateActions();
        _frame.List.DoubleTapped += (_, _) => CompareSelected();
        _compareButton.Click += (_, _) => CompareSelected();
        _closeButton.Click += (_, _) => Run(() =>
        {
            var closed = DocumentService.ClosePass(_documentId!.Value);
            return $"Version {closed.Number} ist abgeschlossen. Die nächste Änderung beginnt Version {closed.Number + 1}.";
        });
        _customerButton.Click += async (_, _) => await AddCustomerFileAsync();
        _restoreButton.Click += async (_, _) =>
        {
            if (_frame.List.SelectedItem is not DocumentVersion version
                || !await ConfirmDialog.AskAsync(Ui.WindowOf(this), $"Version {version.Number} wiederherstellen?",
                    $"Der Text von Version {version.Number} wird zur neuen, neuesten Version. Alle Versionen dazwischen bleiben erhalten.", "Wiederherstellen"))
            {
                return;
            }

            Run(() => $"Version {version.Number} ist jetzt Version {DocumentService.Restore(_documentId!.Value, version.Number).Number}.");
        };
        _frame.Actions.Children.AddRange([_compareButton, _closeButton, _customerButton, _restoreButton]);
        Content = _frame;

        DataEvents.Changed += (_, change) =>
        {
            if (change.Kind is EntityKind.Version or EntityKind.Document && change.Id == _documentId)
            {
                Ui.Post(Refresh);
            }
        };
    }

    /// <summary>Two versions are to be compared (from, to).</summary>
    public event EventHandler<(int From, int To)>? CompareRequested;

    public ListBox List => _frame.List;

    public InfoBar Message => _frame.Message;

    public void ShowDocument(Guid? documentId)
    {
        _documentId = documentId;
        _frame.Message.Hide();
        Refresh();
    }

    public void Refresh()
    {
        var all = _documentId is { } id && DocumentService.Get(id) is not null ? DocumentService.Versions(id) : [];
        var rows = all.Where(version => _filter.SelectedIndex switch
            {
                1 => version.IsClosed && version.Origin is VersionOrigin.Manual or VersionOrigin.Import,
                2 => version.Origin == VersionOrigin.Upload,
                _ => true,
            })
            .OrderByDescending(version => version.Number).ToList();
        _frame.Show(rows, version => version.Id);
        _frame.Count.Text = all.Count == 1 ? "1 Version" : $"{all.Count} Versionen";
        UpdateActions();
    }

    private static Control Row(DocumentVersion version)
    {
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        head.Children.Add(new TextBlock { Text = $"Version {version.Number}", FontWeight = FontWeight.SemiBold });
        if (version.Label.Length > 0)
        {
            head.Children.Add(new TextBlock { Text = version.Label, TextTrimming = TextTrimming.CharacterEllipsis });
        }

        head.Children.Add(PageParts.Badge(version.IsClosed ? Texts.OriginOf(version.Origin) : "In Arbeit", soft: version.IsClosed));
        var text = new StackPanel
        {
            Spacing = 3,
            Children =
            {
                head,
                PageParts.Detail($"{Ui.FormatDateTime(version.UpdateDate)} · {Texts.Words(version.Words)} · {Texts.Delta(version.WordsAdded, version.WordsChanged, version.WordsRemoved)}"),
            },
        };
        if (version.Comment.Length > 0)
        {
            text.Children.Add(PageParts.Detail(Texts.Short(version.Comment, 140)));
        }

        var icon = version.Origin switch
        {
            VersionOrigin.Upload => "upload",
            VersionOrigin.Import => "file",
            VersionOrigin.Restore => "restore",
            _ => version.IsClosed ? "check-circle" : "edit",
        };
        return PageParts.Row(PageParts.RowIcon(icon, 36), text);
    }

    private void UpdateActions()
    {
        var versions = _frame.List.ItemsSource as IEnumerable<DocumentVersion> ?? [];
        var selected = _frame.List.SelectedItem as DocumentVersion;
        var writable = _documentId is { } id && DocumentService.Get(id) is { } document && ProjectService.Get(document.ProjectId) is { IsArchived: false };
        var latest = _documentId is { } documentId && DocumentService.Get(documentId) is not null ? DocumentService.Versions(documentId).LastOrDefault() : null;
        _compareButton.IsEnabled = selected is { Number: > 1 };
        _closeButton.IsEnabled = writable && latest is { IsClosed: false };
        _customerButton.IsEnabled = writable;
        _restoreButton.IsEnabled = writable && selected is not null && selected.Number != latest?.Number;
        _ = versions;
    }

    private void CompareSelected()
    {
        if (_frame.List.SelectedItem is DocumentVersion { Number: > 1 } version)
        {
            CompareRequested?.Invoke(this, (version.Number - 1, version.Number));
        }
    }

    private async Task AddCustomerFileAsync()
    {
        if (_documentId is not { } documentId || TopLevel.GetTopLevel(this)?.StorageProvider is not { CanOpen: true } storage)
        {
            return;
        }

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Datei vom Kunden als neue Version",
            AllowMultiple = false,
            FileTypeFilter = [Pages.DocumentsPage.DocumentFileType],
        });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path)
        {
            return;
        }

        try
        {
            var bytes = await File.ReadAllBytesAsync(path);
            var result = await Task.Run(() => DocumentService.AddCustomerFile(documentId, Path.GetFileName(path), bytes));
            var notes = result.Notes.Count > 0 ? " " + string.Join(" ", result.Notes) : "";
            _frame.Message.Show($"Die Datei ist jetzt Version {result.Version.Number}: {Texts.Delta(result.Version.WordsAdded, result.Version.WordsChanged, result.Version.WordsRemoved)} gegenüber der Version davor.{notes}",
                InfoSeverity.Success);
            Refresh();
        }
        catch (Exception exception) when (exception is BusinessException or IOException or UnauthorizedAccessException)
        {
            _frame.Message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    private void Run(Func<string> action)
    {
        try
        {
            _frame.Message.Show(action(), InfoSeverity.Success);
            Refresh();
        }
        catch (BusinessException exception)
        {
            _frame.Message.Show(exception.Message, InfoSeverity.Error);
        }
    }
}
