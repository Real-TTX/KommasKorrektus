using System.Text.Json;
using KommasKorrektus.Desktop.Core.Business;
using KommasKorrektus.Desktop.Core.Infrastructure;
using KommasKorrektus.Desktop.Core.Models;

namespace KommasKorrektus.Desktop.Tests;

/// <summary>
/// The sync with MatCloud's general sync against <see cref="FakeCloud"/>: two computers (two data folders and computer names) that keep their
/// projects the same – documents, versions, the original files in parts, remarks, the style sheet; new, changed, deleted – a version written on both at once
/// that keeps both texts, and the sign-in with a password and in the browser.
/// </summary>
public sealed class SyncTests : IDisposable
{
    private const string Server = "https://cloud.example.test";

    private readonly TestData _data = new();
    private readonly FakeCloud _cloud = new();
    private readonly Device _anna;
    private readonly Device _laptop;

    public SyncTests()
    {
        CloudClient.HandlerForTests = () => _cloud;
        _anna = new Device(Path.Combine(_data.Folder, "anna-pc"), "ANNA-PC");
        _laptop = new Device(Path.Combine(_data.Folder, "laptop"), "LAPTOP");
    }

    public void Dispose()
    {
        AppInfo.Pin(null);
        _data.Dispose();
    }

    [Fact]
    public async Task Two_computers_share_a_project_with_its_documents_versions_files_and_remarks()
    {
        _anna.Use();
        var project = ProjectService.Create(new ProjectInput("Leuchtturm", "Anna Berger", ProjectStatus.InProgress, null, "", 1800, ""));
        ProjectService.SaveStyleEntry(project.Id, new StyleEntry { Category = StyleCategory.Place, Term = "Kerrin" });
        var docx = KommasKorrektus.Core.Documents.DocxBuilder.FromParagraphs(["Erster Absatz.", "Zweiter Absatz."]);
        var document = DocumentService.Import(project.Id, "kapitel.docx", docx).Document;
        DocumentService.SaveText(document.Id, 1, ["Erster Absatz.", "Zweiter Absatz."], ["Erster Absatz!", "Zweiter Absatz."]);
        RemarkService.Add(document.Id, 2, 0, "Erster", "Passt das?");
        await _anna.ConnectAsync();
        await _anna.SyncAsync();

        await _laptop.ConnectAsync();
        await _laptop.SyncAsync();
        var copy = Assert.Single(DocumentService.List(project.Id));
        Assert.Equal(2, copy.CurrentVersion);
        Assert.Equal(["Erster Absatz!", "Zweiter Absatz."], DocumentService.Latest(copy.Id).Paragraphs);
        Assert.Equal(docx, FileService.Read(copy.OriginalFileId!.Value));
        Assert.Equal("Passt das?", Assert.Single(RemarkService.List(copy.Id)).Text);
        Assert.Equal("Kerrin", Assert.Single(ProjectService.Get(project.Id)!.StyleSheet).Term);

        // the laptop closes the pass and goes on; ANNA-PC gets it
        DocumentService.ClosePass(copy.Id, "Durchgang 1");
        DocumentService.SaveText(copy.Id, 2, ["Erster Absatz!", "Zweiter Absatz."], ["Erster Absatz!", "Zweiter Absatz, geändert."]);
        await _laptop.SyncAsync();
        await _anna.SyncAsync();
        var versions = DocumentService.Versions(document.Id);
        Assert.Equal(3, versions.Count);
        Assert.True(versions[1].IsClosed);
        Assert.Equal("Durchgang 1", versions[1].Label);
        Assert.Equal(3, DocumentService.Get(document.Id)!.CurrentVersion);

        // deleting the document deletes it everywhere
        DocumentService.Delete(document.Id);
        await _anna.SyncAsync();
        await _laptop.SyncAsync();
        Assert.Empty(DocumentService.List(project.Id));
        Assert.Empty(KkStore.IdsOf(EntityKind.FilePart, project.Id));
    }

