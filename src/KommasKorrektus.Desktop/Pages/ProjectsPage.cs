using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MatDesktop;
using KommasKorrektus.Desktop.Controls;
using KommasKorrektus.Desktop.Core.Business;
using KommasKorrektus.Desktop.Core.Infrastructure;
using KommasKorrektus.Desktop.Core.Models;
using KommasKorrektus.Desktop.Dialogs;

namespace KommasKorrektus.Desktop.Pages;

/// <summary>
/// "Projekte": the list (toolbar above it: search, status, sort; actions below it: Neues Projekt, Öffnen, Bearbeiten … Löschen) and the form of one project
/// (<see cref="ProjectForm"/>). Opening a project hands it to the main window (<see cref="ProjectOpened"/>): its documents come up.
/// </summary>
public sealed class ProjectsPage : UserControl
{
    private readonly TextBox _search = PageParts.SearchBox("Projekte suchen");
    private readonly ComboBox _statusFilter = PageParts.Choice("Status", ["Aktive Projekte", "Offen", "In Arbeit", "Beim Kunden", "Fertig", "Archiviert", "Alle Projekte"]);
    private readonly ComboBox _sort = PageParts.Choice("Sortierung", ["Zuletzt bearbeitet", "Nach Titel", "Nach Abgabetermin"], 200);
    private readonly ListFrame _frame = new("Projekte",
        "Deine Lektorate: ein Projekt hält die Dokumente eines Kunden, das Stilblatt und deine Notizen. Kunden, Arbeitszeit und Rechnungen führst du auf der Website von KommasKorrektus.");
    private readonly Button _openButton = PageParts.Button("folder-open", "Öffnen");
    private readonly Button _editButton = PageParts.Button("edit", "Bearbeiten");
    private readonly Button _deleteButton = PageParts.DeleteButton();
    private readonly ProjectForm _form = new();
    private Guid? _currentProject;

    public ProjectsPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _frame.AddTools(_search, _statusFilter, _sort);
        _search.TextChanged += (_, _) => Refresh(_currentProject);
        _statusFilter.SelectionChanged += (_, _) => Refresh(_currentProject);
        _sort.SelectionChanged += (_, _) => Refresh(_currentProject);
        _frame.Rows<ProjectRow>(Row);
        _frame.SetEmpty("briefcase", "Noch kein Projekt", "Leg ein Projekt an, importiere ein Manuskript und leg los.");
        AutomationNamed(_frame.List, "Projekte");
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

        var newButton = PageParts.Button("plus", "Neues Projekt", "MatButton.Primary");
        newButton.Click += (_, _) => ShowNew();
        _openButton.Click += (_, _) => OpenSelected();
        _editButton.Click += (_, _) =>
        {
            if (_frame.List.SelectedItem is ProjectRow row)
            {
                ShowEdit(row.Project.Id);
            }
        };
        _deleteButton.Click += async (_, _) =>
        {
            if (_frame.List.SelectedItem is ProjectRow row && await ConfirmDeleteAsync(this, row.Project))
            {
                Run(() => ProjectService.Delete(row.Project.Id), "Das Projekt wurde gelöscht.");
            }
        };
        _frame.Actions.Children.AddRange([newButton, _openButton, _editButton, _deleteButton]);

