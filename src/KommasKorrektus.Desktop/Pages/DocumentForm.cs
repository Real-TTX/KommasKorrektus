using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MatDesktop;
using KommasKorrektus.Desktop.Controls;
using KommasKorrektus.Desktop.Core.Business;
using KommasKorrektus.Desktop.Core.Models;

namespace KommasKorrektus.Desktop.Pages;

/// <summary>
/// The form of one document in tabs: "Allgemein" (title, notes, the file it came from and what the import had to guess), "Versionen" (<see cref="VersionList"/>)
/// and "Anmerkungen" (<see cref="RemarkList"/>). A new document has only "Allgemein" with a title and an optional text to begin with. Buttons in one row:
/// Speichern, Im Editor öffnen, Zurück … Löschen.
/// </summary>
public sealed class DocumentForm : UserControl
{
    public const string VersionsTab = "versions";
    public const string RemarksTab = "remarks";

    private readonly TextBlock _title = new TextBlock().Themed("MatText.PageTitle");
    private readonly TextBox _name = new();
    private readonly TextBox _notes = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 140 };
    private readonly TextBox _text = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 220, Watermark = "Optional: Text einfügen" };
    private readonly MatFormField _textField;
    private readonly MatFacts _facts = new();
    private readonly InfoBar _importNotes = new();
    private readonly InfoBar _message = new();
    private readonly VersionList _versions = new();
    private readonly RemarkList _remarks = new(compact: false);
    private readonly TabControl _tabs;
    private readonly TabItem _versionsTab;
    private readonly TabItem _remarksTab;
    private readonly Button _saveButton = new() { IsDefault = true };
    private readonly Button _editorButton = PageParts.Button("edit", "Im Editor öffnen");
    private readonly Button _deleteButton = PageParts.DeleteButton();
    private Guid _projectId;
    private Document? _document;

    public DocumentForm()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _textField = PageParts.Field("Text", _text, "Text", "Der Text der ersten Version – oder leer lassen und im Editor schreiben.");
        var general = PageParts.Column(
            _importNotes,
            PageParts.Field("Titel", _name, nameof(DocumentInput.Title)),
            _textField,
            PageParts.Field("Notizen", _notes, nameof(DocumentInput.Notes), "Nur für dich: Absprachen zu diesem Text."),
            _facts);
        _versionsTab = new TabItem { Header = "Versionen", Content = _versions };
        _remarksTab = new TabItem { Header = "Anmerkungen", Content = _remarks };
        _tabs = new TabControl { Margin = new Thickness(0, 8, 0, 0) };
        _tabs.ItemsSource = new[] { new TabItem { Header = "Allgemein", Content = new ScrollViewer { Content = general } }, _versionsTab, _remarksTab };

        _versions.CompareRequested += (_, range) =>
        {
            if (_document is { } document)
            {
                Compare?.Invoke(this, (document.Id, range.From, range.To));
            }
        };
        _remarks.ShowRequested += (_, remark) => OpenInEditor?.Invoke(this, remark.DocumentId);

        _saveButton.Themed("MatButton.Primary");
        _saveButton.Click += (_, _) => Save();

        // The versions and the remarks have their own buttons and save at once: Speichern and Löschen of the document belong to "Allgemein".
        _tabs.SelectionChanged += (_, e) =>
        {
            if (ReferenceEquals(e.Source, _tabs))
            {
                UpdateFormButtons();
            }
        };
        _editorButton.Click += (_, _) =>
        {
            if (_document is { } document)
            {
                OpenInEditor?.Invoke(this, document.Id);
            }
        };
        var back = PageParts.Button("back", "Zurück");
        back.IsCancel = true;
        back.Click += (_, _) => Closed?.Invoke(this, EventArgs.Empty);
        _deleteButton.Click += async (_, _) =>
        {
            if (_document is { } document && await DocumentsPage.ConfirmDeleteAsync(this, document))
            {
                try
                {
                    DocumentService.Delete(document.Id);
                    Closed?.Invoke(this, EventArgs.Empty);
                }
                catch (BusinessException exception)
                {
                    _message.Show(exception.Message, InfoSeverity.Error);
                }
            }
        };

        var page = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto"), Margin = PageParts.PageMargin };
        page.Children.Add(_title);
        _message.Margin = new Thickness(0, 12, 0, 0);
        Grid.SetRow(_message, 1);
        page.Children.Add(_message);
        Grid.SetRow(_tabs, 2);
        page.Children.Add(_tabs);
        var actions = new ActionBar { Margin = new Thickness(0, 14, 0, 0), Children = { _saveButton, _editorButton, back, _deleteButton } };
        Grid.SetRow(actions, 3);
        page.Children.Add(actions);
        Content = page;
    }

    public event EventHandler? Closed;

    public event EventHandler<Guid>? OpenInEditor;

    public event EventHandler<(Guid Document, int From, int To)>? Compare;

    public TextBox TitleBox => _name;

    public TabControl Tabs => _tabs;

    public VersionList Versions => _versions;

    public RemarkList Remarks => _remarks;

    public InfoBar Message => _message;

    /// <summary>A new document of a project: a title and, if wanted, a text to begin with.</summary>
    public void LoadNew(Guid projectId)
    {
        _projectId = projectId;
        _document = null;
        Reset();
        _title.Text = "Neues Dokument";
        _name.Text = "";
        _notes.Text = "";
        _text.Text = "";
        _textField.IsVisible = true;
        _facts.IsVisible = false;
        _importNotes.Hide();
        _versionsTab.IsVisible = _remarksTab.IsVisible = false;
        _editorButton.IsVisible = false;
        _saveButton.Content = new IconLabel { Icon = "plus", Text = "Anlegen" };
        _tabs.SelectedIndex = 0;
        UpdateFormButtons();
        Dispatcher.UIThread.Post(() => _name.Focus(), DispatcherPriority.Loaded);
    }

    public void Load(Document document, string? tab = null)
    {
        _projectId = document.ProjectId;
        _document = document;
        Reset();
        _title.Text = document.Title;
        _name.Text = document.Title;
        _notes.Text = document.Notes;
        _textField.IsVisible = false;
        _facts.IsVisible = true;
        var latest = DocumentService.Versions(document.Id).LastOrDefault();
        var project = ProjectService.Get(document.ProjectId);
        _facts.Facts =
        [
            new MatFact("Herkunft", document.FileName.Length > 0 ? $"{document.FileName} ({Texts.KindOf(document.Kind)})" : "Hier geschrieben"),
            new MatFact("Aktuell", latest is null ? "–" : $"{Texts.VersionName(latest)}{(latest.IsClosed ? "" : " (in Arbeit)")}"),
            new MatFact("Umfang", $"{Texts.Words(document.Words)} · {Texts.NormPages(document.Characters, project?.NormPageCharacters ?? 1800)}"),
            new MatFact("Angelegt", Ui.FormatDateTime(document.CreateDate)),
        ];
        if (document.ImportNotes.Length > 0)
        {
            _importNotes.Show(document.ImportNotes, InfoSeverity.Info);
        }
        else
        {
            _importNotes.Hide();
        }

        _versions.ShowDocument(document.Id);
        _remarks.ShowDocument(document.Id);
        _versionsTab.IsVisible = _remarksTab.IsVisible = true;
        _editorButton.IsVisible = true;
        _saveButton.Content = new IconLabel { Icon = "save", Text = "Speichern" };
        _saveButton.IsEnabled = _deleteButton.IsEnabled = project is { IsArchived: false };
        _tabs.SelectedIndex = tab switch { VersionsTab => 1, RemarksTab => 2, _ => 0 };
        UpdateFormButtons();
    }

    private void UpdateFormButtons()
    {
        var onGeneral = _tabs.SelectedIndex <= 0;
        _saveButton.IsVisible = onGeneral;
        _deleteButton.IsVisible = _document is not null && onGeneral;
    }

    private void Reset()
    {
        _message.Hide();
        _saveButton.IsEnabled = true;
        FormErrors.ShowError(this, null, "");
    }

    private void Save()
    {
        try
        {
            FormErrors.ShowError(this, null, "");
            _message.Hide();
            if (_document is null)
            {
                var created = DocumentService.Create(_projectId, _name.Text ?? "", _text.Text);
                if (!string.IsNullOrWhiteSpace(_notes.Text))
                {
                    DocumentService.Update(created.Id, new DocumentInput(created.Title, _notes.Text ?? ""));
                }

                OpenInEditor?.Invoke(this, created.Id);
                return;
            }

            _document = DocumentService.Update(_document.Id, new DocumentInput(_name.Text ?? "", _notes.Text ?? ""));
            _title.Text = _document.Title;
            _message.Show("Gespeichert.", InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            _tabs.SelectedIndex = 0;
            Dispatcher.UIThread.Post(() =>
            {
                if (!FormErrors.ShowError(this, exception.Field, exception.Message))
                {
                    _message.Show(exception.Message, InfoSeverity.Error);
                }
            }, DispatcherPriority.Loaded);
        }
    }
}
