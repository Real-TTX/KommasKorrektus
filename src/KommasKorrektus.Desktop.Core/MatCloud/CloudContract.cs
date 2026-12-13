// MatCloud.Contract 1.32.0 – a copy from MatCloud, do not edit here
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MatCloud.Contract;

/// <summary>
/// The protocol of MatCloud for the Thix apps. Every route below /api/v1 except the sign-in (<see cref="DeviceLogin"/>, <see cref="DeviceLink"/>,
/// <see cref="DeviceLinkPoll"/>) needs the device token as "Authorization: Bearer &lt;token&gt;"; an unknown or removed device answers 401 (the app
/// then signs out), an app the administrator switched off answers 403.
///
/// A device belongs to ONE app (<see cref="DeviceLoginRequest.App"/>): its token reads and writes only the data of that app. Apps with a module in
/// MatCloud (ThixClip: <see cref="Clip.ClipContract"/>) have routes of their own; every other app keeps its data in the general sync
/// (<see cref="SyncContract"/>). The one exception is granted by a module, explicitly: the Drive lets the office apps in
/// (<see cref="Drive.DriveContract.GuestApps"/>: a device of ThixWrite, ThixCalc, ThixShow, ThixSync or ThixPdf reaches the Drive of its account).
/// </summary>
public static class CloudContract
{
    /// <summary>Raised when a change is not backwards compatible. Sent as header <see cref="ProtocolHeader"/> both ways.</summary>
    public const int ProtocolVersion = 1;

    public const string ProtocolHeader = "X-MatCloud-Protocol";

    /// <summary>POST: signs a device in with the user name and password of a local account.</summary>
    public const string DeviceLogin = "/api/v1/devices/login";

    /// <summary>POST: starts the sign-in in the browser (works with every account, also with MatIdentity): answers a code and an address.</summary>
    public const string DeviceLink = "/api/v1/devices/link";

    /// <summary>POST: asks whether the code was confirmed in the browser (every <see cref="DeviceLinkStart.IntervalSeconds"/>).</summary>
    public const string DeviceLinkPoll = "/api/v1/devices/link/poll";

    /// <summary>
    /// POST (only a device of <see cref="CloudApps.Launcher"/>): MatLauncher hands its sign-in to an app it installs on its computer
    /// (<see cref="DeviceHandoffRequest"/> → <see cref="DeviceHandoffStart"/>; the hand-over goes through <see cref="CloudHandoff"/>).
    /// </summary>
    public const string DeviceHandoff = "/api/v1/devices/handoff";

    /// <summary>POST: the device signs itself out; its token ends (204).</summary>
    public const string DeviceLogout = "/api/v1/devices/logout";

    /// <summary>GET: the account and the device as the cloud knows them (<see cref="AccountInfo"/>).</summary>
    public const string Account = "/api/v1/account";

    /// <summary>The path of the page where a person confirms a code in the browser.</summary>
    public const string ConnectPage = "/Connect";

    /// <summary>The longest wait of a long poll in seconds.</summary>
    public const int MaxWaitSeconds = 30;

    /// <summary>The longest name of a device (characters).</summary>
    public const int MaxDeviceNameLength = 100;

    /// <summary>The JSON settings of every request and answer (camelCase, enums as text, nulls left out).</summary>
    public static readonly JsonSerializerOptions Json = CreateJsonOptions();

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}

/// <summary>A Thix app as MatCloud knows it. <see cref="Id"/> is what a device sends as its app.</summary>
public sealed record CloudApp(string Id, string Name, string Description);

/// <summary>
/// The apps that may sign devices in. A new app is added here (and copied into the apps) before its first device signs in; the cloud refuses an id
/// it does not know. The order is the order of the lists.
/// </summary>
public static class CloudApps
{
    public const string Clip = "clip";
    public const string Note = "note";
    public const string Calendar = "calendar";

