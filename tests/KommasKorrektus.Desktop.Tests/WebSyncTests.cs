using KommasKorrektus.Core.Documents;
using KommasKorrektus.Desktop.Core.Business;
using KommasKorrektus.Desktop.Core.Infrastructure;
using KommasKorrektus.Desktop.Core.Models;
using Contract = KommasKorrektus.Core.Desktop.DesktopContract;

namespace KommasKorrektus.Desktop.Tests;

/// <summary>
/// The connection to the website against <see cref="FakeWeb"/>: signing in with a code confirmed in the browser and out again, linking a project, and the
/// sync in both directions – documents with their versions and Word files, a pass closed on one side, a text changed on both sides (both texts stay),
/// remarks (written, changed, ticked off, deleted), the style sheet, deleted documents, the working time of the editor – and that only the computer that
/// linked a project syncs it.
/// </summary>
public sealed class WebSyncTests : IDisposable
{
    private readonly TestData _data = new();
    private readonly FakeWeb _web = new();
    private DateTimeOffset _now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    public WebSyncTests()
    {
        WebClient.HandlerForTests = () => _web;
        AppInfo.Pin("1.0.0", "release", 1, "ANNA-PC");
        AppClock.Pin(_now);
    }

    public void Dispose()
    {
        AppInfo.Pin(null);
        _data.Dispose();
    }

    [Fact]
    public async Task Signing_in_waits_for_the_code_and_signing_out_forgets_the_device()
    {
        _web.ApproveAtOnce = false;
        var codes = new List<string>();
        var opened = new List<string>();
        var signIn = WebSyncService.ConnectInBrowserAsync(FakeWeb.Address + "/", "Schreibtisch", start => codes.Add(start.Code), opened.Add);
        while (codes.Count == 0)
        {
            await Task.Delay(10);
        }

        Assert.False(WebSyncService.IsConnected);
        _web.Approve(codes[0]);
        Assert.True(await signIn);
        WebSyncService.Stop();
        Assert.True(WebSyncService.IsConnected);
        var settings = SettingsService.Get();
        Assert.Equal(FakeWeb.Address, settings.WebAddress);
        Assert.Equal(FakeWeb.DisplayName, settings.Web.DisplayName);
        Assert.Equal("Schreibtisch", settings.Web.DeviceName);
        Assert.Equal($"{FakeWeb.Address}{Contract.ConfirmPage}?code={codes[0]}", Assert.Single(opened));

        // the address cannot change while signed in
        var error = Assert.Throws<BusinessException>(() => SettingsService.Update(current => current with { WebAddress = "https://anders.example.test" }));
        Assert.Equal(nameof(AppSettings.WebAddress), error.Field);

        await WebSyncService.DisconnectAsync();
        Assert.False(WebSyncService.IsConnected);
        Assert.Contains($"POST {Contract.LogoutRoute}", _web.Calls);
        Assert.Equal(FakeWeb.Address, SettingsService.Get().WebAddress); // the links to the website stay

        // refused on the website
        var again = WebSyncService.ConnectInBrowserAsync(FakeWeb.Address, "Schreibtisch", start => codes.Add(start.Code), _ => { });
        while (codes.Count == 1)
        {
            await Task.Delay(10);
        }

        _web.Refuse(codes[1]);
        await Assert.ThrowsAsync<BusinessException>(() => again);
        Assert.False(WebSyncService.IsConnected);
    }

