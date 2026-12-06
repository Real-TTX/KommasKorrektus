namespace KommasKorrektus.Desktop.Core.Models;

public enum ThemeChoice
{
    System = 0,
    Light = 1,
    Dark = 2,
}

/// <summary>The typeface of the editor.</summary>
public enum EditorFont
{
    /// <summary>A book face (Georgia / Iowan Old Style / Cambria).</summary>
    Serif = 0,

    /// <summary>The face of the system (Segoe UI / SF Pro).</summary>
    Sans = 1,

    /// <summary>Typewriter (Courier New) – like a standard manuscript page.</summary>
    Mono = 2,
}

/// <summary>How the changes against the version before are shown in the editor (the web app's <c>Alle</c> / <c>Einfach</c> / <c>Aus</c>).</summary>
public enum ChangeMarking
{
    /// <summary>New words marked, a pin where words were taken away, a bar at the margin.</summary>
    All = 0,

    /// <summary>Only the bar at the margin of a changed paragraph.</summary>
    Simple = 1,

    Off = 2,
}

/// <summary>The settings of this computer (settings.json). Only <see cref="Business.SettingsService"/> writes them.</summary>
public sealed record AppSettings
{
    public static readonly IReadOnlyList<int> FontSizeChoices = [13, 14, 15, 16, 17, 18, 20, 22, 24];
    public static readonly IReadOnlyList<double> LineSpacingChoices = [1.3, 1.5, 1.7, 2.0];
    public static readonly IReadOnlyList<int> TextWidthChoices = [560, 680, 780, 900, 0];
    public static readonly IReadOnlyList<int> AutosaveChoices = [2, 5, 10, 30, 0];

    public ThemeChoice Theme { get; init; } = ThemeChoice.System;

    /// <summary>The name written as the author of the tracked changes and comments of a Word export ("" = the name of the user of this computer).</summary>
    public string AuthorName { get; init; } = "";

    // ---- Editor ---------------------------------------------------------------------------------------------------

    public EditorFont EditorFont { get; init; } = EditorFont.Serif;

    public int EditorFontSize { get; init; } = 16;

    public double LineSpacing { get; init; } = 1.5;

    /// <summary>The width of the text column in pixels (0 = the whole width).</summary>
    public int TextWidth { get; init; } = 780;

    /// <summary>Seconds of quiet after which the editor saves by itself (0 = only with Strg+S).</summary>
    public int AutosaveSeconds { get; init; } = 2;

    public ChangeMarking ChangeMarking { get; init; } = ChangeMarking.All;

    /// <summary>The check marks what it finds in the text while writing.</summary>
    public bool MarkCheckWhileWriting { get; init; } = true;

    /// <summary>The rules of the check that are switched off (ids of <c>ProofCheck.Rules</c>).</summary>
    public IReadOnlyList<string> DisabledCheckRules { get; init; } = [];

    /// <summary>Paragraph marks (¶) and line breaks (↵) are shown.</summary>
    public bool ShowParagraphMarks { get; init; }

    // ---- Web ------------------------------------------------------------------------------------------------------

    /// <summary>The address of KommasKorrektus on the server (the web app: customers, time, offers, invoices, share links). Empty = not used.</summary>
    public string WebAddress { get; init; } = "";

    // ---- Updates --------------------------------------------------------------------------------------------------

    public bool CheckForUpdates { get; init; } = true;

    /// <summary>Full auto update: install new versions without asking (on by default, the setup offers it).</summary>
    public bool InstallUpdatesAutomatically { get; init; } = true;

    // ---- Window ---------------------------------------------------------------------------------------------------

    /// <summary>
    /// "Anwendung ins Tray minimieren" (installer.json, Einstellungen › Allgemein): on, the icon in the tray (macOS: the menu bar, in the Dock
    /// only while the window is open) and closing the window only hides it; off, no tray icon, closing the window ends KommasKorrektus and a
    /// start in the background shows the window. Off by default: KommasKorrektus is an editing studio that is opened to work in and closed
    /// when the work is done, like any document program.
    /// </summary>
    public bool MinimizeToTray { get; init; }

    // ---- Remembered -----------------------------------------------------------------------------------------------

    /// <summary>The normal size of the main window (device-independent pixels; also while it is maximised: the size it goes back to).</summary>
    public double WindowWidth { get; init; } = 1360;

    public double WindowHeight { get; init; } = 860;

    /// <summary>
    /// Where the main window was: its top left corner in the units of the desktop (MatDesktop's MatWindowPlacement), null when it was never
    /// placed (it starts centred). At the start MatDesktop checks it against the screens connected now.
    /// </summary>
    public int? WindowX { get; init; }

    public int? WindowY { get; init; }

    /// <summary>How the main window was shown: Normal, Maximized or FullScreen (MatWindowMode; it starts so again).</summary>
    public string WindowMode { get; init; } = "Normal";

    /// <summary>The width of the panel at the right of the editor (its four tabs fit in one line from 360 on).</summary>
    public double SidePanelWidth { get; init; } = 380;

    /// <summary>The panel at the right of the editor is shown.</summary>
    public bool IsSidePanelShown { get; init; } = true;

    /// <summary>The editor shows the version before beside the text ("Vergleichen").</summary>
    public bool ShowsVersionBeside { get; init; }

    /// <summary>The menu at the left of the main window is folded to its icons.</summary>
    public bool IsSidebarCollapsed { get; init; }

    /// <summary>The project that was open last (opened again at start).</summary>
    public Guid? LastProjectId { get; init; }

    /// <summary>The document that was open last per project.</summary>
    public IReadOnlyDictionary<Guid, Guid> LastDocumentByProject { get; init; } = new Dictionary<Guid, Guid>();

    /// <summary>The sample project was offered once (first start).</summary>
    public bool SampleOffered { get; init; }

    /// <summary>This installation (its data folder), made once: the device that keeps a linked project the same with the website (<c>Project.WebSyncDevice</c>).</summary>
    public Guid InstallId { get; init; }

    public CloudSettings Cloud { get; init; } = new();

    public WebSettings Web { get; init; } = new();
}

/// <summary>The sign-in at the website (<see cref="AppSettings.WebAddress"/>). The device token is stored protected (DPAPI / Keychain), not in here.</summary>
public sealed record WebSettings
{
    /// <summary>The address the device was signed in at (signing in again is needed when the address changes).</summary>
    public string Address { get; init; } = "";

    public string Email { get; init; } = "";

    public string DisplayName { get; init; } = "";

    public string DeviceName { get; init; } = "";

    public long DeviceId { get; init; }

    public string ProtectedToken { get; init; } = "";

    public bool IsConnected => Address.Length > 0 && DeviceId > 0;
}

/// <summary>The connection to MatCloud (ThixCloud). The device token is stored protected (DPAPI / Keychain), not in here.</summary>
public sealed record CloudSettings
{
    /// <summary>The address of the cloud, e.g. https://cloud.example.com. Empty = not connected.</summary>
    public string ServerUrl { get; init; } = "";

    public string UserName { get; init; } = "";

    public string DisplayName { get; init; } = "";

    public string DeviceName { get; init; } = "";

    public long DeviceId { get; init; }

    /// <summary>The highest revision of the account this computer has applied.</summary>
    public long LastRevision { get; init; }

    /// <summary>The device token, protected for this user (Windows DPAPI); on macOS it lives in the Keychain.</summary>
    public string ProtectedToken { get; init; } = "";

    public bool IsConnected => ServerUrl.Length > 0 && DeviceId > 0;
}