    /// <summary>MatDrive: the files of the account (<see cref="Drive.DriveContract"/>), also reached by <see cref="Write"/>, <see cref="Calc"/> and <see cref="Show"/>.</summary>
    public const string Drive = "drive";

    /// <summary>ThixWrite (word processing): opens and saves its documents in the Drive (<see cref="Drive.DriveContract.GuestApps"/>).</summary>
    public const string Write = "write";

    /// <summary>ThixCalc (spreadsheets): opens and saves its workbooks in the Drive.</summary>
    public const string Calc = "calc";

    /// <summary>ThixShow (presentations): opens and saves its presentations in the Drive.</summary>
    public const string Show = "show";

    public const string Tunnel = "tunnel";
    public const string Launcher = "launcher";
    public const string Fred = "fred";

    /// <summary>ThixContacts (people, Outlook's "Personen"): the contacts and groups of the account (<see cref="Contacts.ContactsContract"/>).</summary>
    public const string Contacts = "contacts";

    /// <summary>ThixMail (e-mail): reads and writes the contacts and the calendar of its account (the grants of those modules); mail itself stays on the computer.</summary>
    public const string Mail = "mail";

    /// <summary>ThixSpace (disk usage): its sources and analyses in the general sync.</summary>
    public const string Space = "space";

    /// <summary>ThixSync (file sync and backup): its sync jobs and connections in the general sync; reaches the Drive of its account as a source or target (<see cref="Drive.DriveContract.GuestApps"/>).</summary>
    public const string Sync = "sync";

    /// <summary>MatGate (remote manager: RDP, VNC, SSH): its folders, connections and saved credentials (encrypted on the device) in the general sync.</summary>
    public const string Gate = "gate";

    /// <summary>ThixPdf (PDF viewer and editor): opens and saves its PDFs in the Drive (<see cref="Drive.DriveContract.GuestApps"/>); its signatures and stamps in the general sync.</summary>
    public const string Pdf = "pdf";

    /// <summary>ThixScribe (writing software for authors): its projects, manuscripts, characters, places, timeline, think board and writing days in the general sync.</summary>
    public const string Scribe = "scribe";

    /// <summary>ThixDock (container manager, an alternative to Docker Desktop): its engine connections, registry accounts (without passwords), templates and stacks in the general sync.</summary>
    public const string Dock = "dock";

    /// <summary>KommasKorrektus (the desktop app of the editing studio for manuscript editors): its projects, documents, versions, remarks and original files in the general sync.</summary>
    public const string Komma = "komma";

    /// <summary>MatPhoto (photo library and editing, an alternative to Lightroom): its libraries (without passwords) and its develop and export presets in the general sync.</summary>
    public const string Photo = "photo";

    /// <summary>ThixFlash (USB sticks and SD cards: write images, bootable Windows and Linux sticks, Raspberry Pi, back up and restore): its profiles (without passwords) in the general sync.</summary>
    public const string Flash = "flash";

    /// <summary>ThixCleaner (cleaner and maintenance tool for Windows and macOS, an alternative to CCleaner): its profiles, exclusions, cookie keep list and the run summaries of every device in the general sync; never a path.</summary>
    public const string Clean = "clean";

    /// <summary>ThixSense (hardware monitor for Windows and macOS, an alternative to HWiNFO): its alerts, its logs (with the samples when they are small), the status of every computer of the account and the sensor preferences of each computer in the general sync; never a path.</summary>
    public const string Sense = "sense";

    /// <summary>ThixBar (task bar and menu bar widgets for Windows and macOS): its widgets (sources, look, actions, scripts) and its data sources (Home Assistant, UniFi, web services) in the general sync; never a token, password or API key.</summary>
    public const string Bar = "bar";

    /// <summary>ThixGlide (one mouse and keyboard for several computers, over the edge of the screen): its computers (name, addresses, port, the fingerprint of its key), their arrangement and the pairings of the account in the general sync, so a computer of the same account is asked only once; never a private key.</summary>
    public const string Glide = "glide";

