using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using KommasKorrektus.Core.Desktop;
using KommasKorrektus.Data;
using KommasKorrektus.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Contract = KommasKorrektus.Core.Desktop.DesktopContract;

namespace KommasKorrektus.Tests.Integration;

/// <summary>
/// The device API of the desktop app over HTTP: the sign-in in the browser (code, confirmation on the page, poll), the token, the projects and the style sheet,
/// documents made on the desktop, versions by the rules of the contract (next, the open one again, the same text, conflict), the Word files, remarks and the
/// working time – and that a client cannot connect a desktop app.
/// </summary>
[Collection(IntegrationCollection.Name)]
public sealed partial class DesktopApiTests : IClassFixture<AppFixture>
{
    private const string EditorEmail = "lektorat-desktop@example.test";
    private const string Password = "Lektorat-Passwort-2026";

    private readonly AppFixture _app;

    public DesktopApiTests(AppFixture app) => _app = app;

    /// <summary>Signs a desktop app in the way a person does: the app asks for a code, the editor confirms it on the page, the app polls its token.</summary>
    private async Task<HttpClient> SignInDeviceAsync(string email = EditorEmail, UserRole role = UserRole.User)
    {
        await _app.EnsureAdminAsync();
        if (!await _app.WithScopeAsync(sp => sp.GetRequiredService<KkDbContext>().User.AnyAsync(u => u.Email == email)))
        {
            await _app.CreateUserAsync(email, Password, role);
        }

        var device = _app.NewClient();
        var start = await (await device.PostAsJsonAsync(Contract.LinkStartRoute, new Contract.LinkRequest("ANNA-PC", "Windows", "1.0.0"))).Content.ReadFromJsonAsync<Contract.LinkStart>();
        Assert.NotNull(start);
        Assert.Matches(CodeShape(), start.Code);
        Assert.Contains($"{Contract.ConfirmPage}?code={start.Code}", start.VerificationUrl);
        Assert.Equal("pending", (await PollAsync(device, start.PollToken)).State);

        var browser = _app.NewClient();
        await AppFixture.LoginAsync(browser, email, Password);
        var page = await AppFixture.TextAsync(browser, $"{Contract.ConfirmPage}?code={start.Code}");
        Assert.Contains(start.Code, page);
        Assert.Contains("ANNA-PC", page);
        var confirmed = await AppFixture.PostFormAsync(browser, $"{Contract.ConfirmPage}?code={start.Code}", new Dictionary<string, string> { ["Code"] = start.Code },
            $"{Contract.ConfirmPage}?handler=Approve");
        Assert.Equal(HttpStatusCode.Redirect, confirmed.StatusCode);

        var state = await PollAsync(device, start.PollToken);
        Assert.Equal("approved", state.State);
        Assert.Equal(email, state.Account!.Email);
        Assert.Equal("expired", (await PollAsync(device, start.PollToken)).State); // the token goes out once
        device.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", state.Token);
        return device;
    }

    private static async Task<Contract.LinkState> PollAsync(HttpClient client, string pollToken) =>
        (await (await client.PostAsJsonAsync(Contract.LinkPollRoute, new Contract.LinkPoll(pollToken))).Content.ReadFromJsonAsync<Contract.LinkState>())!;

    [GeneratedRegex("^[A-Z2-9]{4}-[A-Z2-9]{4}$")]
    private static partial Regex CodeShape();

