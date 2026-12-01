using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MatDesktop;
using KommasKorrektus.Desktop.Core.Business;
using KommasKorrektus.Desktop.Core.Infrastructure;
using KommasKorrektus.Desktop.Core.Models;
using KommasKorrektus.Desktop.Dialogs;

namespace KommasKorrektus.Desktop.Controls;

/// <summary>
/// The style sheet (Stilblatt) of a project: a list of names, spellings, terms and rules (toolbar: search, kind; actions: Neuer Eintrag, Bearbeiten …
/// Löschen) and the form of one entry (Speichern, Zurück … Löschen). The same control sits in the form of a project and in the panel of the editor
/// (<paramref name="compact"/>), several at a time. The names of characters and places are what the check holds the text to.
/// </summary>
public sealed class StyleSheetPanel : UserControl
{
    private readonly bool _compact;
    private readonly TextBox _search;
    private readonly ComboBox _category;
    private readonly ListFrame _frame;
    private readonly Button _newButton;
    private readonly Button _editButton;
    private readonly Button _deleteButton;
    private readonly ComboBox _entryCategory = new() { MinWidth = 200, ItemsSource = Texts.Categories.Select(Texts.CategoryOf).ToList() };
    private readonly TextBox _term = new();
    private readonly TextBox _decision = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 60 };
    private readonly TextBox _note = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 60 };
    private readonly InfoBar _formMessage = new();
    private readonly Button _entryDelete = PageParts.DeleteButton();
    private readonly Control _form;
    private Guid? _projectId;
    private StyleEntry? _entry;

    public StyleSheetPanel(bool compact)
    {
        _compact = compact;
        _search = PageParts.SearchBox("Stilblatt durchsuchen", compact ? 170 : 240);
        _category = PageParts.Choice("Art", new[] { "Alle Arten" }.Concat(Texts.Categories.Select(Texts.CategoryOf)), compact ? 120 : 170);
        _frame = new ListFrame(intro: compact ? null : "Wie Namen, Wörter und Regeln in diesem Projekt geschrieben werden. Die Prüfung im Editor findet Namen von Figuren und Orten, die um einen Buchstaben abweichen.",
            margin: new Thickness(0, 12, 0, 0));
        _frame.AddTools(_search, _category);
        _search.TextChanged += (_, _) => Refresh();
        _category.SelectionChanged += (_, _) => Refresh();
        _frame.Rows<StyleEntry>(Row);
        _frame.SetEmpty("list", "Das Stilblatt ist leer", "Halte fest, wie Namen und Wörter geschrieben werden – dann bleibt das ganze Manuskript einheitlich.");
        Avalonia.Automation.AutomationProperties.SetName(_frame.List, "Stilblatt");
        _frame.List.SelectionChanged += (_, _) => UpdateActions();
        _frame.List.DoubleTapped += (_, _) => EditSelected();

        _newButton = compact ? PageParts.Button("plus", "Neu", "MatButton.Primary") : PageParts.Button("plus", "Neuer Eintrag", "MatButton.Primary");
        _newButton.Click += (_, _) => ShowEntry(null);
        _editButton = PageParts.Button("edit", "Bearbeiten");
        _editButton.Click += (_, _) => EditSelected();
        _deleteButton = PageParts.DeleteButton();
        _deleteButton.Click += async (_, _) =>
        {
            if (_frame.List.SelectedItem is StyleEntry entry && await ConfirmDeleteAsync(entry))
            {
                Delete(entry, _frame.Message);
            }
        };
        _frame.Actions.Children.AddRange([_newButton, _editButton, _deleteButton]);
        _form = BuildForm();
        Content = _frame;

        DataEvents.Changed += (_, change) =>
        {
            if (change.Kind == EntityKind.Project && change.ProjectId == _projectId && Content == _frame)
            {
                Ui.Post(Refresh);
            }
        };
    }

    public ListBox List => _frame.List;

    public TextBox TermBox => _term;

    /// <summary>Shows the style sheet of a project (null: nothing).</summary>
    public void ShowProject(Guid? projectId)
    {
        _projectId = projectId;
        Content = _frame;
        _frame.Message.Hide();
        Refresh();
    }

    /// <summary>A new entry, with a word to begin with (a word chosen in the editor).</summary>
    public void ShowNew(string? term = null, StyleCategory category = StyleCategory.Spelling)
    {
        ShowEntry(null);
        _term.Text = term ?? "";
        _entryCategory.SelectedIndex = (int)category;
    }

    private void Refresh()
    {
        var project = _projectId is { } id ? ProjectService.Get(id) : null;
        var search = (_search.Text ?? "").Trim();
        var all = project?.StyleSheet ?? [];
        var rows = all.Where(entry => _category.SelectedIndex <= 0 || entry.Category == (StyleCategory)(_category.SelectedIndex - 1))
            .Where(entry => search.Length == 0 || entry.Term.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                                               || entry.Decision.Contains(search, StringComparison.CurrentCultureIgnoreCase))
            .OrderBy(entry => entry.Category).ThenBy(entry => entry.Term, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        _frame.Show(rows, entry => entry.Id);
        _frame.Count.Text = rows.Count == all.Count ? $"{all.Count} {(all.Count == 1 ? "Eintrag" : "Einträge")}" : $"{rows.Count} von {all.Count}";
        _newButton.IsEnabled = project is { IsArchived: false };
        UpdateActions();
    }

    private Control Row(StyleEntry entry)
    {
        var text = new StackPanel { Spacing = 2 };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        head.Children.Add(new TextBlock { Text = entry.Term, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        head.Children.Add(PageParts.Badge(Texts.CategoryOf(entry.Category)));
        text.Children.Add(head);
        var detail = string.Join(" · ", new[] { entry.Decision, entry.Note }.Where(part => part.Length > 0));
        if (detail.Length > 0)
        {
            text.Children.Add(PageParts.Detail(Texts.Short(detail, _compact ? 60 : 140)));
        }

        var icon = entry.Category switch { StyleCategory.Character => "user", StyleCategory.Place => "compass", StyleCategory.Rule => "list-checks", _ => "type" };
        return _compact ? text : PageParts.Row(PageParts.RowIcon(icon, 36), text);
    }

    private void UpdateActions()
    {
        var writable = _projectId is { } id && ProjectService.Get(id) is { IsArchived: false };
        _editButton.IsEnabled = _deleteButton.IsEnabled = writable && _frame.List.SelectedItem is StyleEntry;
    }

    private void EditSelected()
    {
        if (_frame.List.SelectedItem is StyleEntry entry && _projectId is { } id && ProjectService.Get(id) is { IsArchived: false })
        {
            ShowEntry(entry);
        }
    }

    private void ShowEntry(StyleEntry? entry)
    {
        _entry = entry;
        _formMessage.Hide();
        FormErrors.ShowError(_form, null, "");
        _entryCategory.SelectedIndex = (int)(entry?.Category ?? StyleCategory.Spelling);
        _term.Text = entry?.Term ?? "";
        _decision.Text = entry?.Decision ?? "";
        _note.Text = entry?.Note ?? "";
        _entryDelete.IsVisible = entry is not null;
        Content = _form;
        Dispatcher.UIThread.Post(() => _term.Focus(), DispatcherPriority.Loaded);
    }

    private Control BuildForm()
    {
        var save = PageParts.Button("save", "Speichern", "MatButton.Primary");
        save.IsDefault = true;
        save.Click += (_, _) => SaveEntry();
        var back = PageParts.Button("back", "Zurück");
        back.Click += (_, _) => ShowProject(_projectId);
        _entryDelete.Click += async (_, _) =>
        {
            if (_entry is { } entry && await ConfirmDeleteAsync(entry) && Delete(entry, _formMessage))
            {
                ShowProject(_projectId);
            }
        };

        var fields = new StackPanel
        {
            MaxWidth = 560,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 12, 0, 0),
            Children =
            {
                _formMessage,
                PageParts.Field("Art", _entryCategory, nameof(StyleEntry.Category), "Figuren und Orte prüft der Editor Buchstabe für Buchstabe."),
                PageParts.Field("Eintrag", _term, nameof(StyleEntry.Term), "Der Name, das Wort oder die Regel, wie es geschrieben wird."),
                PageParts.Field("Festlegung", _decision, nameof(StyleEntry.Decision), "z. B. „immer mit Bindestrich“, „nicht: Mayer“"),
                PageParts.Field("Notiz", _note, nameof(StyleEntry.Note)),
                new ActionBar { Margin = new Thickness(0, 8, 0, 0), Children = { save, back, _entryDelete } },
            },
        };
        return new ScrollViewer { Content = fields };
    }

    private void SaveEntry()
    {
        if (_projectId is not { } projectId)
        {
            return;
        }

        try
        {
            FormErrors.ShowError(_form, null, "");
            _formMessage.Hide();
            var saved = ProjectService.SaveStyleEntry(projectId, (_entry ?? new StyleEntry()) with
            {
                Category = (StyleCategory)Math.Max(0, _entryCategory.SelectedIndex),
                Term = _term.Text ?? "",
                Decision = _decision.Text ?? "",
                Note = _note.Text ?? "",
            });
            ShowProject(projectId);
            _frame.List.SelectedItem = (_frame.List.ItemsSource as IEnumerable<StyleEntry>)?.FirstOrDefault(entry => entry.Id == saved.Id);
            Saved?.Invoke(this, EventArgs.Empty);
        }
        catch (BusinessException exception)
        {
            if (!FormErrors.ShowError(_form, exception.Field, exception.Message))
            {
                _formMessage.Show(exception.Message, InfoSeverity.Error);
            }
        }
    }

    /// <summary>An entry was saved (the editor checks the text again).</summary>
    public event EventHandler? Saved;

    private bool Delete(StyleEntry entry, InfoBar message)
    {
        if (_projectId is not { } projectId)
        {
            return false;
        }

        try
        {
            ProjectService.DeleteStyleEntry(projectId, entry.Id);
            Refresh();
            Saved?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch (BusinessException exception)
        {
            message.Show(exception.Message, InfoSeverity.Error);
            return false;
        }
    }

    private Task<bool> ConfirmDeleteAsync(StyleEntry entry) =>
        ConfirmDialog.AskAsync(Ui.WindowOf(this), "Eintrag löschen?", $"„{entry.Term}“ wird aus dem Stilblatt gelöscht.", "Löschen", isDestructive: true);
}