    /// <summary>MatPaper (document management for Windows and macOS, the desktop sibling of MatPaper): its libraries in the general sync; never a password or API key.</summary>
    public const string Paper = "paper";

    /// <summary>MatBill (invoices, quotes and expenses for Windows and macOS, the desktop sister of MatBill): its libraries (without passwords or API keys) and the files of its cloud libraries (documents, PDFs, receipts) in the general sync.</summary>
    public const string Bill = "bill";

    /// <summary>MatDesk (remote maintenance for Windows and macOS: see another computer by ID and password, or share this one): its server accounts (MatDesk, Matgate, without their tokens), its saved connections ("My computers": a computer of a server with its note, own name, default mode and group) and the groups of them in the general sync; never a token or a password. Collections of the app: <c>servers</c>, <c>favorites</c> (the first favourites, kept for older versions), <c>computers</c> and <c>groups</c>; the cloud never looks into their data, so a new collection needs no change here.</summary>
    public const string Desk = "desk";

    /// <summary>MatDo (tasks for Windows and macOS, the desktop sister of MatDo): its projects, labels, tasks, settings and libraries in the general sync; never a password or a token. Collections of the app: <c>projects</c>, <c>labels</c>, <c>tasks</c>, <c>settings</c> and <c>libraries</c>; the cloud never looks into their data.</summary>
    public const string Do = "do";

    /// <summary>MatBill as a web app (an instance on a server, connected through MatPlatform's MatCloudConnection, MatDesign docs/CLOUD.md section 4): mail to customers and backups of its database; nothing in the general sync. Its own id, so its backups never mix with those of the desktop app (<see cref="Bill"/>).</summary>
    public const string MatBillServer = "matbill";

    /// <summary>MatPaper as a web app (an instance on a server, connected through MatPlatform's MatCloudConnection): mail (documents to the tax advisor) and backups of its database and files; nothing in the general sync. Its own id, so its backups never mix with those of the desktop app (<see cref="Paper"/>).</summary>
    public const string MatPaperServer = "matpaper";

    /// <summary>MatOffice in MatCloud (the module <c>office</c> from MatOffice's repository, docs/OFFICE-IN-MATCLOUD.md): the editors for texts, tables, presentations and databases that open the files of the Drive in the browser (MatCloud.Modules' file handlers); no device app, nothing in the general sync. Not <see cref="Write"/>, <see cref="Calc"/> or <see cref="Show"/>: those stay the desktop apps' device ids.</summary>
    public const string Office = "office";

