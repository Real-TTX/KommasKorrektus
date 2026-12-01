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
| Projects, documents, versions, remarks, style sheet | ✔ on this computer | ✔ on every PC and Mac of the account | |
| Import Word / PDF / text, editor, comparison, check, exports | ✔ | ✔ | |
| Customers, working time, offers, invoices (ZUGFeRD / XRechnung) | | | ✔ (the desktop app opens its pages) |
| Share links for authors, client portal, backups to a NAS | | | ✔ |

- **Projekte**: a project per job (customer as text, status, deadline, standard page, description, notes) with its **style sheet**
  (names of characters and places, spellings, terms, rules). List with toolbar (search, status, sort), form in tabs.
- **Dokumente**: import Word (`.docx`, comments come along), PDF (paragraphs reconstructed, notes come along) and text – with the
  file picker or by dropping files on the list; or write a new one. The form of a document has the tabs *Allgemein*, *Versionen*,
  *Anmerkungen*.
- **Versions are passes**, as in the web app: saves (Strg+S, autosave) go into the version in work, *Durchgang abschließen* closes it,
  the next change begins the next version. A file the customer sends back is a version of its own (*Datei vom Kunden …*, the next
  round). Restoring makes a new version; nothing is ever deleted.
- **Editor** (AvaloniaEdit): the text, one line per paragraph, in a column of the chosen width. What changed against the version
  before is marked while you write (new words green, a red pin where words went – its tool tip says what stood there –, a bar at
  the margin; *alle / einfach / aus*, Alt+M), listed in the panel, walked through with Alt+N / Alt+P and **taken back** with one
  click. Find and replace (Strg+F, Strg+H), remarks on a paragraph or on selected words (Strg+Alt+K), Shift+Enter for a line break.
- **Prüfung** (Alt+T): the rules of the web editor (`proofcheck.js`, ported to `Core/Writing/ProofCheck.cs`; a parity test holds both
  together): double spaces, spaces around punctuation, German quotation marks, the ellipsis, dashes, protected spaces, a word twice,
  empty paragraphs, names that differ a letter from the style sheet – corrected one by one or a whole rule at once (one step of undo).
- **Vergleich**: two versions word by word, as one text or side by side, only the changes or everything, with the numbers.
- **Exportieren**: Word with tracked changes **in the author's own file** (formatting untouched, the open remarks as Word comments),
  clean Word, the PDF proof sheet, PDF side by side, clean PDF, text.
- **Einstellungen**: Allgemein (autostart, appearance, the name written into Word), Editor, Prüfung (the rules), Website (its address
  and links to customers, time, offers, invoices), Cloud (MatCloud sign-in in the browser or with a password), Updates, Erweitert.
  About is the version at the foot of the menu.

| | |
|---|---|
| ![Projects](../docs/images/desktop/main-projects-light.png) **Projekte** | ![Documents](../docs/images/desktop/main-documents-light.png) **Dokumente** of a project |
| ![Versions](../docs/images/desktop/main-document-light.png) **Versionen**: passes, files of the customer | ![Check](../docs/images/desktop/main-check-light.png) **Prüfung** in the editor |
| ![Comparison](../docs/images/desktop/main-compare-light.png) **Vergleich** | ![Export](../docs/images/desktop/main-export-light.png) **Exportieren** |
| ![Style sheet](../docs/images/desktop/main-stylesheet-light.png) **Stilblatt** | ![Website](../docs/images/desktop/main-web-light.png) **Website**: the business side |
| ![Editor dark](../docs/images/desktop/main-editor-dark.png) dark | ![Setup](../docs/images/desktop/setup-welcome-light.png) **Setup** (Windows) |

## Install

- **Windows**: `KommasKorrektusSetup.exe` from the release `desktop-release-channel` (or `desktop-nightly-channel`). The program is
  its own setup: it installs per user (no administrator), with Start menu entry, desktop shortcut and autostart as chosen, and
  uninstalls from *Installierte Apps*. Quiet: `KommasKorrektusSetup.exe --quiet [--autostart=no] [--desktop-shortcut=no] [--start]`.
