<div align="center">

<img src="branding/png/kommaskorrektus-256.png" width="96" alt="KommasKorrektus" />

# KommasKorrektus Desktop

**The editing desk of KommasKorrektus for Windows and macOS – it works on its own, and with the website and the cloud it does everything.**

</div>

![The editor: the changes of the pass in work against the closed one, the list of changes, remarks in the margin](../docs/images/desktop/main-editor-light.png)

## What it is

The web app (`src/KommasKorrektus`) is the whole studio and back office on a server. The desktop app is the **desk** of the editor:
the text work, fast and offline, with the same engine as the website (`src/KommasKorrektus.Core`: the comparison, the Word and PDF
import, the Word export with tracked changes, the check).

| | Desktop app (standalone) | + MatCloud (the cloud of the Thix apps) | + Website (KommasKorrektus on the server) |
|---|---|---|---|
| Projects, documents, versions, remarks, style sheet | ✔ on this computer | ✔ on every PC and Mac of the account | ✔ a linked project: in both directions, automatically |
| Import Word / PDF / text, editor, comparison, check, exports | ✔ | ✔ | the website has its own editor and exports |
| Working time of the editor | ✔ recorded per document | ✔ | ✔ goes to the linked project (*Zeiterfassung*, the invoice) |
| Customers, offers, invoices (ZUGFeRD / XRechnung) | | | ✔ (the desktop app opens its pages) |
| Share links for authors, client portal, backups to a NAS | | | ✔ |

- **Projekte**: a project per job (customer as text, status, deadline, standard page, description, notes) with its **style sheet**
  (names of characters and places, spellings, terms, rules). List with toolbar (search, status, sort), form in tabs.
- **Dokumente**: import Word (`.docx`, comments come along), PDF (paragraphs reconstructed, notes come along) and text – with the
  file picker or by dropping files on the list; or write a new one. The form of a document has the tabs *Allgemein*, *Versionen*,
  *Anmerkungen*.
- **Versions are passes**, as in the web app: saves (Strg+S, autosave) go into the version in work, *Durchgang abschließen* closes it,
  the next change begins the next version. A file the customer sends back is a version of its own (*Datei vom Kunden …*, the next
  round). Restoring makes a new version; nothing is ever deleted.
- **Editor** (AvaloniaEdit): the text on a **sheet** on the desk, in a column of the chosen width with room between the paragraphs.
  What changed against the version before is marked while you write **as Word shows tracked changes**: new words green, the words
  that went struck through in red where they stood (shown, never part of the text), a bar at the margin (*alle / einfach / aus*,
  Alt+M); listed in the panel, walked through with Alt+N / Alt+P and **taken back** with one click. **Vergleichen** (Alt+V) puts the
  version before beside the text, what was taken away marked there; both scroll together, paragraph by paragraph. Find and replace
  (Strg+F, Strg+H), remarks on a paragraph or on selected words (Strg+Alt+K), Shift+Enter for a line break.
- **Prüfung** (Alt+T): the rules of the web editor (`proofcheck.js`, ported to `Core/Writing/ProofCheck.cs`; a parity test holds both
  together): double spaces, spaces around punctuation, German quotation marks, the ellipsis, dashes, protected spaces, a word twice,
  empty paragraphs, names that differ a letter from the style sheet – corrected one by one or a whole rule at once (one step of undo).
- **Vergleich**: two versions word by word, as one text or side by side, only the changes or everything, with the numbers.
- **Exportieren**: Word with tracked changes **in the author's own file** (formatting untouched, the open remarks as Word comments),
  clean Word, the PDF proof sheet, PDF side by side, clean PDF, text.