    public static readonly IReadOnlyList<CloudApp> All =
    [
        new(Clip, "ThixClip", "Der Zwischenablage-Verlauf auf allen Geräten"),
        new(Note, "ThixNote", "Notizen auf allen Geräten"),
        new(Calendar, "ThixCalendar", "Kalender und Termine auf allen Geräten und im Browser"),
        new(Drive, "MatDrive", "Deine Dateien und Dokumente – im Browser und in ThixWrite, ThixCalc und ThixShow"),
        new(Write, "ThixWrite", "Textverarbeitung: Dokumente in der Ablage öffnen und speichern"),
        new(Calc, "ThixCalc", "Tabellenkalkulation: Arbeitsmappen in der Ablage öffnen und speichern"),
        new(Show, "ThixShow", "Präsentationen: Foliensätze in der Ablage öffnen und speichern"),
        new(Tunnel, "ThixTunnel", "Verbindungen und Profile auf allen Geräten"),
        new(Launcher, "MatLauncher", "Die Mat- und Thix-Apps und ihre Einstellungen"),
        new(Fred, "ThixFred", "Der Launcher: Einstellungen, Themes, Websuchen, Skripte und Plugins"),
        new(Contacts, "ThixContacts", "Kontakte und Kontaktgruppen auf allen Geräten und im Browser"),
        new(Mail, "ThixMail", "E-Mail: Konten-Einstellungen, Kontakte und Kalender aus der Cloud"),
        new(Space, "ThixSpace", "Speicheranalyse: Quellen und Analysen auf allen Geräten"),
        new(Sync, "ThixSync", "Synchronisation und Backup: Aufträge und Verbindungen auf allen Geräten, MatDrive als Ziel"),
        new(Gate, "MatGate", "Remote-Verbindungen (RDP, VNC, SSH): Ordner und Verbindungen auf allen Geräten"),
        new(Pdf, "ThixPdf", "PDFs ansehen, kommentieren, ausfüllen und unterschreiben: Dokumente in der Ablage, Signaturen und Stempel auf allen Geräten"),
        new(Scribe, "ThixScribe", "Schreiben für Autorinnen und Autoren: Projekte, Manuskript, Figuren, Orte, Zeitstrahl und Denkbrett auf allen Geräten"),
        new(Dock, "ThixDock", "Container verwalten: Verbindungen zu Engines, Registries, Vorlagen und Stacks auf allen Geräten"),
        new(Komma, "KommasKorrektus", "Lektorat: Projekte, Dokumente, Versionen, Anmerkungen und Stilblätter auf allen Geräten"),
        new(Photo, "MatPhoto", "Fotos verwalten und entwickeln: Bibliotheken, Entwicklungs- und Exportvorgaben auf allen Geräten"),
        new(Flash, "ThixFlash", "USB-Sticks und SD-Karten erstellen: Profile mit Optionen und eigenen Dateien auf allen Geräten"),
        new(Clean, "ThixCleaner", "Computer reinigen und pflegen: Reinigungsprofile, Ausnahmen, behaltene Cookies und die Reinigungen aller Geräte"),
        new(Sense, "ThixSense", "Hardware-Monitor: Warnungen, Protokolle, Sensor-Einstellungen und der Zustand aller Computer"),
        new(Bar, "ThixBar", "Widgets für Taskleiste und Menüleiste: Widgets, Skripte und Datenquellen auf allen Geräten"),
        new(Glide, "ThixGlide", "Eine Maus und Tastatur für mehrere Computer: Geräte, Anordnung und Kopplungen auf allen Geräten"),
        new(Paper, "MatPaper", "Dokumente verwalten: Bibliotheken (Ordner, NAS, MatPaper) auf allen Geräten"),
        new(Bill, "MatBill", "Rechnungen, Angebote und Ausgaben: Bibliotheken und die Dateien der Cloud-Bibliotheken auf allen Geräten"),
        new(Desk, "MatDesk", "Fernwartung: Server-Konten (ohne Token), gespeicherte Verbindungen und Gruppen auf allen Geräten"),
        new(Do, "MatDo", "Aufgaben: Listen, Projekte, Labels und Aufgaben auf allen Geräten"),
        new(MatBillServer, "MatBill (Server)", "Die MatBill-Instanz deines Unternehmens: Rechnungen per Mail und Sicherungen"),
        new(MatPaperServer, "MatPaper (Server)", "Die MatPaper-Instanz deines Unternehmens: Dokumente per Mail und Sicherungen"),
        new(Office, "MatOffice", "Texte, Tabellen, Präsentationen und Datenbanken aus der Ablage im Browser öffnen"),
    ];

    public static CloudApp? Find(string? id) => All.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.Ordinal));

    public static bool IsKnown(string? id) => Find(id) is not null;

    /// <summary>The name of an app for people ("ThixNote"), or the id itself when it is unknown.</summary>
    public static string NameOf(string? id) => Find(id)?.Name ?? id ?? string.Empty;
}

/// <summary>The body of every error of the API (4xx/5xx), with a German message for the person; <see cref="Field"/> names the wrong value.</summary>
public sealed record ApiError(string Message, string? Field = null);

/// <summary>The answer of a long poll: the latest revision of what the device reads.</summary>
public sealed record WaitResult(long Latest);