    [Fact]
    public async Task A_version_written_on_two_computers_at_once_keeps_both_texts()
    {
        _anna.Use();
        var project = ProjectService.Create(new ProjectInput("Zwei Geräte", "", ProjectStatus.Open, null, "", 1800, ""));
        var document = DocumentService.Create(project.Id, "Text", "Ein Satz.");
        DocumentService.SaveText(document.Id, 1, ["Ein Satz."], ["Ein schöner Satz."]);
        await _anna.ConnectAsync();
        await _anna.SyncAsync();
        await _laptop.ConnectAsync();
        await _laptop.SyncAsync();

        DocumentService.SaveText(document.Id, 2, ["Ein schöner Satz."], ["Ein schöner Satz vom Laptop."]);
        await _laptop.SyncAsync();

        _anna.Use();
        DocumentService.SaveText(document.Id, 2, ["Ein schöner Satz."], ["Ein schöner Satz von Anna."]);
        await _anna.SyncAsync();
        var texts = DocumentService.Versions(document.Id).Select(version => version.Paragraphs[0]).ToList();
        Assert.Contains("Ein schöner Satz vom Laptop.", texts);
        Assert.Contains("Ein schöner Satz von Anna.", texts);
        Assert.Equal(texts.Count, DocumentService.Versions(document.Id).Select(version => version.Number).Distinct().Count());

        await _laptop.SyncAsync();
        var onLaptop = DocumentService.Versions(document.Id).Select(version => version.Paragraphs[0]).ToList();
        Assert.Contains("Ein schöner Satz von Anna.", onLaptop);
        Assert.Contains("Ein schöner Satz vom Laptop.", onLaptop);
    }

    [Fact]
    public async Task The_items_in_the_cloud_are_the_records_as_json_in_their_collections()
    {
        _anna.Use();
        var project = ProjectService.Create(new ProjectInput("Sammlungen", "", ProjectStatus.Open, null, "", 1800, ""));
        DocumentService.Create(project.Id, "Text", "Hallo.");
        await _anna.ConnectAsync();
        await _anna.SyncAsync();
        var items = _cloud.Items.Values.ToList();
        Assert.Contains(items, item => item.Collection == "projects" && item.Key == project.Id.ToString("D"));
        Assert.Single(items, item => item.Collection == "documents");
        var version = Assert.Single(items, item => item.Collection == "versions");
        using var json = JsonDocument.Parse(version.Data!);
        Assert.Equal(project.Id.ToString("D"), json.RootElement.GetProperty("projectId").GetString());
        Assert.Equal("Import", json.RootElement.GetProperty("origin").GetString());
        Assert.Equal("Hallo.", json.RootElement.GetProperty("paragraphs")[0].GetString());
        Assert.False(json.RootElement.TryGetProperty("syncState", out _));
    }

    [Fact]
    public async Task Signing_in_in_the_browser_waits_for_the_code_to_be_confirmed()
    {
        _anna.Use();
        var codes = new List<string>();
        var opened = new List<string>();
        var task = SyncService.ConnectInBrowserAsync(Server, "ANNA-PC", start => codes.Add(start.Code), opened.Add);
        while (codes.Count == 0)
        {
            await Task.Delay(10);
        }

        _cloud.Approve(codes[0]);
        Assert.True(await task);
        Assert.True(SettingsService.Get().Cloud.IsConnected);
        Assert.Single(opened);
        await SyncService.DisconnectAsync();
        Assert.False(SettingsService.Get().Cloud.IsConnected);
    }

    [Fact]
    public async Task A_wrong_password_shows_at_its_field()
    {
        _anna.Use();
        var error = await Assert.ThrowsAsync<BusinessException>(() => SyncService.ConnectAsync(Server, FakeCloud.UserName, "falsch", "ANNA-PC"));
        Assert.Equal("Password", error.Field);
        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableCloud");
        await Assert.ThrowsAsync<BusinessException>(() => SyncService.ConnectAsync(Server, FakeCloud.UserName, FakeCloud.Password, "ANNA-PC"));
    }

    /// <summary>One computer: its own data folder and name. <see cref="Use"/> switches the process over to it.</summary>
    private sealed class Device(string folder, string name)
    {
        public void Use()
        {
            SyncService.Stop();
            KkStore.Close();
            AppPaths.UseDirectoryForTests(folder);
            Directory.CreateDirectory(folder);
            SettingsStore.Reset();
            AppInfo.Pin("1.0.0", "release", 1, name);
        }

        public async Task ConnectAsync()
        {
            Use();
            await SyncService.ConnectAsync(Server, FakeCloud.UserName, FakeCloud.Password, name);
            SyncService.Stop(); // the tests sync step by step
        }

        public async Task SyncAsync()
        {
            Use();
            await SyncService.SyncOnceAsync();
        }
    }
}