- **Website** (*Einstellungen › Website*, *Projekt › Allgemein*): the app signs in at the website **in the browser** – it shows a code,
  the editor confirms the same code there (*Mein Konto › Desktop-App*, administrators and staff only, never a client) and the app
  gets a device token of its own (kept with DPAPI / in the Keychain; *Trennen* on the website or *Abmelden* here ends it). A project
  of the app is then **linked** with a project of the website, and from then on both sides keep it the same, automatically and in
  both directions:
  - **documents** made on either side appear on the other with **all versions** and the **Word files** (the original, every file of
    the customer); the version numbers are the keys, so version 3 is the same text on both sides. A pass closed on one side is closed
    on the other. When the same document changed on **both** sides since the last sync, the website keeps its versions and this
    computer's text follows as the next version (*Konflikt (Computer)*) – here and there; nothing is lost;
  - **remarks** (written, changed, ticked off, deleted; the last change wins). Remarks of a customer (portal, share link) come along
    but stay out of the Word export, as on the website;
  - the **style sheet** is merged (entries are added on both sides, empty fields filled, nothing deleted);
  - a document **deleted** on one side goes on the other – unless it changed there since; then it stays and goes back;
  - the **working time** the editor records (a block starts with the first keystroke, pauses up to a minute count, a pause of five
    minutes ends it; the words of each save) goes to the project there as working time of the editor, ready for the invoice.

  The sync runs in the background (every 30 seconds, a few seconds after a change, at once after sleep or a network change); the
  foot of the menu shows its state, *Einstellungen › Website* the account and *Jetzt abgleichen*. **One computer syncs a project**:
  the one that linked it; the others get everything through MatCloud (two computers can never make the same document twice on the
  website). *Über diesen Computer abgleichen* in the project form moves it. Ending the link keeps everything on both sides;
  linking the same project again goes on where it stopped.
- **Einstellungen**: Allgemein (autostart, *Anwendung ins Tray minimieren*, appearance, the name written into Word), Editor, Prüfung (the rules), Website (the sign-in in
  the browser, the account, *Jetzt abgleichen*, its address
  and links to customers, time, offers, invoices), Cloud (MatCloud sign-in in the browser or with a password), Updates, Erweitert.
  About is the version at the foot of the menu.

| | |
|---|---|
| ![Projects](../docs/images/desktop/main-projects-light.png) **Projekte** | ![Documents](../docs/images/desktop/main-documents-light.png) **Dokumente** of a project |
| ![Versions](../docs/images/desktop/main-document-light.png) **Versionen**: passes, files of the customer | ![Check](../docs/images/desktop/main-check-light.png) **Prüfung** in the editor |
| ![Beside](../docs/images/desktop/main-editor-beside-light.png) **Vergleichen** in the editor: the version before beside the text | ![Comparison](../docs/images/desktop/main-compare-light.png) **Vergleich** |
| ![Export](../docs/images/desktop/main-export-light.png) **Exportieren** | ![Remarks](../docs/images/desktop/main-remarks-light.png) **Anmerkungen** in the editor |
| ![Style sheet](../docs/images/desktop/main-stylesheet-light.png) **Stilblatt** | ![Website](../docs/images/desktop/main-web-light.png) **Website**: the business side |
| ![Editor dark](../docs/images/desktop/main-editor-dark.png) dark | ![Setup](../docs/images/desktop/setup-welcome-light.png) **Setup** (Windows) |

## Install

- **ThixLauncher**: KommasKorrektus is an app of its catalog, but hidden: the store on thixapps.de shows it only to the accounts it is
  granted to (rule "Nur freigegeben"). The launcher installs, updates and starts it and hands it its MatCloud sign-in.
- **Windows**: `KommasKorrektusSetup.exe` from the release `release-channel` (or `nightly-channel`). The program is
  its own setup: it installs per user (no administrator), with Start menu entry, desktop shortcut and autostart as chosen, and
  uninstalls from *Installierte Apps*. Quiet: `KommasKorrektusSetup.exe --quiet [--autostart=yes] [--desktop-shortcut=no]
  [--automatic-updates=no] [--minimize-to-tray=yes] [--start]` (the defaults: autostart and the tray off, shortcut and automatic updates on).
- **macOS**: `KommasKorrektus-macOS-arm64.dmg` (Apple Silicon) or `-x64.dmg` (Intel), drag it into *Programme* (signed ad hoc:
  the first start goes through right click › Öffnen).
- **Updates** (OTA): the app checks its own channel at start and every 6 hours; *Updates automatisch installieren* (on by default)
  installs without asking and restarts (the window comes back when it was open), unsaved text is saved first. Settings › Updates installs
  by hand.