    [Fact]
    public async Task A_linked_project_sends_its_documents_and_gets_those_of_the_website()
    {
        await SignInAsync();
        var project = ProjectService.Create(new ProjectInput("Leuchtturm", "Anna Berger", ProjectStatus.InProgress, null, "", 1800, ""));
        ProjectService.SaveStyleEntry(project.Id, new StyleEntry { Category = StyleCategory.Place, Term = "Kerrin" });
        var docx = DocxBuilder.FromParagraphs(["Erster Absatz.", "Zweiter Absatz."]);
        var local = DocumentService.Import(project.Id, "kapitel-1.docx", docx).Document;
        DocumentService.SaveText(local.Id, 1, ["Erster Absatz.", "Zweiter Absatz."], ["Erster Absatz!", "Zweiter Absatz."]);
        var remark = RemarkService.Add(local.Id, 2, 0, "Erster", "Passt das?");

        var webProject = _web.AddProject("Der Leuchtturm", "Anna Berger");
        webProject.Style.Add(new Contract.StyleEntry("Character", "Mette", "nicht: Mete", null));
        var webDocx = DocxBuilder.FromParagraphs(["Kapitel zwei."]);
        var webDocument = _web.AddDocument(webProject, "Kapitel 2", ["Kapitel zwei."], webDocx);

        var linked = Link(project.Id, webProject);
        Assert.Equal("P-2026-001 · Der Leuchtturm (Anna Berger)", linked.WebProjectName);
        Assert.True(WebSyncService.IsSyncedHere(linked));
        await WebSyncService.SyncOnceAsync();

        // there: the document of this computer with both versions and its Word file, the remark, the style sheet of both
        var sent = _web.LiveDocuments(webProject).Single(document => document.ClientId == local.Id);
        Assert.Equal(docx, sent.Original);
        Assert.Equal(2, sent.Versions.Count);
        Assert.Equal(["Erster Absatz!", "Zweiter Absatz."], sent.Latest.Paragraphs);
        Assert.False(sent.Latest.IsClosed);
        var comment = Assert.Single(_web.LiveComments(sent));
        Assert.Equal(("Passt das?", remark.Id, "Erster"), (comment.Text, comment.ClientId!.Value, comment.Quote ?? ""));
        Assert.Equal(["Kerrin", "Mette"], webProject.Style.Select(entry => entry.Term).Order());

        // here: the document of the website with its file, and the style sheet
        var came = DocumentService.List(project.Id).Single(document => document.WebDocumentId == webDocument.Id);
        Assert.Equal("Kapitel 2", came.Title);
        Assert.Equal(["Kapitel zwei."], DocumentService.Latest(came.Id).Paragraphs);
        Assert.Equal(webDocx, FileService.Read(came.OriginalFileId!.Value));
        var sheet = ProjectService.Get(project.Id)!.StyleSheet;
        Assert.Equal("nicht: Mete", sheet.Single(entry => entry.Term == "Mette").Decision);
        Assert.Equal(StyleCategory.Character, sheet.Single(entry => entry.Term == "Mette").Category);

        // nothing changed: a second round sends nothing and makes nothing twice
        var calls = _web.Calls.Count;
        await WebSyncService.SyncOnceAsync();
        Assert.DoesNotContain(_web.Calls.Skip(calls), call => call.StartsWith("PUT", StringComparison.Ordinal) || call.EndsWith("/documents", StringComparison.Ordinal));
        Assert.Equal(2, _web.LiveDocuments(webProject).Count);
        Assert.Equal(2, DocumentService.List(project.Id).Count);
    }

    [Fact]
    public async Task Versions_travel_pass_by_pass_in_both_directions()
    {
        var (project, local, webDocument) = await LinkedDocumentAsync();

        // the website writes: the version in work comes here
        _web.Write(webDocument, "Eins.", "Zwei, im Web.");
        await WebSyncService.SyncOnceAsync();
        Assert.Equal(["Eins.", "Zwei, im Web."], DocumentService.Latest(local.Id).Paragraphs);
        Assert.Equal(2, DocumentService.Get(local.Id)!.CurrentVersion);

        // here: the pass is closed and the next one begins; the website gets both
        DocumentService.ClosePass(local.Id, "Lektorat 1", "Erster Durchgang");
        DocumentService.SaveText(local.Id, 2, ["Eins.", "Zwei, im Web."], ["Eins!", "Zwei, im Web."]);
        await WebSyncService.SyncOnceAsync();
        Assert.Equal(3, webDocument.Versions.Count);
        Assert.Equal(("Lektorat 1", "Erster Durchgang", true), (webDocument.Versions[1].Label, webDocument.Versions[1].Comment, webDocument.Versions[1].IsClosed));
        Assert.Equal(["Eins!", "Zwei, im Web."], webDocument.Latest.Paragraphs);
        Assert.False(webDocument.Latest.IsClosed);

        // the website closes the pass: closed here too
        _web.ClosePass(webDocument, "Fertig");
        await WebSyncService.SyncOnceAsync();
        var latest = DocumentService.Latest(local.Id);
        Assert.Equal((3, true, "Fertig"), (latest.Number, latest.IsClosed, latest.Label));
        Assert.Equal(3, DocumentService.Versions(local.Id).Count);
        Assert.Single(DocumentService.List(project.Id));
    }

