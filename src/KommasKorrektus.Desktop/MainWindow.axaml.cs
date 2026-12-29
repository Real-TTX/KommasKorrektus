using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using MatDesktop;
using KommasKorrektus.Desktop.Core.Business;
using KommasKorrektus.Desktop.Core.Infrastructure;
using KommasKorrektus.Desktop.Core.Models;
using KommasKorrektus.Desktop.Core.Platform;
using KommasKorrektus.Desktop.Pages;

namespace KommasKorrektus.Desktop;

/// <summary>
/// The main window: the projects, the documents of the open project, the editor, the comparison and the export of the open document, the settings and About
/// in one window (DESK-03/04). Closing it saves and ends KommasKorrektus – or, with "Anwendung ins Tray minimieren" on, only hides it: KommasKorrektus
/// keeps running in the tray / menu bar (TrayBehavior). Keys: Ctrl/Cmd+1 … 5 the sections, +, the settings, +B folds the menu, Ctrl/Cmd+O imports
/// a document.
/// </summary>
public partial class MainWindow : MatWindow
{
    private readonly ProjectsPage _projects = new();
    private readonly Lazy<DocumentsPage> _documents;
    private readonly Lazy<EditorPage> _editor;
    private readonly Lazy<ComparePage> _compare;
    private readonly Lazy<ExportPage> _export;
    private readonly Lazy<SettingsPage> _settings = new(() => new SettingsPage());
    private readonly Lazy<AboutPage> _about = new(() => new AboutPage());
    private readonly MatNavItem _navProjects;
    private readonly MatNavItem _navDocuments;
    private readonly MatNavItem _navEditor;
    private readonly MatNavItem _navCompare;
    private readonly MatNavItem _navExport;
    private readonly MatNavItem _navSettings;
    private bool _headerPosted;
    private TextBlock _webText = null!;

    public MainWindow()
    {
        InitializeComponent();
        UseOwnTitleBar();
        _documents = new Lazy<DocumentsPage>(CreateDocumentsPage);
        _editor = new Lazy<EditorPage>(CreateEditorPage);
        _compare = new Lazy<ComparePage>(CreateComparePage);
        _export = new Lazy<ExportPage>(() => new ExportPage());
        var settings = SettingsService.Get();
        // where it was; outside the screens connected now centred in its default size, maximised again on its screen (MatDesktop)
        var defaults = new AppSettings();
        RestorePlacement(
            new MatWindowPlacement(settings.WindowX, settings.WindowY, settings.WindowWidth, settings.WindowHeight, MatWindowPlacement.ParseMode(settings.WindowMode)),
            new Size(defaults.WindowWidth, defaults.WindowHeight));

        TitleBar.Logo = Ui.Logo;
        TitleBar.CloseRequested += (_, e) =>
        {
            e.Handled = true;
            CloseToTrayOrExit();
        };

        var command = Ui.CommandKey.Name;
        _navProjects = new MatNavItem("briefcase", "Projekte", $"{command}+1");
        _navDocuments = new MatNavItem("folder-open", "Dokumente", $"{command}+2");
        _navEditor = new MatNavItem("edit", "Editor", $"{command}+3");
        _navCompare = new MatNavItem("copy", "Vergleich", $"{command}+4");
        _navExport = new MatNavItem("download", "Exportieren", $"{command}+5");
        _navSettings = new MatNavItem("settings", "Einstellungen", $"{command}+,");
        Sidebar.Items.AddRange([_navProjects, _navDocuments, _navEditor, _navCompare, _navExport]);
        Sidebar.Settings = _navSettings;
        Sidebar.Version = AppInfo.Version;
        Sidebar.Channel = AppInfo.Channel;
        Sidebar.TitleBar = TitleBar;
        Sidebar.IsFolded = settings.IsSidebarCollapsed;
        Sidebar.FoldShortcut = $"{command}+B";
        Sidebar.ItemInvoked += (_, item) => OnNavInvoked(item);
        Sidebar.AboutRequested += (_, _) => ShowAbout();
        Sidebar.UpdateRequested += (_, _) => ShowAbout();
        Sidebar.FoldChanged += (_, folded) =>
        {
            SettingsService.Remember(current => current with { IsSidebarCollapsed = folded });
            ApplySidebar();
        };
        AddToMenuFoot();
        _projects.ProjectOpened += (_, id) => OpenProject(id);

        PlacementChanged += (_, placement) => SettingsService.Remember(current => current with
        {
            WindowX = placement.X,
            WindowY = placement.Y,
            WindowWidth = placement.Width,
            WindowHeight = placement.Height,
            WindowMode = placement.Mode.ToString(),
        });

        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, (_, _) => LastActivity = DateTime.UtcNow, RoutingStrategies.Tunnel, handledEventsToo: true);
        UpdateCoordinator.Checked += (_, _) => Ui.Post(ApplySidebar);
        SyncService.StatusChanged += (_, _) => Ui.Post(RefreshCloudStatus);
        WebSyncService.StatusChanged += (_, _) => Ui.Post(RefreshWebLink);
        SettingsService.Changed += (_, _) => Ui.Post(() =>
        {
            RefreshCloudStatus();
            RefreshWebLink();
        });
        DataEvents.Changed += (_, change) => OnDataChanged(change);
        ApplySidebar();