- **Closing the window** ends KommasKorrektus (after saving): an ordinary app without a tray icon. With *Anwendung ins Tray minimieren*
  (Einstellungen › Allgemein, the setup, ThixLauncher; off by default) it keeps running in the tray / menu bar instead, and on macOS it is
  in the Dock only while its window is open.
- **Autostart** (off by default): at sign-in, with its window – hidden in the tray / menu bar when it minimizes into the tray (Windows:
  Run key, macOS: LaunchAgent).

## Build, run, test

```powershell
dotnet build KommasKorrektus.Desktop.slnx                       # 0 warnings, 0 errors
dotnet run --project src/KommasKorrektus.Desktop                 # the app (data in %LocalAppData%\KommasKorrektus)
$env:KOMMASKORREKTUS_DATA_DIR = "$env:TEMP\kk-dev"; dotnet run --project src/KommasKorrektus.Desktop   # an instance with its own data
dotnet test tests/KommasKorrektus.Desktop.Tests                  # business layer, sync against an in-memory cloud and website, UI headless
dotnet run --project src/KommasKorrektus.Desktop -- --snapshot docs/images/desktop-all   # every window in light and dark, without a screen
```

`KOMMASKORREKTUS_SCREENSHOTS=<folder>` keeps the pictures of the UI tests. The published Windows program checks itself with
`KommasKorrektus.exe --self-test <report>` (CI runs it after every publish). `node tests/js/proofcheck-parity.mjs` is driven by
`ProofCheckParityTests` in the web tests.

## Versions, branches, CI

`.github/workflows/desktop.yml` builds, tests and packages on **every branch** (when the desktop, the core or the build changed):

| Branch | Version | Published |
|---|---|---|
| `main` | `1.0.<build>-<date>` (release) | `release-channel` (OTA, ThixLauncher) + `desktop-v<version>` |
| `dev` | `nightly-<build>-<date>` | `nightly-channel` (OTA, ThixLauncher, pre-release) |
| any other, pull requests | `local-<date>` | workflow artifact only |
| a local build | `local-<date>` | – (no updates) |

Major and minor are the ones of the web app (`Directory.Build.props`); the build number is the run number of this workflow.
GitHub Actions must be enabled for the repository before a push builds anything (`gh workflow run desktop.yml` works at once).

## Map

```
src/KommasKorrektus.Desktop.Core   no UI: Models (Project + StyleEntry, Document, DocumentVersion, Remark, StoredFile/FilePart, AppSettings),
                                   Business (static: AccessGuard, ProjectService, DocumentService, DocumentReader, FileService, RemarkService,
                                   ExportService, CheckService + WebLinks, SampleProjects, SyncService + KkSyncItems, WebSyncService +
                                   TimeTracker + DataGate (the website), SettingsService,
                                   AccessPolicy, AutostartService, InstallService, InstallerOptions, UpdateService, MacAppBundle),
                                   Infrastructure (KkStore = SQLite, SettingsStore, TokenStore, CloudClient, WebClient, AppPaths, AppInfo, Log …),
                                   Platform (shell links, window activation, macOS), MatCloud/ (COPY of the contract, never edit)
src/KommasKorrektus.Desktop        Avalonia: App, MainWindow (starts where it was: MatDesktop's RestorePlacement), Pages (Projects + ProjectForm, Documents + DocumentForm, Editor, Compare,
                                   Export, Settings, About), Controls (ManuscriptEditor, ListFrame + PageParts, StyleSheetPanel, RemarkList,
                                   VersionList, ActionBar, InfoBar …), Tray, Setup, Dialogs, SelfTest, Snapshot, MatDesktop/ (COPY, never edit)
tests/KommasKorrektus.Desktop.Tests CoreTests, SyncTests (FakeCloud), WebSyncTests (FakeWeb), PlatformTests, UiTests
src/KommasKorrektus.Core/Desktop    DesktopContract: the device API between the website and the app (one file, both sides use it)
desktop/branding, desktop/tools    the logo in its detail levels and the script that renders it (render-icons.js)
scripts/package-macos.sh           KommasKorrektus.app, the update zip and the dmg
```