    [Fact]
    public async Task A_text_changed_on_both_sides_keeps_both()
    {
        var (_, local, webDocument) = await LinkedDocumentAsync();
        _web.Write(webDocument, "Eins.", "Zwei, im Web geändert.");
        DocumentService.SaveText(local.Id, 1, ["Eins.", "Zwei."], ["Eins.", "Zwei, hier geändert."]);

        await WebSyncService.SyncOnceAsync();

        // the website keeps its text as version 2; this computer's text follows as version 3 – here and there
        var versions = DocumentService.Versions(local.Id);
        Assert.Equal([1, 2, 3], versions.Select(version => version.Number));
        Assert.Equal(["Eins.", "Zwei, im Web geändert."], versions[1].Paragraphs);
        Assert.True(versions[1].IsClosed);
        Assert.Equal(["Eins.", "Zwei, hier geändert."], versions[2].Paragraphs);
        Assert.Equal("Konflikt (ANNA-PC)", versions[2].Label);
        Assert.False(versions[2].IsClosed);
        Assert.Equal(3, DocumentService.Get(local.Id)!.CurrentVersion);
        Assert.Equal(3, webDocument.Versions.Count);
        Assert.Equal(["Eins.", "Zwei, hier geändert."], webDocument.Latest.Paragraphs);
        Assert.Equal(["Eins.", "Zwei, im Web geändert."], webDocument.Versions[1].Paragraphs);
        Assert.True(webDocument.Versions[1].IsClosed);

        // and from here on both are the same again
        var calls = _web.Calls.Count;
        await WebSyncService.SyncOnceAsync();
        Assert.DoesNotContain(_web.Calls.Skip(calls), call => call.StartsWith("PUT", StringComparison.Ordinal));
        Assert.Equal(3, DocumentService.Versions(local.Id).Count);
    }

    [Fact]
    public async Task Remarks_travel_both_ways_with_changes_and_deletions()
    {
        var (_, local, webDocument) = await LinkedDocumentAsync();
        var mine = RemarkService.Add(local.Id, 1, 0, "Eins", "Komma?");
        var customer = _web.AddComment(webDocument, "Bitte so lassen.", isStaff: false, author: "Kundin", paragraph: 1);
        await WebSyncService.SyncOnceAsync();

        var theirs = RemarkService.List(local.Id).Single(remark => remark.WebCommentId == customer.Id);
        Assert.Equal(("Bitte so lassen.", "Kundin", "web", 1), (theirs.Text, theirs.Author, theirs.Source, theirs.Paragraph));
        var sent = _web.LiveComments(webDocument).Single(comment => comment.ClientId == mine.Id);
        Assert.Equal("Komma?", sent.Text);
        Assert.Equal(2, RemarkService.List(local.Id).Count);

        // changed on the website: changed here
        Later();
        _web.Change(customer, text: "Bitte doch ändern.");
        await WebSyncService.SyncOnceAsync();
        Assert.Equal("Bitte doch ändern.", RemarkService.List(local.Id).Single(remark => remark.WebCommentId == customer.Id).Text);

        // ticked off here: ticked off there
        Later();
        RemarkService.SetDone(mine.Id, true);
        await WebSyncService.SyncOnceAsync();
        Assert.True(sent.IsResolved);

        // deleted here: deleted there; deleted there: deleted here
        Later();
        RemarkService.Delete(mine.Id);
        _web.Delete(customer);
        await WebSyncService.SyncOnceAsync();
        Assert.Empty(_web.LiveComments(webDocument));
        Assert.Empty(RemarkService.List(local.Id));
        Assert.Empty(DocumentService.Get(local.Id)!.WebDeletedRemarks);
    }

