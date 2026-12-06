using System.Diagnostics;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Avalonia.Threading;
using MatCloud.Contract;
using KommasKorrektus.Desktop.Core.Business;
using KommasKorrektus.Desktop.Core.Infrastructure;
using KommasKorrektus.Desktop.Core.Models;

namespace KommasKorrektus.Desktop;

/// <summary>
/// "KommasKorrektus.exe --self-test &lt;report file&gt;": the published program checks itself – everything trimming or
/// single-file packaging could break silently: JSON of settings, sync and update manifest, SQLite and the store of the projects, the Word
/// import (OpenXml), versions and the comparison, the check, every export (Word with changes, PDF with QuestPDF, text), the protected token
/// store, Windows shortcuts (COM) and the windows of the app with their bindings. It runs in a fresh temporary data folder (Program sets it), never touches the user's data, writes a report
/// and ends with exit code 0 (all passed) or 1. CI runs it on every Windows build.
/// </summary>
internal static class SelfTest
{
    public const string Argument = "--self-test";

    public static async Task<int> RunAsync(string reportPath)
    {
        var report = new StringBuilder($"KommasKorrektus {AppInfo.Version} self test, data folder {AppPaths.DataDirectory}{Environment.NewLine}");
        var failures = 0;

        async Task Check(string name, Func<Task<string>> check)
        {
            var watch = Stopwatch.StartNew();
            try
            {
                var note = await check();
                report.AppendLine($"ok    {name} ({watch.ElapsedMilliseconds} ms){(note.Length > 0 ? " – " + note : "")}");
            }
            catch (Exception exception)
            {
                failures++;
                report.AppendLine($"FAIL  {name}: {exception}");
            }
        }

        await Check("settings (JSON)", () =>
        {
            SettingsService.Update(settings => settings with { EditorFontSize = 20, Theme = ThemeChoice.Dark });
            SettingsStore.Reset();
            var read = SettingsService.Get();
            Ensure(read is { EditorFontSize: 20, Theme: ThemeChoice.Dark }, "settings did not survive a save");
            return Task.FromResult("");
        });

        await Check("update manifest (JSON)", () =>
        {
            const string json = """{"version":"0.1.9-20261115","channel":"release","buildNumber":9,"setup":"KommasKorrektusSetup.exe","sha256":"AB","packages":{"win-x64":{"file":"KommasKorrektusSetup.exe","sha256":"AB"}}}""";
            var manifest = new HttpResponseMessage { Content = new StringContent(json, Encoding.UTF8, "application/json") }.Content
                .ReadFromJsonAsync<UpdateManifest>().GetAwaiter().GetResult();
            Ensure(manifest is { BuildNumber: 9 } && UpdateService.PackageFor(manifest, "win-x64")?.File == "KommasKorrektusSetup.exe", "manifest not read");
            return Task.FromResult("");
        });

        await Check("MatCloud contract (JSON)", () =>
        {
            var now = DateTimeOffset.UtcNow;
            var item = new SyncItemDto { Collection = "scenes", Key = Guid.NewGuid().ToString("D"), Data = "{\"title\":\"x\"}", UpdatedAt = now, Revision = 3 };
            var json = JsonSerializer.Serialize(new SyncChangeSet([item], 3, false), CloudContract.Json);
            var back = JsonSerializer.Deserialize<SyncChangeSet>(json, CloudContract.Json);
            Ensure(back is { Latest: 3 } && back.Items[0].Key == item.Key, "change set not read back");
            Ensure(CloudApps.Find(CloudApps.Komma)?.Name == "KommasKorrektus", "app id missing in the contract");
            return Task.FromResult("");
        });

        await Check("documents (SQLite, Word import, versions, comparison, check)", () =>
        {
            var project = ProjectService.Create(new ProjectInput("Selbsttest", "KommasKorrektus", ProjectStatus.InProgress, null, "", 1800, ""));
            var docx = KommasKorrektus.Core.Documents.DocxBuilder.FromParagraphs(["Ein Test.", "Er lief eigentlich gut ,und dann lief er er wieder..."]);
            var imported = DocumentService.Import(project.Id, "probe.docx", docx);
            Ensure(imported.Document.Kind == DocumentKind.Docx && imported.Version.Paragraphs.Count == 2, "the Word file was not read");
            Ensure(imported.Document.OriginalFileId is { } file && FileService.Read(file)?.Length == docx.Length, "the original file was not kept");
            var saved = DocumentService.SaveText(imported.Document.Id, 1, imported.Version.Paragraphs, ["Ein Test.", "Er lief gut, und dann lief er wieder …"]);
            Ensure(saved is { IsNewVersion: true, Version.Number: 2 }, "the first save did not begin version 2");
            DocumentService.ClosePass(imported.Document.Id, "Probe");
            var (comparison, stats) = DocumentService.Compare(imported.Document.Id, 1, 2);
            Ensure(comparison.Places.Count > 0 && stats.HasChanges, "the comparison found nothing");
            var findings = CheckService.Check(project.Id, imported.Version.Paragraphs);
            Ensure(findings.Any(finding => finding.Rule == "spaceBefore") && findings.Any(finding => finding.Rule == "ellipsis"), $"the check found {findings.Count} things");
            SampleProjects.Create();
            Ensure(ProjectService.List().Count == 2, "the sample project is missing");
            return Task.FromResult($"{comparison.Places.Count} places, {findings.Count} findings");
        });

        await Check("exports (Word with changes and comments, PDF, text)", () =>
        {
            var document = DocumentService.List(SampleProjects.ProjectId).First(document => document.Title.StartsWith("Kapitel", StringComparison.Ordinal));
            var latest = DocumentService.Latest(document.Id).Number;
            foreach (var format in Enum.GetValues<ExportFormat>())
            {
                var result = ExportService.Export(new ExportRequest(document.Id, 1, latest, format));
                Ensure(result.Bytes.Length > 200, $"{format} is empty");
                if (format is ExportFormat.DocxTracked or ExportFormat.DocxClean)
                {
                    var paragraphs = KommasKorrektus.Core.Documents.DocxReader.ReadParagraphs(result.Bytes);
                    Ensure(paragraphs.Count >= 6, $"{format}: {paragraphs.Count} paragraphs");
                }
                else if (format != ExportFormat.Text)
                {
                    Ensure(Encoding.ASCII.GetString(result.Bytes, 0, 5) == "%PDF-", $"{format} does not start like a PDF");
                    // QuestPDF's own font travels inside the single file (IncludeAllContentForSelfExtract): the proof sheet looks like the web app's
                    Ensure(Encoding.ASCII.GetString(result.Bytes).Contains("Lato", StringComparison.Ordinal), $"{format} is not set in Lato");
                }
            }

            return Task.FromResult("");
        });

        await Check("install options (installer.json, arguments)", () =>
        {
            Ensure(InstallerOptions.Config is { Autostart: not null, DesktopShortcut: not null, AutomaticUpdates: not null, MinimizeToTray: not null }, "installer.json not read");
            var request = InstallerOptions.Parse([InstallerOptions.QuietArgument, "--autostart=no", "--desktop-shortcut=yes", "--minimize-to-tray=yes"]);
            Ensure(request is { Action: SetupAction.Install, Choices: { Autostart: false, DesktopShortcut: true, MinimizeToTray: true } }, "arguments not read");
            return Task.FromResult("");
        });

        await Check("token store", () =>
        {
            var stored = TokenStore.Save("self-test", "geheim");
            Ensure(TokenStore.Read("self-test", stored) == "geheim", "token not read back");
            TokenStore.Delete("self-test");
            return Task.FromResult("");
        });

        if (OperatingSystem.IsWindows())
        {
            await Check("shortcut (COM)", () =>
            {
                var link = Path.Combine(AppPaths.DataDirectory, "KommasKorrektus.lnk");
                Core.Platform.Windows.ShellLink.Write(link, App.ExecutablePath, AppPaths.DataDirectory, "Selbsttest", App.ExecutablePath);
                Ensure(File.Exists(link) && new FileInfo(link).Length > 0, "no .lnk written");
                return Task.FromResult("");
            });
        }

        await Check("windows and bindings", async () =>
        {
            var window = new MainWindow();
            window.ShowFromTray();
            await Settle();
            window.OpenProject(SampleProjects.ProjectId);
            await Settle();
            Ensure(window.WorkHeader.StartsWith(SampleProjects.Title, StringComparison.Ordinal), $"the title bar shows {window.WorkHeader}");
            var document = DocumentService.List(SampleProjects.ProjectId).First(document => document.Title.StartsWith("Kapitel", StringComparison.Ordinal));
            window.DocumentsPage.ShowEdit(document.Id, Pages.DocumentForm.VersionsTab);
            await Settle();
            window.DocumentsPage.ShowNew();
            await Settle();
            window.DocumentsPage.ShowList();
            window.OpenDocument(document.Id);
            await Settle();
            Ensure(window.EditorPage.Editor.ParagraphCount >= 6, "the editor shows no text");
            window.EditorPage.PanelTabs.SelectedIndex = 1;
            await Settle();
            window.ShowCompare();
            await Settle();
            window.ShowExport();
            await Settle();
            window.ShowProjects();
            await Settle();
            Ensure(window.ProjectsPage.List.ItemCount >= 2, "no project listed");
            window.ProjectsPage.ShowEdit(SampleProjects.ProjectId, Pages.ProjectForm.StyleSheetTab);
            await Settle();
            window.ProjectsPage.ShowList();
            window.ShowSettings();
            await Settle();
            window.ShowAbout();
            await Settle();
            if (OperatingSystem.IsWindows())
            {
                var setup = Setup.KommasKorrektusSetup.Create(isUninstall: false, InstallService.IsInstalled, InstallService.InstalledVersion, InstallService.ProgramFolder, _ => Task.CompletedTask);
                setup.Show();
                await Settle();
                setup.Close();
            }

            ProblemReports.WriteHang(TimeSpan.FromSeconds(9), withDump: false);
            Dialogs.ProblemReportDialog.ShowUnseen()?.Close();
            window.IsExiting = true;
            window.Close();
            return "";
        });

        report.AppendLine(failures == 0 ? "PASSED" : $"FAILED ({failures})");
        await File.WriteAllTextAsync(reportPath, report.ToString(), Encoding.UTF8);

        // The temporary data folder goes again (unless the report was written into it).
        KkStore.Close();
        if (!Path.GetFullPath(reportPath).StartsWith(Path.GetFullPath(AppPaths.DataDirectory), StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                Directory.Delete(AppPaths.DataDirectory, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }

        return failures == 0 ? 0 : 1;
    }

    private static void Ensure(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static async Task Settle()
    {
        for (var round = 0; round < 10; round++)
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            await Task.Delay(30);
        }
    }
}
