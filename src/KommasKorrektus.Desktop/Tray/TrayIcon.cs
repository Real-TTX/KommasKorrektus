using Avalonia.Media.Imaging;
using Avalonia.Platform;
using MatDesktop;
using KommasKorrektus.Desktop.Core.Business;
using KommasKorrektus.Desktop.Core.Infrastructure;

namespace KommasKorrektus.Desktop.Tray;

/// <summary>
/// The icon in the notification area (Windows) or the menu bar (macOS), with MatDesktop's tray (TRAY-01 … TRAY-04):
/// the menu in the order of every Mat tray – "KommasKorrektus 1.0.0", the state in words, "KommasKorrektus öffnen", KommasKorrektus's own items
/// (go on with the last document, the projects, import a document, a new project, the website, sync now), "Einstellungen …", "Log-Ordner öffnen",
/// "Update installieren …" while one waits, "Beenden". The state is the dot of the icon: ready green.
/// Windows: a left click opens the window, the right button the menu; macOS: every click opens the menu.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private const int ProjectsInMenu = 5;

    private readonly App _app;
    private readonly MatTrayMenu _menu;
    private readonly MatTray _tray;
    private bool _updateAvailable;
    private bool _refreshPosted;

    public TrayIcon(App app)
    {
        _app = app;
        _menu = new MatTrayMenu(AppInfo.ProductName, AppInfo.Version, () => _app.ExitApplication())
        {
            Open = () => _app.ShowMainWindow(),
            Settings = () => _app.ShowMainWindow(window => window.ShowSettings()),
            LogFolder = () => Ui.OpenExternal(AppPaths.LogDirectory),
        };
        Update();
        _tray = new MatTray(app, _menu, Mark());
        _tray.MenuOpening += (_, _) => Update();
        SettingsService.Changed += OnChanged;
        DataEvents.Changed += OnChanged;
    }

    /// <summary>The model of the menu (MatTray builds the menu from it).</summary>
    public MatTrayMenu Menu => _menu;

    /// <summary>The state of the tray: KommasKorrektus is ready.</summary>
    public static MatState State => MatState.Running;

    /// <summary>The mark the tray icons are drawn from: the logo on Windows, the template image (black on transparent) on macOS.</summary>
    public static Bitmap Mark(bool? template = null) =>
        new(AssetLoader.Open(new Uri((template ?? OperatingSystem.IsMacOS()) ? "avares://KommasKorrektus/Assets/tray-macos.png" : "avares://KommasKorrektus/Assets/logo-64.png")));

    public void SetUpdateAvailable(bool available)
    {
        _updateAvailable = available;
        Refresh();
    }

    /// <summary>A notification of KommasKorrektus's own (TRAY-04: only for what the user did not cause); a click opens the window.</summary>
    public void ShowNotification(string title, string text, bool isWarning = false, Action<MainWindow>? navigate = null) =>
        MatNotification.Show(title, text, isWarning, () => _app.ShowMainWindow(navigate));

    public void Dispose()
    {
        SettingsService.Changed -= OnChanged;
        DataEvents.Changed -= OnChanged;
        _tray.Dispose();
    }

    /// <summary>Something changed: the menu and the tooltip follow; coalesced.</summary>
    private void OnChanged(object? sender, object? e)
    {
        if (_refreshPosted)
        {
            return;
        }

        _refreshPosted = true;
        Ui.Post(() =>
        {
            _refreshPosted = false;
            Refresh();
        });
    }

    private void Refresh()
    {
        Update();
        _tray.Refresh();
    }

    /// <summary>The model: the state, KommasKorrektus's own items and whether an update waits.</summary>
    private void Update()
    {
        var settings = SettingsService.Get();
        var projects = ProjectService.List();
        var last = settings.LastProjectId is { } lastId ? projects.FirstOrDefault(project => project.Id == lastId) : null;
        var lastDocument = last is not null && settings.LastDocumentByProject.TryGetValue(last.Id, out var documentId) ? DocumentService.Get(documentId) : null;
        _menu.State = State;
        _menu.TooltipText = lastDocument is not null ? $"Zuletzt: {Short(lastDocument.Title)}" : "Lektorat";
        _menu.InstallUpdate = _updateAvailable ? () => _app.ShowMainWindow(window => window.ShowSettings(Pages.SettingsPage.UpdatesTab)) : null;
        _menu.ClearOwn();

        if (lastDocument is not null)
        {
            var id = lastDocument.Id;
            _menu.AddOwn($"Weiter: {Short(lastDocument.Title)}", () => _app.ShowMainWindow(window => window.OpenDocument(id)));
        }

        var others = projects.Where(project => !project.IsArchived).OrderByDescending(project => project.Id == last?.Id).ThenByDescending(project => project.UpdateDate).Take(ProjectsInMenu).ToList();
        if (others.Count > 0)
        {
            _menu.AddOwnSeparator();
            foreach (var project in others)
            {
                var id = project.Id;
                _menu.AddOwn(Short(project.Title), () => _app.ShowMainWindow(window => window.OpenProject(id)));
            }
        }

        _menu.AddOwnSeparator();
        if (last is { IsArchived: false })
        {
            _menu.AddOwn("Dokument importieren …", () => _app.ShowMainWindow(window => _ = window.ImportAsync()));
        }

        _menu.AddOwn("Neues Projekt …", () => _app.ShowMainWindow(window =>
        {
            window.ShowProjects();
            window.ProjectsPage.ShowNew();
        }));
        if (WebLinks.Of("/") is { } web)
        {
            _menu.AddOwn("Website öffnen", () => Ui.OpenExternal(web));
        }

        if (settings.Cloud.IsConnected)
        {
            _menu.AddOwn("Jetzt synchronisieren", SyncService.Kick);
        }
    }

    private static string Short(string title) => title.Length <= 40 ? title : title[..39] + "…";
}