    [Fact]
    public async Task A_document_deleted_on_one_side_goes_on_the_other_unless_it_changed_there()
    {
        var (project, local, webDocument) = await LinkedDocumentAsync();
        var second = DocumentService.Create(project.Id, "Nachwort", "Ende.");
        var third = DocumentService.Create(project.Id, "Anhang", "Quellen.");
        await WebSyncService.SyncOnceAsync();
        var webProject = _web.Projects.Single();
        Assert.Equal(3, _web.LiveDocuments(webProject).Count);
        var secondThere = _web.LiveDocuments(webProject).Single(document => document.ClientId == second.Id);
        var thirdThere = _web.LiveDocuments(webProject).Single(document => document.ClientId == third.Id);

        // deleted here: deleted there
        DocumentService.Delete(local.Id);
        await WebSyncService.SyncOnceAsync();
        Assert.True(webDocument.IsDeleted);
        Assert.Empty(ProjectService.Get(project.Id)!.WebDeletedDocuments);

        // deleted there, unchanged here: deleted here
        _web.Delete(secondThere);
        await WebSyncService.SyncOnceAsync();
        Assert.Null(DocumentService.Get(second.Id));

        // deleted there, changed here: it stays and goes there again
        _web.Delete(thirdThere);
        DocumentService.SaveText(third.Id, 1, ["Quellen."], ["Quellen und Dank."]);
        await WebSyncService.SyncOnceAsync();
        var again = Assert.Single(_web.LiveDocuments(webProject));
        Assert.Equal(third.Id, again.ClientId);
        Assert.NotEqual(thirdThere.Id, again.Id);
        Assert.Equal(["Quellen und Dank."], again.Latest.Paragraphs);
        Assert.Equal(again.Id, DocumentService.Get(third.Id)!.WebDocumentId);
    }

    [Fact]
    public async Task The_working_time_of_the_editor_goes_to_the_website()
    {
        var (project, local, webDocument) = await LinkedDocumentAsync();

        // keystrokes 20 s apart count; a pause of 3 minutes does not, but the block goes on; a pause of 6 minutes begins a new block
        TimeTracker.Activity(local.Id);
        Later(TimeSpan.FromSeconds(20));
        TimeTracker.Activity(local.Id);
        Later(TimeSpan.FromSeconds(20));
        TimeTracker.Activity(local.Id);
        Later(TimeSpan.FromMinutes(3));
        TimeTracker.Activity(local.Id);
        TimeTracker.Words(local.Id, new KommasKorrektus.Core.Diff.DiffStats(WordsAdded: 3, WordsRemoved: 0, WordsChanged: 1, ParagraphsChanged: 1));
        TimeTracker.Flush();
        Assert.Equal(40, TimeTracker.TodaySeconds(local.Id, project.Id));

        await WebSyncService.SyncOnceAsync();
        var (projectId, block) = Assert.Single(_web.Time.Values);
        Assert.Equal(_web.Projects.Single().Id, projectId);
        Assert.Equal((webDocument.Id, 40, 4, 3, 1), (block.DocumentId, block.Seconds, block.Keystrokes, block.WordsAdded, block.WordsChanged));

        // sent once; a block that grows is sent again and replaces the one there
        var calls = _web.Calls.Count;
        await WebSyncService.SyncOnceAsync();
        Assert.DoesNotContain(_web.Calls.Skip(calls), call => call.EndsWith("/time", StringComparison.Ordinal));
        Later(TimeSpan.FromSeconds(30));
        TimeTracker.Activity(local.Id);
        Later(TimeSpan.FromMinutes(6));
        TimeTracker.Activity(local.Id);
        Later(TimeSpan.FromSeconds(10));
        TimeTracker.Activity(local.Id);
        TimeTracker.Flush();
        await WebSyncService.SyncOnceAsync();
        Assert.Equal([10, 70], _web.Time.Values.Select(entry => entry.Block.Seconds).Order());
        Assert.Equal(80, TimeTracker.TodaySeconds(local.Id, project.Id));
    }