    [DatabaseFact]
    public async Task A_desktop_app_signs_in_in_the_browser_and_acts_as_its_editor_until_it_is_disconnected()
    {
        var device = await SignInDeviceAsync();
        var account = await device.GetFromJsonAsync<Contract.Account>(Contract.AccountRoute);
        Assert.Equal(EditorEmail, account!.Email);
        Assert.Equal("ANNA-PC", account.DeviceName);
        Assert.Equal(Contract.ProtocolVersion.ToString(), (await device.GetAsync(Contract.AccountRoute)).Headers.GetValues(Contract.ProtocolHeader).Single());

        // without a token, with a wrong one: 401 in German
        var stranger = _app.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.GetAsync(Contract.ProjectsRoute)).StatusCode);
        stranger.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "falsch");
        var refused = await stranger.GetAsync(Contract.ProjectsRoute);
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Contains("nicht (mehr) angemeldet", (await refused.Content.ReadFromJsonAsync<Contract.Error>())!.Message);

        // the editor disconnects it on the page: the token stops working at once
        var browser = _app.NewClient();
        await AppFixture.LoginAsync(browser, EditorEmail, Password);
        var list = await AppFixture.TextAsync(browser, Contract.ConfirmPage);
        Assert.Contains("ANNA-PC", list);
        await AppFixture.PostFormAsync(browser, Contract.ConfirmPage, new Dictionary<string, string>(), $"{Contract.ConfirmPage}?handler=Revoke&id={account.DeviceId}");
        Assert.Equal(HttpStatusCode.Unauthorized, (await device.GetAsync(Contract.AccountRoute)).StatusCode);
    }

    [DatabaseFact]
    public async Task A_client_cannot_connect_a_desktop_app_and_a_refused_code_says_so()
    {
        await _app.EnsureAdminAsync();
        var (customer, _, _) = await _app.CreateCustomerWithDocumentAsync("Desktopkunde");
        await _app.CreateUserAsync("kunde-desktop@example.test", Password, UserRole.Client, customer.Id);
        var app = _app.NewClient();
        var start = await (await app.PostAsJsonAsync(Contract.LinkStartRoute, new Contract.LinkRequest("KUNDE-PC", "macOS", "1.0.0"))).Content.ReadFromJsonAsync<Contract.LinkStart>();

        var client = _app.NewClient();
        await AppFixture.LoginAsync(client, "kunde-desktop@example.test", Password);
        Assert.Contains("Nur das Lektorat", await AppFixture.TextAsync(client, $"{Contract.ConfirmPage}?code={start!.Code}"));

        var editor = _app.NewClient();
        await _app.CreateUserAsync("lektorat-refuse@example.test", Password, UserRole.User);
        await AppFixture.LoginAsync(editor, "lektorat-refuse@example.test", Password);
        await AppFixture.PostFormAsync(editor, $"{Contract.ConfirmPage}?code={start.Code}", new Dictionary<string, string> { ["Code"] = start.Code }, $"{Contract.ConfirmPage}?handler=Refuse");
        Assert.Equal("refused", (await PollAsync(app, start.PollToken)).State);
    }

    [DatabaseFact]
    public async Task Versions_travel_by_number_and_a_conflict_leaves_the_website_text_as_it_is()
    {
        var device = await SignInDeviceAsync();
        var (_, project, _) = await _app.CreateCustomerWithDocumentAsync("Desktopabgleich");
        var projects = await device.GetFromJsonAsync<List<Contract.ProjectSummary>>(Contract.ProjectsRoute);
        Assert.Contains(projects!, p => p.Id == project.Id && p.Customer.Contains("Desktopabgleich"));

        // a document made on the desktop: version 1 exactly as sent, with its Word file
        var docx = global::KommasKorrektus.Core.Documents.DocxBuilder.FromParagraphs(["Erster Absatz.", "Zweiter Absatz."]);
        var clientId = Guid.NewGuid();
        var create = new Contract.DocumentCreate("Kapitel", "kapitel.docx", "Docx", ["Erster Absatz.", "Zweiter Absatz."], Convert.ToBase64String(docx), clientId);
        var created = await (await device.PostAsJsonAsync(Contract.DocumentsRoute(project.Id), create)).Content.ReadFromJsonAsync<Contract.DocumentHead>();
        Assert.Equal(1, created!.CurrentVersion);
        Assert.True(created.CurrentClosed);
        Assert.Equal(Contract.HashOf(["Erster Absatz.", "Zweiter Absatz."]), created.CurrentHash);
        Assert.Equal(docx, await device.GetByteArrayAsync(Contract.FileRoute(created.Id, 1)));

        // sent again (the answer got lost): the same document answers, none is made twice
        var again = await (await device.PostAsJsonAsync(Contract.DocumentsRoute(project.Id), create)).Content.ReadFromJsonAsync<Contract.DocumentHead>();
        Assert.Equal(created.Id, again!.Id);
        Assert.Equal(1, await _app.WithScopeAsync(sp => sp.GetRequiredService<KkDbContext>().Document.CountAsync(d => d.ClientId == clientId)));

        // version 2 in work, written again, then closed; the same text again changes nothing
        var put = await device.PutAsJsonAsync(Contract.VersionRoute(created.Id, 2), new Contract.VersionPut("Working", null, null, ["Erster Absatz!", "Zweiter Absatz."], false));
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        put = await device.PutAsJsonAsync(Contract.VersionRoute(created.Id, 2), new Contract.VersionPut("Working", null, null, ["Erster Absatz!!", "Zweiter Absatz."], false));
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        put = await device.PutAsJsonAsync(Contract.VersionRoute(created.Id, 2), new Contract.VersionPut("Manual", "Durchgang 1", null, ["Erster Absatz!!", "Zweiter Absatz."], true));
        var head = await put.Content.ReadFromJsonAsync<Contract.DocumentHead>();
        Assert.True(head!.CurrentClosed);
        Assert.Equal(HttpStatusCode.OK, (await device.PutAsJsonAsync(Contract.VersionRoute(created.Id, 2),
            new Contract.VersionPut("Manual", "Durchgang 1", null, ["Erster Absatz!!", "Zweiter Absatz."], true))).StatusCode);

        // a closed version is never changed, a gap is no version: 409 with the head as it is
        var conflict = await device.PutAsJsonAsync(Contract.VersionRoute(created.Id, 2), new Contract.VersionPut("Working", null, null, ["Etwas anderes."], false));
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal(2, (await conflict.Content.ReadFromJsonAsync<Contract.DocumentHead>())!.CurrentVersion);
        Assert.Equal(HttpStatusCode.Conflict, (await device.PutAsJsonAsync(Contract.VersionRoute(created.Id, 5), new Contract.VersionPut("Working", null, null, ["x"], false))).StatusCode);

        // a file of the customer as version 3, read back with its file
        var customerFile = global::KommasKorrektus.Core.Documents.DocxBuilder.FromParagraphs(["Erster Absatz vom Kunden.", "Zweiter Absatz."]);
        Assert.Equal(HttpStatusCode.OK, (await device.PutAsJsonAsync(Contract.VersionRoute(created.Id, 3),
            new Contract.VersionPut("Upload", "Datei vom Kunden", null, ["Erster Absatz vom Kunden.", "Zweiter Absatz."], true, "kunde.docx", Convert.ToBase64String(customerFile)))).StatusCode);
        var versions = (await device.GetFromJsonAsync<List<Contract.Version>>(Contract.VersionsRoute(created.Id, 2)))!;
        Assert.Equal([2, 3], versions.Select(v => v.Number));
        Assert.Equal("Durchgang 1", versions[0].Label);
        Assert.True(versions[1].HasFile);
        Assert.Equal(customerFile, await device.GetByteArrayAsync(Contract.FileRoute(created.Id, 3)));

        // the project knows the document; deleting it on the desktop deletes it here
        var state = await device.GetFromJsonAsync<Contract.ProjectState>(Contract.ProjectRoute(project.Id));
        Assert.Contains(state!.Documents, d => d.Id == created.Id && d.CurrentVersion == 3);
        Assert.Equal(HttpStatusCode.NoContent, (await device.DeleteAsync(Contract.DocumentRoute(created.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await device.GetAsync(Contract.DocumentRoute(created.Id))).StatusCode);
    }

    [DatabaseFact]
    public async Task Style_sheet_remarks_and_working_time_come_from_the_desktop_once()
    {
        var device = await SignInDeviceAsync();
        var (_, project, document) = await _app.CreateCustomerWithDocumentAsync("Desktopextras");

        // the style sheet is merged: new entries come in, empty fields are filled, nothing goes
        await _app.WithScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<KkDbContext>();
            db.StyleEntry.Add(new StyleEntry { ProjectId = project.Id, Category = StyleCategory.Place, Term = "Kerrin" });
            await db.SaveChangesAsync();
        });
        var merged = await (await device.PostAsJsonAsync(Contract.StyleSheetRoute(project.Id), new[]
        {
            new Contract.StyleEntry("Place", "kerrin", "nie Kehrin", null),
            new Contract.StyleEntry("Character", "Jannes", null, "der Wärter"),
        })).Content.ReadFromJsonAsync<List<Contract.StyleEntry>>();
        Assert.Equal(2, merged!.Count);
        Assert.Equal("nie Kehrin", merged.Single(e => e.Term == "Kerrin").Decision);

        // a remark of the desktop stays one when it is sent twice; ticked off; deleted
        var clientId = Guid.NewGuid();
        var remark = new Contract.CommentPut(clientId, 2, 1, "Rabe", "Welcher Rabe?", false);
        var first = await (await device.PostAsJsonAsync(Contract.CommentsRoute(document.Id), remark)).Content.ReadFromJsonAsync<Contract.Comment>();
        var again = await (await device.PostAsJsonAsync(Contract.CommentsRoute(document.Id), remark)).Content.ReadFromJsonAsync<Contract.Comment>();
        Assert.Equal(first!.Id, again!.Id);
        Assert.True(first.IsStaff);
        var done = await (await device.PutAsJsonAsync(Contract.CommentRoute(document.Id, first.Id), remark with { IsResolved = true })).Content.ReadFromJsonAsync<Contract.Comment>();
        Assert.True(done!.IsResolved);
        Assert.Single(await device.GetFromJsonAsync<List<Contract.Comment>>(Contract.CommentsRoute(document.Id)) ?? []);
        await device.DeleteAsync(Contract.CommentRoute(document.Id, first.Id));
        Assert.Empty(await device.GetFromJsonAsync<List<Contract.Comment>>(Contract.CommentsRoute(document.Id)) ?? []);

        // working time: a block that grew replaces the one there
        var block = new Contract.TimeBlock(Guid.NewGuid(), document.Id, DateTime.UtcNow.AddMinutes(-30), DateTime.UtcNow.AddMinutes(-20), 540, 900, 12, 3, 4);
        Assert.Equal(1, (await (await device.PostAsJsonAsync(Contract.TimeRoute(project.Id), new[] { block })).Content.ReadFromJsonAsync<Contract.TimeResult>())!.Saved);
        await device.PostAsJsonAsync(Contract.TimeRoute(project.Id), new[] { block with { End = DateTime.UtcNow, Seconds = 1200, WordsAdded = 20 } });
        var (entries, activity) = await _app.WithScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<KkDbContext>();
            var rows = await db.TimeEntry.AsNoTracking().Where(t => t.ClientId == block.ClientId).ToListAsync();
            var work = await db.WorkActivity.AsNoTracking().Where(a => a.TimeEntryId == rows[0].Id).ToListAsync();
            return (rows, work);
        });
        var entry = Assert.Single(entries);
        Assert.Equal((1200, TimeEntryKind.Auto, document.Id), (entry.Seconds, entry.Kind, entry.DocumentId!.Value));
        Assert.Equal(20, Assert.Single(activity).WordsAdded);
    }
}