- **macOS**: `KommasKorrektus-macOS-arm64.dmg` (Apple Silicon) or `-x64.dmg` (Intel), drag it into *Programme* (signed ad hoc:
  the first start goes through right click › Öffnen).
- **Updates** (OTA): the app checks its own channel at start and every 6 hours; *Updates automatisch installieren* (on by default)
  installs without asking and restarts in the tray, unsaved text is saved first. Settings › Updates installs by hand.
- **Autostart**: at sign-in, hidden in the tray / menu bar (Windows: Run key, macOS: LaunchAgent).

## Build, run, test

```powershell
dotnet build KommasKorrektus.Desktop.slnx                       # 0 warnings, 0 errors
dotnet run --project src/KommasKorrektus.Desktop                 # the app (data in %LocalAppData%\KommasKorrektus)
$env:KOMMASKORREKTUS_DATA_DIR = "$env:TEMP\kk-dev"; dotnet run --project src/KommasKorrektus.Desktop   # an instance with its own data
dotnet test tests/KommasKorrektus.Desktop.Tests                  # business layer, sync against an in-memory cloud, UI headless
dotnet run --project src/KommasKorrektus.Desktop -- --snapshot docs/images/desktop-all   # every window in light and dark, without a screen
```

`KOMMASKORREKTUS_SCREENSHOTS=<folder>` keeps the pictures of the UI tests. The published Windows program checks itself with
`KommasKorrektus.exe --self-test <report>` (CI runs it after every publish). `node tests/js/proofcheck-parity.mjs` is driven by
`ProofCheckParityTests` in the web tests.

## Versions, branches, CI

`.github/workflows/desktop.yml` builds, tests and packages on **every branch** (when the desktop, the core or the build changed):

| Branch | Version | Published |
|---|---|---|
| `main` | `1.0.<build>-<date>` (release) | `desktop-release-channel` (OTA) + `desktop-v<version>` |
| `dev` | `nightly-<build>-<date>` | `desktop-nightly-channel` (OTA, pre-release) |
| any other, pull requests | `local-<date>` | workflow artifact only |
| a local build | `local-<date>` | – (no updates) |

Major and minor are the ones of the web app (`Directory.Build.props`); the build number is the run number of this workflow.
GitHub Actions must be enabled for the repository before a push builds anything (`gh workflow run desktop.yml` works at once).

## Map

```
src/KommasKorrektus.Desktop.Core   no UI: Models (Project + StyleEntry, Document, DocumentVersion, Remark, StoredFile/FilePart, AppSettings),
                                   Business (static: AccessGuard, ProjectService, DocumentService, DocumentReader, FileService, RemarkService,
                                   ExportService, CheckService + WebLinks, SampleProjects, SyncService + KkSyncItems, SettingsService,
                                   AccessPolicy, AutostartService, InstallService, InstallerOptions, UpdateService, MacAppBundle),
                                   Infrastructure (KkStore = SQLite, SettingsStore, TokenStore, CloudClient, AppPaths, AppInfo, Log …),
                                   Platform (shell links, window activation, macOS), MatCloud/ (COPY of the contract, never edit)
src/KommasKorrektus.Desktop        Avalonia: App, MainWindow, Pages (Projects + ProjectForm, Documents + DocumentForm, Editor, Compare,
                                   Export, Settings, About), Controls (ManuscriptEditor, ListFrame + PageParts, StyleSheetPanel, RemarkList,
                                   VersionList, ActionBar, InfoBar …), Tray, Setup, Dialogs, SelfTest, Snapshot, MatDesktop/ (COPY, never edit)
tests/KommasKorrektus.Desktop.Tests CoreTests, SyncTests (FakeCloud), PlatformTests, UiTests
desktop/branding, desktop/tools    the logo in its detail levels and the script that renders it (render-icons.js)
scripts/package-macos.sh           KommasKorrektus.app, the update zip and the dmg
```