    [Fact]
    public async Task Only_the_computer_that_linked_a_project_syncs_it_until_another_takes_over()
    {
        var (project, local, webDocument) = await LinkedDocumentAsync();

        // as it comes through MatCloud to the laptop: linked by another computer
        KkStore.Save(ProjectService.Get(project.Id)! with { WebSyncDevice = Guid.NewGuid(), WebSyncDeviceName = "LAPTOP" });
        Assert.False(WebSyncService.IsSyncedHere(ProjectService.Get(project.Id)!));
        _web.Write(webDocument, "Eins.", "Zwei, im Web.");
        var calls = _web.Calls.Count;
        await WebSyncService.SyncOnceAsync();
        Assert.Equal(calls, _web.Calls.Count);
        Assert.Equal(1, DocumentService.Latest(local.Id).Number);

        // this computer takes over: it goes on where the link stopped (nothing twice)
        Link(project.Id, _web.Projects.Single());
        await WebSyncService.SyncOnceAsync();
        Assert.Equal(["Eins.", "Zwei, im Web."], DocumentService.Latest(local.Id).Paragraphs);
        Assert.Single(_web.LiveDocuments(_web.Projects.Single()));
        Assert.Single(DocumentService.List(project.Id));

        // linking another project of the website starts over there; ending the link and linking again goes on
        WebSyncService.UnlinkProject(project.Id);
        Assert.Equal(webDocument.Id, DocumentService.Get(local.Id)!.WebDocumentId);
        Link(project.Id, _web.Projects.Single());
        await WebSyncService.SyncOnceAsync();
        Assert.Single(_web.LiveDocuments(_web.Projects.Single()));
        var other = _web.AddProject("Anderes Projekt");
        Link(project.Id, other);
        Assert.Null(DocumentService.Get(local.Id)!.WebDocumentId);
    }

    [Fact]
    public async Task A_device_removed_on_the_website_signs_out()
    {
        await LinkedDocumentAsync();
        _web.RemoveDevices();
        var signedOut = new TaskCompletionSource();
        WebSyncService.StatusChanged += OnStatus;
        try
        {
            WebSyncService.Start();
            await signedOut.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            WebSyncService.StatusChanged -= OnStatus;
        }

        Assert.False(WebSyncService.IsConnected);
        Assert.Equal(WebState.SignedOut, WebSyncService.Status.State);
        Assert.True(ProjectService.List().Single().IsWebLinked); // the link stays for the next sign-in

        void OnStatus(object? sender, WebStatus status)
        {
            if (status.State == WebState.SignedOut)
            {
                signedOut.TrySetResult();
            }
        }
    }

    [Fact]
    public async Task Syncing_now_after_the_device_was_removed_says_so_and_signs_out()
    {
        await LinkedDocumentAsync();
        _web.RemoveDevices();
        var error = await Assert.ThrowsAsync<BusinessException>(() => WebSyncService.SyncOnceAsync());
        Assert.Contains("nicht (mehr) angemeldet", error.Message);
        Assert.False(WebSyncService.IsConnected);
        Assert.Equal(WebState.SignedOut, WebSyncService.Status.State);
    }

    // ---- Helpers ------------------------------------------------------------------------------------------------------

    /// <summary>Signs in (the website confirms at once) and stops the background loop: the tests sync step by step.</summary>
    private static async Task SignInAsync()
    {
        Assert.True(await WebSyncService.ConnectInBrowserAsync(FakeWeb.Address, "ANNA-PC", _ => { }, _ => { }));
        WebSyncService.Stop();
    }

    /// <summary>A project here with a text document "Eins. / Zwei.", linked with a new project of the website and synced once.</summary>
    private async Task<(Project Project, Document Local, FakeWeb.WebDocument Web)> LinkedDocumentAsync()
    {
        await SignInAsync();
        var project = ProjectService.Create(new ProjectInput("Leuchtturm", "", ProjectStatus.InProgress, null, "", 1800, ""));
        var local = DocumentService.Create(project.Id, "Kapitel 1", "Eins.\nZwei.");
        Assert.Equal(["Eins.", "Zwei."], DocumentService.Latest(local.Id).Paragraphs);
        Link(project.Id, _web.AddProject("Der Leuchtturm"));
        await WebSyncService.SyncOnceAsync();
        var web = _web.Documents.Single(document => document.ClientId == local.Id);
        return (project, DocumentService.Get(local.Id)!, web);
    }

    private static Project Link(Guid projectId, FakeWeb.WebProject web) =>
        WebSyncService.LinkProject(projectId, new Contract.ProjectSummary(web.Id, web.Number, web.Title, web.Customer, "InProgress", null));

    /// <summary>The clock of both sides moves on (a minute unless said otherwise).</summary>
    private void Later(TimeSpan? span = null)
    {
        _now += span ?? TimeSpan.FromMinutes(1);
        AppClock.Pin(_now);
    }
}