        // the project and the document of last time, or the projects
        if (settings.LastProjectId is { } last && ProjectService.Get(last) is not null)
        {
            CurrentProjectId = last;
            if (settings.LastDocumentByProject.TryGetValue(last, out var document) && DocumentService.Get(document) is { } open && open.ProjectId == last)
            {
                CurrentDocumentId = document;
            }

            ShowDocuments();
        }
        else
        {
            ShowProjects();
        }

        RefreshHeader();
    }

    /// <summary>Set by App when the application ends: then the window really closes.</summary>
    public bool IsExiting { get; set; }

    /// <summary>When the window was last typed or clicked in (a full auto update waits while it is in use).</summary>
    public DateTime LastActivity { get; private set; } = DateTime.MinValue;

    /// <summary>The project the pages show (null: none open).</summary>
    public Guid? CurrentProjectId { get; private set; }

    /// <summary>The document the editor, the comparison and the export show (null: none open).</summary>
    public Guid? CurrentDocumentId { get; private set; }

    public bool IsSidebarCollapsed => Sidebar.IsFolded;

    public Button SidebarToggle => Sidebar.FoldButton;

    /// <summary>The version at the foot of the menu (<c>Version 1.0.0 · release</c>, SETUP-07): it opens About.</summary>
    public Button VersionButton => Sidebar.VersionButton;

    public TextBlock CloudText { get; private set; } = null!;

    public Button WebLink { get; private set; } = null!;

    public ProjectsPage ProjectsPage => _projects;

    public DocumentsPage DocumentsPage => _documents.Value;

    public EditorPage EditorPage => _editor.Value;

    public ComparePage ComparePage => _compare.Value;

    public ExportPage ExportPage => _export.Value;

    public SettingsPage SettingsPage => _settings.Value;

    public object? CurrentPage => PageHost.Content;

    /// <summary>The open project and document in the title bar (tests).</summary>
    public string WorkHeader => $"{ProjectTitle.Text} {DocumentTitle.Text}".Trim();

    private Button CloudStatus { get; set; } = null!;

    private Ellipse CloudDot { get; set; } = null!;

    private Ellipse WebDot { get; set; } = null!;

    public void ToggleSidebar() => Sidebar.IsFolded = !Sidebar.IsFolded;

    /// <summary>Tray, second start, Dock: show the window in front.</summary>
    public void ShowFromTray()
    {
        TrayBehavior.ApplyDock(windowShown: true);
        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        WindowActivation.BringToFront(TryGetPlatformHandle()?.Handle ?? IntPtr.Zero);
    }

    /// <summary>Saves what the editor has not saved yet (hiding, exit, export).</summary>
    public void SaveAll()
    {
        if (_editor.IsValueCreated)
        {
            _editor.Value.SaveNow();
        }
    }

    /// <summary>Opens a project: its documents come up.</summary>
    public void OpenProject(Guid projectId)
    {
        if (ProjectService.Get(projectId) is null)
        {
            return;
        }

        SaveAll();
        if (CurrentProjectId != projectId)
        {
            CurrentProjectId = projectId;
            var settings = SettingsService.Get();
            CurrentDocumentId = settings.LastDocumentByProject.TryGetValue(projectId, out var document) && DocumentService.Get(document) is { } open && open.ProjectId == projectId
                ? document
                : null;
        }

        SettingsService.Remember(settings => settings with { LastProjectId = projectId });
        RefreshHeader();
        ShowDocuments();
    }

    /// <summary>Opens a document in the editor (its project with it).</summary>
    public void OpenDocument(Guid documentId)
    {
        if (DocumentService.Get(documentId) is not { } document)
        {
            return;
        }

        if (CurrentProjectId != document.ProjectId)
        {
            SaveAll();
            CurrentProjectId = document.ProjectId;
        }

        CurrentDocumentId = documentId;
        SettingsService.RememberDocument(document.ProjectId, documentId);
        RefreshHeader();
        ShowEditor();
    }

    public void ShowProjects()
    {
        Select(_navProjects, _projects);
        _projects.ShowList();
        _projects.Refresh(CurrentProjectId);
    }

    public void ShowDocuments()
    {
        if (CurrentProjectId is null)
        {
            ShowProjects();
            return;
        }

        Select(_navDocuments, _documents.Value);
    }

    public void ShowEditor() => SelectDocumentPage(_navEditor, _editor.Value);

    /// <summary>The comparison of the open document (two versions when given).</summary>
    public void ShowCompare(int? from = null, int? to = null)
    {
        SelectDocumentPage(_navCompare, _compare.Value);
        if (from is not null || to is not null)
        {
            _compare.Value.Show(CurrentDocumentId, from, to);
        }
    }

    public void ShowExport(int? from = null, int? to = null)
    {
        SelectDocumentPage(_navExport, _export.Value);
        if (from is not null || to is not null)
        {
            _export.Value.Show(CurrentDocumentId, from, to);
        }
    }

    public void ShowSettings(string? tab = null)
    {
        Select(_navSettings, _settings.Value);
        if (tab is not null)
        {
            _settings.Value.SelectTab(tab);
        }
    }

    public void ShowAbout()
    {
        SaveAll();
        Sidebar.Select(null);
        PageHost.Content = _about.Value;
    }

    /// <summary>The picker of files to import into the open project (the tray, Ctrl/Cmd+O).</summary>
    public async Task ImportAsync()
    {
        ShowDocuments();
        if (CurrentProjectId is null || StorageProvider is not { CanOpen: true } storage)
        {
            return;
        }

        var files = await storage.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
        {
            Title = "Dokumente importieren",
            AllowMultiple = true,
            FileTypeFilter = [DocumentsPage.DocumentFileType],
        });
        var paths = files.Select(file => file.TryGetLocalPath()).OfType<string>().ToList();
        if (paths.Count > 0 && await _documents.Value.ImportFilesAsync(paths) is { } last)
        {
            OpenDocument(last);
        }
    }

    /// <summary>
    /// Maximized, the window with its own title bar reaches past the screen by the frame Windows hides (8 pixels on every side): the
    /// content keeps that much away, else the caption buttons and the status bar of the editor are cut off (ThixGate had the same;
    /// MatDesktop's MatWindow should do this itself – done here until it does).
    /// </summary>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty || change.Property == OffScreenMarginProperty)
        {
            Padding = WindowState == WindowState.Maximized ? OffScreenMargin : default;
        }
    }

    /// <summary>The person closes the window. Not so when KommasKorrektus ends, and when the system logs off or restarts: a window that stays open would refuse that for the whole computer.</summary>
    internal static bool HidesInsteadOfClosing(WindowCloseReason reason, bool isExiting) =>
        !isExiting && reason is not (WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown);

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // The X (and Alt+F4) only hides: KommasKorrektus keeps running in the tray / menu bar – unless "Anwendung ins Tray minimieren" is
        // off (the default): then it ends.
        if (HidesInsteadOfClosing(e.CloseReason, IsExiting))
        {
            e.Cancel = true;
            CloseToTrayOrExit();
        }

        base.OnClosing(e);
    }

    /// <summary>
    /// Raised when closing the window should end KommasKorrektus ("Anwendung ins Tray minimieren" is off); App ends it (and saves). Tests
    /// listen here instead of ending the test host.
    /// </summary>
    public event EventHandler? ExitRequested;

    /// <summary>
    /// The X, Alt+F4 and Cmd+W: into the tray after saving when "Anwendung ins Tray minimieren" is on (macOS: out of the Dock as well), else
    /// KommasKorrektus ends.
    /// </summary>
    public void CloseToTrayOrExit()
    {
        if (!TrayBehavior.MinimizeToTray)
        {
            ExitRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        SaveAll();
        Hide();
        TrayBehavior.ApplyDock(windowShown: false);
    }

    private DocumentsPage CreateDocumentsPage()
    {
        var page = new DocumentsPage();
        page.DocumentOpened += (_, id) => OpenDocument(id);
        page.CompareRequested += (_, request) =>
        {
            OpenDocumentQuietly(request.Document);
            ShowCompare(request.From, request.To);
        };
        return page;
    }

    private EditorPage CreateEditorPage()
    {
        var page = new EditorPage();
        page.CompareRequested += (_, request) =>
        {
            OpenDocumentQuietly(request.Document);
            ShowCompare(request.From, request.To);
        };
        return page;
    }

    private ComparePage CreateComparePage()
    {
        var page = new ComparePage();
        page.ExportRequested += (_, request) =>
        {
            OpenDocumentQuietly(request.Document);
            ShowExport(request.From, request.To);
        };
        return page;
    }

    /// <summary>Makes a document the open one without leaving the page.</summary>
    private void OpenDocumentQuietly(Guid documentId)
    {
        if (DocumentService.Get(documentId) is { } document)
        {
            CurrentProjectId = document.ProjectId;
            CurrentDocumentId = documentId;
            SettingsService.RememberDocument(document.ProjectId, documentId);
            RefreshHeader();
        }
    }

    private void SelectDocumentPage(MatNavItem item, Control page)
    {
        if (CurrentDocumentId is null)
        {
            ShowDocuments();
            if (CurrentProjectId is not null)
            {
                _documents.Value.Message.Show("Wähle zuerst ein Dokument aus und öffne es.", Controls.InfoSeverity.Info);
            }

            return;
        }

        Select(item, page);
    }

    /// <summary>Shows a page in the host and marks its item; a work page learns which project and document are open.</summary>
    private void Select(MatNavItem item, Control page)
    {
        if (PageHost.Content == _editor.Value && page != _editor.Value)
        {
            _editor.Value.SaveNow();
        }

        Sidebar.Select(item);
        PageHost.Content = page;
        if (page is IWorkPage workPage)
        {
            workPage.ShowWork(CurrentProjectId, CurrentDocumentId);
        }
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        LastActivity = DateTime.UtcNow;
        var withCommand = e.KeyModifiers.HasFlag(Ui.CommandKey.Modifier);
        var withAlt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        if (!withCommand || withAlt)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.D1:
                e.Handled = true;
                ShowProjects();
                break;
            case Key.D2:
                e.Handled = true;
                ShowDocuments();
                break;
            case Key.D3:
                e.Handled = true;
                ShowEditor();
                break;
            case Key.D4:
                e.Handled = true;
                ShowCompare();
                break;
            case Key.D5:
                e.Handled = true;
                ShowExport();
                break;
            case Key.OemComma:
                e.Handled = true;
                ShowSettings();
                break;
            case Key.O when CurrentProjectId is not null:
                e.Handled = true;
                _ = ImportAsync();
                break;
            case Key.B when PageHost.Content != _editor.Value:
                e.Handled = true;
                ToggleSidebar();
                break;
        }
    }

    private void OnNavInvoked(MatNavItem item)
    {
        if (item == _navSettings)
        {
            ShowSettings();
        }
        else if (item == _navDocuments)
        {
            ShowDocuments();
        }
        else if (item == _navEditor)
        {
            ShowEditor();
        }
        else if (item == _navCompare)
        {
            ShowCompare();
        }
        else if (item == _navExport)
        {
            ShowExport();
        }
        else
        {
            ShowProjects();
        }
    }

    private void OnDataChanged(DataChange change)
    {
        if (change.Kind is not (EntityKind.Project or EntityKind.Document) || _headerPosted)
        {
            return;
        }

        _headerPosted = true;
        Ui.Post(() =>
        {
            _headerPosted = false;
            if (CurrentProjectId is { } project && ProjectService.Get(project) is null)
            {
                // the open project was deleted (here or on another device)
                CurrentProjectId = null;
                CurrentDocumentId = null;
                SettingsService.Remember(settings => settings with { LastProjectId = null });
                if (PageHost.Content is IWorkPage)
                {
                    ShowProjects();
                }
            }
            else if (CurrentDocumentId is { } document && DocumentService.Get(document) is null)
            {
                CurrentDocumentId = null;
                if (PageHost.Content is Pages.EditorPage or Pages.ComparePage or Pages.ExportPage)
                {
                    ShowDocuments();
                }
            }

            RefreshHeader();
        });
    }

    /// <summary>The open project and document in the title bar; the items that need them are off without.</summary>
    private void RefreshHeader()
    {
        var project = CurrentProjectId is { } id ? ProjectService.Get(id) : null;
        var document = CurrentDocumentId is { } documentId ? DocumentService.Get(documentId) : null;
        _navDocuments.IsEnabled = project is not null;
        _navEditor.IsEnabled = _navCompare.IsEnabled = _navExport.IsEnabled = document is not null;
        if (project is null)
        {
            ProjectTitle.Text = "Kein Projekt geöffnet";
            DocumentTitle.Text = "";
            Title = "KommasKorrektus";
            return;
        }

        ProjectTitle.Text = project.Title;
        DocumentTitle.Text = document is null ? "" : $"› {document.Title}";
        Title = document is null ? $"{project.Title} – KommasKorrektus" : $"{document.Title} – {project.Title} – KommasKorrektus";
        ToolTip.SetTip(WorkButton, "Zu den Dokumenten des Projekts");
    }

    private void OnWorkButtonClick(object? sender, RoutedEventArgs e)
    {
        if (CurrentProjectId is null)
        {
            ShowProjects();
        }
        else
        {
            ShowDocuments();
        }
    }

    /// <summary>The website and the cloud state at the foot of the menu (above the version); a waiting update is MatNav's own link.</summary>
    private void AddToMenuFoot()
    {
        WebDot = new Ellipse { Width = 8, Height = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -2, -1), IsVisible = false };
        WebLink = FootButton(new Panel { Children = { new MatIcon { Icon = "globe", Size = 18 }, WebDot } }, out _webText);
        _webText.Text = "Website öffnen";
        WebLink.Click += (_, _) =>
        {
            // signed out or not reachable: the settings say why; else the website itself
            if (WebLinks.Of("/") is { } address && WebSyncService.Status.State is not (WebState.SignedOut or WebState.Offline))
            {
                Ui.OpenExternal(address);
            }
            else
            {
                ShowSettings(SettingsPage.WebTab);
            }
        };

        CloudDot = new Ellipse { Width = 8, Height = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -2, -1) };
        CloudText = new TextBlock { FontSize = MatTokens.Type.FsSm, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 170 };
        CloudStatus = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(8, 0),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 9,
                Children = { new Panel { Children = { new MatIcon { Icon = "cloud", Size = 18 }, CloudDot } }, CloudText },
            },
        }.Themed("MatButton.Ghost");
        CloudStatus.Click += (_, _) => ShowSettings(SettingsPage.CloudTab);
        Sidebar.Foot = new StackPanel { Spacing = 4, Margin = new Thickness(0, 12, 0, 10), Children = { WebLink, CloudStatus } };
        RefreshWebLink();
    }

    private static Button FootButton(Control icon, out TextBlock text)
    {
        text = new TextBlock { FontSize = MatTokens.Type.FsSm, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 170 };
        return new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(8, 0),
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9, Children = { icon, text } },
        }.Themed("MatButton.Ghost");
    }

    /// <summary>The website at the foot of the menu: signed in, its state with a dot like the cloud's; else a link to it (or to the settings).</summary>
    private void RefreshWebLink()
    {
        var settings = SettingsService.Get();
        var status = WebSyncService.Status;
        string label;
        string? dot = null;
        string tip;
        if (WebSyncService.IsConnected || status.State == WebState.SignedOut)
        {
            (label, dot) = status.State switch
            {
                WebState.Syncing => ("Gleiche ab …", "Mat.Accent"),
                WebState.Offline => ("Website nicht erreichbar", "Mat.Warning"),
                WebState.SignedOut => ("Website – neu anmelden", "Mat.Danger"),
                _ => ($"Website · {settings.Web.DisplayName}", "Mat.Success"),
            };
            var when = status.LastSync is { } last ? $" (zuletzt {last:HH:mm:ss})" : "";
            tip = $"{settings.WebAddress}\n{status.Message}{when}";
        }
        else if (WebLinks.IsConfigured)
        {
            label = "Website öffnen";
            tip = $"{settings.WebAddress}\nKunden, Arbeitszeit, Angebote, Rechnungen und Freigaben laufen über die Website. Meldest du die App dort an (Einstellungen › Website), gleichen verknüpfte Projekte sich ab.";
        }
        else
        {
            label = "Website verbinden";
            tip = "Kunden, Arbeitszeit, Angebote und Rechnungen führst du auf der Website von KommasKorrektus. Trag ihre Adresse ein.";
        }

        if (_webText is { } text)
        {
            text.Text = label;
            text.IsVisible = !IsSidebarCollapsed;
        }

        WebDot.IsVisible = dot is not null;
        if (dot is not null)
        {
            WebDot.Use(Shape.FillProperty, dot);
        }

        WebLink.HorizontalContentAlignment = IsSidebarCollapsed ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        ToolTip.SetTip(WebLink, IsSidebarCollapsed ? $"{label}\n{tip}" : tip);
        AutomationProperties.SetName(WebLink, label);
    }

    private void ApplySidebar()
    {
        var folded = IsSidebarCollapsed;
        CloudText.IsVisible = !folded;
        CloudStatus.HorizontalContentAlignment = folded ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        Sidebar.UpdateVersion = UpdateService.LastResult is { IsUpdateAvailable: true, Manifest: { } manifest } ? manifest.Version : null;
        RefreshCloudStatus();
        RefreshWebLink();
    }

    private void RefreshCloudStatus()
    {
        var cloud = SettingsService.Get().Cloud;
        var status = SyncService.Status;
        (CloudText.Text, var dot) = status.State switch
        {
            CloudState.Online => ($"Synchronisiert · {cloud.UserName}", "Mat.Success"),
            CloudState.Syncing => ("Synchronisiere …", "Mat.Accent"),
            CloudState.Connecting => ("Verbinde …", "Mat.Accent"),
            CloudState.Offline => ("Cloud nicht erreichbar", "Mat.Warning"),
            CloudState.SignedOut => ("Abgemeldet – neu anmelden", "Mat.Danger"),
            _ => cloud.IsConnected ? ("Cloud verbunden", "Mat.Success") : ("Mit Cloud verbinden", (string?)null),
        };
        CloudDot.IsVisible = dot is not null;
        if (dot is not null)
        {
            CloudDot.Use(Shape.FillProperty, dot);
        }

        var tip = status.LastSync is { } last ? $"{status.Message} (zuletzt {last:HH:mm:ss})" : status.Message;
        ToolTip.SetTip(CloudStatus, IsSidebarCollapsed ? $"{CloudText.Text}\n{tip}" : tip);
        AutomationProperties.SetName(CloudStatus, CloudText.Text);
    }
}