        _form.Closed += (_, saved) =>
        {
            ShowList();
            if (saved is { } id)
            {
                _frame.List.SelectedItem = (_frame.List.ItemsSource as IEnumerable<ProjectRow>)?.FirstOrDefault(row => row.Project.Id == id);
            }
        };
        _form.Created += (_, id) => ProjectOpened?.Invoke(this, id);
        Content = _frame;
        DataEvents.Changed += (_, change) =>
        {
            if (Content == _frame)
            {
                Ui.Post(() => Refresh(_currentProject));
            }
        };
        Refresh(null);
    }

    /// <summary>A project is to be opened (double click, "Öffnen", a new one after it was created).</summary>
    public event EventHandler<Guid>? ProjectOpened;

    public ListBox List => _frame.List;

    public ProjectForm Form => _form;

    public InfoBar Message => _frame.Message;

    public void ShowNew()
    {
        _form.Load(null);
        Content = _form;
    }

    public void ShowEdit(Guid id, string? tab = null)
    {
        if (ProjectService.Get(id) is { } project)
        {
            _form.Load(project, tab);
            Content = _form;
        }
    }

    public void ShowList()
    {
        Content = _frame;
        Refresh(_currentProject);
    }

    /// <summary>Lists the projects again; <paramref name="currentProject"/> is the open one (marked and chosen).</summary>
    public void Refresh(Guid? currentProject)
    {
        _currentProject = currentProject;
        var search = (_search.Text ?? "").Trim();
        var rows = ProjectService.List().Select(project => new ProjectRow(project, ProjectService.Summarize(project.Id), project.Id == currentProject)).ToList();
        IEnumerable<ProjectRow> shown = rows;
        if (search.Length > 0)
        {
            shown = shown.Where(row => row.Project.Title.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                                       || row.Project.Customer.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                                       || row.Project.Description.Contains(search, StringComparison.CurrentCultureIgnoreCase));
        }

        shown = _statusFilter.SelectedIndex switch
        {
            0 => shown.Where(row => row.Project.Status is not (ProjectStatus.Done or ProjectStatus.Archived)),
            >= 1 and <= 5 => shown.Where(row => row.Project.Status == (ProjectStatus)(_statusFilter.SelectedIndex - 1)),
            _ => shown,
        };
        shown = _sort.SelectedIndex switch
        {
            1 => shown.OrderBy(row => row.Project.Title, StringComparer.CurrentCultureIgnoreCase),
            2 => shown.OrderBy(row => row.Project.Deadline ?? DateOnly.MaxValue).ThenBy(row => row.Project.Title, StringComparer.CurrentCultureIgnoreCase),
            _ => shown.OrderByDescending(row => row.IsOpen).ThenByDescending(row => row.Summary.LastWork),
        };

        var list = shown.ToList();
        _frame.Show(list, row => row.Project.Id, (_frame.List.SelectedItem as ProjectRow)?.Project.Id ?? currentProject);
        _frame.Count.Text = list.Count == rows.Count ? $"{rows.Count} {(rows.Count == 1 ? "Projekt" : "Projekte")}" : $"{list.Count} von {rows.Count} Projekten";
        UpdateActions();
    }

    /// <summary>"Website" beside a project or document that is kept the same with the website; the tooltip says with what.</summary>
    internal static Control WebBadge(string tip)
    {
        var badge = PageParts.Badge("Website");
        ToolTip.SetTip(badge, tip);
        return badge;
    }

    private static Control Row(ProjectRow row)
    {
        var project = row.Project;
        var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        title.Children.Add(new TextBlock { Text = project.Title, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        title.Children.Add(PageParts.Badge(Texts.StatusOf(project.Status)));
        if (project.IsWebLinked)
        {
            title.Children.Add(WebBadge($"Mit der Website abgeglichen: {project.WebProjectName}"));
        }

        if (row.IsOpen)
        {
            title.Children.Add(PageParts.Badge("Geöffnet", soft: false));
        }

        var details = string.Join("  ·  ", new[]
        {
            project.Customer,
            project.Deadline is { } deadline ? $"Abgabe {Texts.Date(deadline)}" : "",
        }.Where(part => part.Length > 0));
        var summary = row.Summary;
        var text = new StackPanel
        {
            Spacing = 3,
            Children =
            {
                title,
                PageParts.Detail(details.Length > 0 ? details : "Ohne Kunde und Termin"),
                new TextBlock
                {
                    Text = $"{summary.Documents} {(summary.Documents == 1 ? "Dokument" : "Dokumente")} · {Texts.Words(summary.Words)} · zuletzt {Ui.FormatTime(summary.LastWork)}",
                    FontSize = MatTokens.Type.FsXs,
                }.Themed("MatText.Muted"),
            },
        };

        Control? right = null;
        if (summary.OpenRemarks > 0)
        {
            right = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    new MatIcon { Icon = "message-square", Size = 14 }.Use(MatIcon.ForegroundProperty, "Mat.TextMuted"),
                    new TextBlock { Text = summary.OpenRemarks == 1 ? "1 offene Anmerkung" : $"{summary.OpenRemarks} offene Anmerkungen" }.Themed("MatText.Muted"),
                },
            };
        }

        return PageParts.Row(PageParts.RowIcon(project.IsArchived ? "archive" : "briefcase", 44), text, right);
    }

    private void UpdateActions() =>
        _openButton.IsEnabled = _editButton.IsEnabled = _deleteButton.IsEnabled = _frame.List.SelectedItem is ProjectRow;

    private void OpenSelected()
    {
        if (_frame.List.SelectedItem is ProjectRow row)
        {
            ProjectOpened?.Invoke(this, row.Project.Id);
        }
    }

    private void Run(Action action, string success)
    {
        try
        {
            action();
            _frame.Message.Show(success, InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            _frame.Message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    private static void AutomationNamed(Control control, string name) => Avalonia.Automation.AutomationProperties.SetName(control, name);

    internal static Task<bool> ConfirmDeleteAsync(Control owner, Project project)
    {
        var summary = ProjectService.Summarize(project.Id);
        return ConfirmDialog.AskAsync(Ui.WindowOf(owner), "Projekt löschen?",
            $"„{project.Title}“ mit {summary.Documents} {(summary.Documents == 1 ? "Dokument" : "Dokumenten")}, allen Versionen, Anmerkungen und dem Stilblatt wird gelöscht – " +
            "mit der Cloud auf all deinen Computern.",
            "Löschen", isDestructive: true);
    }

    /// <summary>A project in the list with its numbers.</summary>
    public sealed record ProjectRow(Project Project, ProjectSummary Summary, bool IsOpen);
}

/// <summary>
/// The form of one project (create or change) in tabs: "Allgemein" (title, customer, status, deadline, standard page), "Beschreibung", "Stilblatt" (the
/// names, spellings and rules of the project – only once it exists) and "Notizen". Buttons in one row: Speichern, Zurück … Löschen. The business layer
/// checks everything; an error shows at its field.
/// </summary>
public sealed class ProjectForm : UserControl
{
    public const string StyleSheetTab = "stylesheet";

    private readonly TextBlock _title = new TextBlock().Themed("MatText.PageTitle");
    private readonly TextBox _name = new();
    private readonly TextBox _customer = new();
    private readonly ComboBox _status = new() { MinWidth = 220, ItemsSource = Texts.Statuses.Select(Texts.StatusOf).ToList() };
    private readonly CalendarDatePicker _deadline = new() { MinWidth = 220, Watermark = "Kein Termin", IsTodayHighlighted = true };
    private readonly NumericUpDown _normPage = new() { Minimum = 500, Maximum = 10_000, Increment = 100, FormatString = "N0", MinWidth = 160 };
    private readonly ComboBox _webProject = new() { MinWidth = 360 };
    private readonly MatFormField _webField;
    private readonly ToggleSwitch _webHere = new() { OnContent = "", OffContent = "" };
    private readonly MatFormField _webHereField;
    private readonly TextBox _description = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 200 };
    private readonly TextBox _notes = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 260 };
    private readonly StyleSheetPanel _styleSheet = new(compact: false);
    private readonly InfoBar _message = new();
    private readonly Button _saveButton = new() { IsDefault = true };
    private readonly Button _deleteButton = PageParts.DeleteButton();
    private readonly TabControl _tabs;
    private readonly TabItem _styleTab;
    private Project? _project;

    public ProjectForm()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _webField = PageParts.Field("Projekt auf der Website", _webProject, nameof(Project.WebProjectId), WebHint);
        _webHereField = PageParts.Field("Über diesen Computer abgleichen", _webHere, nameof(Project.WebSyncDevice));
        _webHereField.IsVisible = false;
        AutomationProperties.SetName(_webHere, "Über diesen Computer abgleichen");
        var general = PageParts.Column(
            PageParts.Field("Titel", _name, nameof(ProjectInput.Title), "z. B. der Titel des Manuskripts"),
            PageParts.Field("Kunde / Autorin / Verlag", _customer, nameof(ProjectInput.Customer), "Für wen du arbeitest. Den Kunden mit Adresse und Rechnungen führst du auf der Website."),
            PageParts.Field("Status", _status, nameof(ProjectInput.Status), "„Archiviert“ legt das Projekt weg: es bleibt lesbar und exportierbar, lässt sich aber nicht mehr ändern."),
            PageParts.Field("Abgabetermin", _deadline, nameof(ProjectInput.Deadline)),
            PageParts.Field("Zeichen pro Normseite", _normPage, nameof(ProjectInput.NormPageCharacters), "Mit Leerzeichen; üblich sind 1 800. Danach rechnet der Editor die Normseiten."),
            _webField,
            _webHereField);
        var description = PageParts.Column(PageParts.Field("Beschreibung", _description, nameof(ProjectInput.Description), "Worum geht es, was ist vereinbart (Korrektorat, Lektorat, Umfang)?"));
        var notes = PageParts.Column(PageParts.Field("Notizen", _notes, nameof(ProjectInput.Notes), "Nur für dich: Absprachen, Fragen an die Autorin, offene Punkte."));
        _styleTab = new TabItem { Header = "Stilblatt", Content = _styleSheet };
        _tabs = new TabControl { Margin = new Thickness(0, 8, 0, 0) };
        _tabs.ItemsSource = new[]
        {
            new TabItem { Header = "Allgemein", Content = new ScrollViewer { Content = general } },
            new TabItem { Header = "Beschreibung", Content = new ScrollViewer { Content = description } },
            _styleTab,
            new TabItem { Header = "Notizen", Content = new ScrollViewer { Content = notes } },
        };

        _saveButton.Themed("MatButton.Primary");
        _saveButton.Click += (_, _) => Save();

        // The style sheet saves each entry by itself and has its own buttons: Speichern and Löschen of the project step back there (Zurück stays).
        _tabs.SelectionChanged += (_, e) =>
        {
            if (ReferenceEquals(e.Source, _tabs))
            {
                UpdateFormButtons();
            }
        };
        var back = PageParts.Button("back", "Zurück");
        back.IsCancel = true;
        back.Click += (_, _) => Closed?.Invoke(this, null);
        _deleteButton.Click += async (_, _) =>
        {
            if (_project is { } project && await ProjectsPage.ConfirmDeleteAsync(this, project))
            {
                try
                {
                    ProjectService.Delete(project.Id);
                    Closed?.Invoke(this, null);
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
        var actions = new ActionBar { Margin = new Thickness(0, 14, 0, 0), Children = { _saveButton, back, _deleteButton } };
        Grid.SetRow(actions, 3);
        page.Children.Add(actions);
        Content = page;
    }

    /// <summary>The form was left (saved: the project's id; back or deleted: null).</summary>
    public event EventHandler<Guid?>? Closed;

    /// <summary>A new project was created (the page opens it).</summary>
    public event EventHandler<Guid>? Created;

    public TextBox TitleBox => _name;

    public TabControl Tabs => _tabs;

    public InfoBar Message => _message;

    public StyleSheetPanel StyleSheet => _styleSheet;

    public void Load(Project? project, string? tab = null)
    {
        _project = project;
        _message.Hide();
        FormErrors.ShowError(this, null, "");
        _title.Text = project is null ? "Neues Projekt" : project.Title;
        _name.Text = project?.Title ?? "";
        _customer.Text = project?.Customer ?? "";
        _status.SelectedIndex = (int)(project?.Status ?? ProjectStatus.Open);
        _deadline.SelectedDate = project?.Deadline?.ToDateTime(TimeOnly.MinValue);
        _normPage.Value = project?.NormPageCharacters ?? 1800;
        _description.Text = project?.Description ?? "";
        _notes.Text = project?.Notes ?? "";
        _styleTab.IsVisible = project is not null;
        _styleSheet.ShowProject(project?.Id);
        _ = LoadWebProjectsAsync(project);
        _deleteButton.IsVisible = project is not null;
        _saveButton.Content = new IconLabel { Icon = project is null ? "plus" : "save", Text = project is null ? "Anlegen" : "Speichern" };
        _tabs.SelectedIndex = tab == StyleSheetTab && project is not null ? 2 : 0;
        UpdateFormButtons();
        Dispatcher.UIThread.Post(() => _name.Focus(), DispatcherPriority.Loaded);
    }

    private void UpdateFormButtons()
    {
        var onStyleSheet = _tabs.SelectedItem == _styleTab;
        _saveButton.IsVisible = !onStyleSheet;
        _deleteButton.IsVisible = _project is not null && !onStyleSheet;
    }

    private const string WebHint = "Verknüpft gleichen sich Dokumente mit allen Versionen, Anmerkungen, das Stilblatt und deine Arbeitszeit automatisch in beide Richtungen ab.";

    /// <summary>The projects of the website to link with (signed in), or the linked one alone (not signed in: it cannot be changed then).</summary>
    private async Task LoadWebProjectsAsync(Project? project)
    {
        var none = new WebChoice(null, "Nicht verknüpft");
        var linked = project?.WebProjectId is { } linkedId
            ? new WebChoice(new KommasKorrektus.Core.Desktop.DesktopContract.ProjectSummary(linkedId, "", project.WebProjectName, "", "", null), project.WebProjectName)
            : null;
        _webProject.ItemsSource = linked is null ? new[] { none } : new[] { none, linked };
        _webProject.SelectedItem = linked ?? none;
        _webField.IsVisible = WebSyncService.IsConnected || linked is not null;
        _webField.Hint = WebHint;
        _webProject.IsEnabled = WebSyncService.IsConnected && project is not { IsArchived: true };

        // linked on another computer: that one keeps it the same with the website (this one gets it through MatCloud) – unless this one takes over
        var elsewhere = project is { IsWebLinked: true } && !WebSyncService.IsSyncedHere(project);
        _webHere.IsChecked = false;
        _webHereField.IsVisible = elsewhere && WebSyncService.IsConnected;
        _webHereField.Hint = elsewhere
            ? $"Das Projekt gleicht sich über „{project!.WebSyncDeviceName}“ mit der Website ab; hier kommt alles über die MatCloud an. Eingeschaltet übernimmt dieser Computer den Abgleich."
            : null;
        if (elsewhere)
        {
            _webField.Hint = $"Gleicht sich über „{project!.WebSyncDeviceName}“ mit der Website ab.";
        }

        if (!WebSyncService.IsConnected)
        {
            _webField.Hint = "Melde die Desktop-App bei der Website an (Einstellungen › Website), um die Verknüpfung zu ändern.";
            return;
        }

        try
        {
            var projects = await WebSyncService.ProjectsAsync();
            if (!ReferenceEquals(project, _project))
            {
                return; // another project was opened meanwhile
            }

            var choices = new List<WebChoice> { none };
            choices.AddRange(projects.Select(web => new WebChoice(web, WebSyncService.NameOf(web))));
            if (linked is not null && projects.All(web => web.Id != linked.Project!.Id))
            {
                choices.Add(linked); // archived or cancelled on the website: it stays shown
            }

            _webProject.ItemsSource = choices;
            _webProject.SelectedItem = choices.FirstOrDefault(choice => choice.Project?.Id == project?.WebProjectId) ?? none;
        }
        catch (BusinessException exception)
        {
            _webField.Hint = exception.Message;
        }
    }

    /// <summary>Links the project with the chosen project of the website (or ends the link) when the choice changed, or lets this computer take over the sync.</summary>
    private void ApplyWebLink(Guid projectId)
    {
        if (!_webProject.IsEnabled || _webProject.SelectedItem is not WebChoice choice || ProjectService.Get(projectId) is not { } project)
        {
            return;
        }

        var takeOver = choice.Project is not null && _webHereField.IsVisible && _webHere.IsChecked == true;
        if (choice.Project?.Id == project.WebProjectId && !takeOver)
        {
            return;
        }

        if (choice.Project is { } web)
        {
            WebSyncService.LinkProject(projectId, web);
        }
        else
        {
            WebSyncService.UnlinkProject(projectId);
        }
    }

    /// <summary>A project of the website in the choice (null: not linked).</summary>
    private sealed record WebChoice(KommasKorrektus.Core.Desktop.DesktopContract.ProjectSummary? Project, string Name)
    {
        public override string ToString() => Name;
    }

    private void Save()
    {
        var input = new ProjectInput(
            _name.Text ?? "",
            _customer.Text ?? "",
            (ProjectStatus)Math.Max(0, _status.SelectedIndex),
            _deadline.SelectedDate is { } date ? DateOnly.FromDateTime(date) : null,
            _description.Text ?? "",
            (int)(_normPage.Value ?? 1800),
            _notes.Text ?? "");
        try
        {
            FormErrors.ShowError(this, null, "");
            _message.Hide();
            if (_project is null)
            {
                var created = ProjectService.Create(input);
                ApplyWebLink(created.Id);
                Closed?.Invoke(this, created.Id);
                Created?.Invoke(this, created.Id);
            }
            else
            {
                ProjectService.Update(_project.Id, input);
                ApplyWebLink(_project.Id);
                Closed?.Invoke(this, _project.Id);
            }
        }
        catch (BusinessException exception)
        {
            _tabs.SelectedIndex = exception.Field switch
            {
                nameof(ProjectInput.Description) => 1,
                nameof(ProjectInput.Notes) => 3,
                _ => 0,
            };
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
