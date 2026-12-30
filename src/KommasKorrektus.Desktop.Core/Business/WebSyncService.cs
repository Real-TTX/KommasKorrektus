using KommasKorrektus.Core.Desktop;
using KommasKorrektus.Core.Diff;
using KommasKorrektus.Core.Writing;
using KommasKorrektus.Desktop.Core.Infrastructure;
using KommasKorrektus.Desktop.Core.Models;
using Contract = KommasKorrektus.Core.Desktop.DesktopContract;

namespace KommasKorrektus.Desktop.Core.Business;

public enum WebState
{
    Off,
    Connecting,
    Online,
    Syncing,
    Offline,
    SignedOut,
}

/// <summary>What the connection to the website does right now (settings, the foot of the menu).</summary>
public sealed record WebStatus(WebState State, string Message, DateTimeOffset? LastSync = null);

/// <summary>
/// The connection to the website (KommasKorrektus on the server, <see cref="DesktopContract"/>): signing this computer in (in the browser: a code confirmed by
/// the editor on the website) and out, linking a project with a project there, and one background loop that keeps every linked project the same on both sides,
/// automatically and in both directions:
///   - the style sheet is merged (entries are added on both sides, nothing is deleted);
///   - documents made on one side appear on the other; a document deleted on one side goes on the other;
///   - the versions travel by number (version n is the same on both sides). When only one side changed since the last sync, its versions go to the other.
///     When both changed, the website keeps its versions and this computer's text goes behind them as versions of their own ("Konflikt …"): nothing is lost;
///   - remarks travel both ways (written, changed, ticked off, deleted; the last change wins);
///   - the working time recorded in the editor goes to the project there.
/// An archived project is not synced (it is read-only here). Without network the loop waits and tries again; a device removed on the website signs out.
/// </summary>
public static class WebSyncService
{
    private const int IntervalSeconds = 30;
    private const int AsideBase = 1_000_000;
    private const string NotConnected = "Nicht mit der Website verbunden";

    private static readonly object Gate = new();
    private static CancellationTokenSource? _stop;
    private static CancellationTokenSource _kick = new();
    private static Task? _loop;
    private static WebStatus _status = new(WebState.Off, NotConnected);

    /// <summary>Raised when <see cref="Status"/> changes (any thread).</summary>
    public static event EventHandler<WebStatus>? StatusChanged;

    public static WebStatus Status => _status;

    public static bool IsConnected => SettingsService.Get() is var settings && settings.Web.IsConnected && settings.Web.Address == settings.WebAddress;

    // ---- Sign-in ----------------------------------------------------------------------------------------------------

    /// <summary>
    /// Signs this computer in at the website in the browser: the website answers a code, <paramref name="onCode"/> shows it, <paramref name="openAddress"/> opens the
    /// page where the editor confirms it; then this waits until it is confirmed, refused or expired (false: <paramref name="cancellationToken"/> ended the wait).
    /// The device token is kept protected; the linked projects are synced from now on.
    /// </summary>
    public static async Task<bool> ConnectInBrowserAsync(string address, string deviceName, Action<Contract.LinkStart> onCode, Action<string> openAddress,
        CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureConfigurationEditable();
        var url = SettingsService.NormalizeWebAddress(address);
        if (url.Length == 0)
        {
            throw new BusinessException("Bitte die Adresse der Website angeben.", nameof(AppSettings.WebAddress));
        }

        deviceName = string.IsNullOrWhiteSpace(deviceName) ? AppInfo.MachineName : deviceName.Trim();
        if (IsConnected)
        {
            await DisconnectAsync();
        }

        SetStatus(new WebStatus(WebState.Connecting, "Warte auf die Bestätigung im Browser …"));
        try
        {
            using var client = WebClient.Create(url, null);
            var start = await client.StartLinkAsync(deviceName, cancellationToken);
            onCode(start);
            openAddress(start.VerificationUrl);
            var deadline = DateTimeOffset.UtcNow.AddSeconds(start.ExpiresInSeconds);
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(start.IntervalSeconds, 1, 10)), cancellationToken);
                var state = await client.PollLinkAsync(start.PollToken, cancellationToken);
                switch (state.State)
                {
                    case "approved" when state.Token is { Length: > 0 } token && state.Account is { } account:
                        Complete(url, token, account);
                        return true;
                    case "refused":
                        throw new BusinessException("Die Anmeldung wurde auf der Website abgelehnt.");
                    case "expired":
                        throw new BusinessException("Der Code ist abgelaufen. Starte die Anmeldung noch einmal.");
                }

                if (DateTimeOffset.UtcNow > deadline)
                {
                    throw new BusinessException("Der Code ist abgelaufen. Starte die Anmeldung noch einmal.");
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            SetStatus(new WebStatus(WebState.Off, NotConnected));
            return false;
        }
        catch (BusinessException)
        {
            SetStatus(new WebStatus(WebState.Off, NotConnected));
            throw;
        }
        catch (Exception exception) when (exception is WebException or HttpRequestException or TaskCanceledException or UriFormatException or System.Text.Json.JsonException)
        {
            SetStatus(new WebStatus(WebState.Off, NotConnected));
            throw exception is WebException web
                ? new BusinessException(web.Message, nameof(AppSettings.WebAddress))
                : new BusinessException($"Die Website ist unter {url} nicht erreichbar.", nameof(AppSettings.WebAddress));
        }
    }

    /// <summary>Signs this computer out (the website forgets the device); the links of the projects and everything here stay.</summary>
    public static async Task DisconnectAsync()
    {
        var settings = SettingsService.Get();
        Stop();
        if (settings.Web.IsConnected && await Task.Run(() => ReadToken(settings.Web)) is { } token)
        {
            try
            {
                using var client = WebClient.Create(settings.Web.Address, token);
                await client.LogoutAsync(CancellationToken.None);
            }
            catch (Exception exception) when (exception is WebException or HttpRequestException or TaskCanceledException)
            {
                Log.Warning($"Logout at the website failed ({exception.Message}); signing out locally");
            }
        }

        Forget(settings.Web);
        SetStatus(new WebStatus(WebState.Off, NotConnected));
    }

    // ---- Projects ---------------------------------------------------------------------------------------------------

    /// <summary>The projects on the website (to link one).</summary>
    public static async Task<IReadOnlyList<Contract.ProjectSummary>> ProjectsAsync(CancellationToken cancellationToken = default)
    {
        using var client = await ClientOrThrowAsync(cancellationToken);
        try
        {
            return await client.ProjectsAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is WebException or HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            throw Unreachable(exception);
        }
    }

    /// <summary>The name a linked project shows: "P-2026-004 · Titel (Kunde)".</summary>
    public static string NameOf(Contract.ProjectSummary project) =>
        $"{project.Number} · {project.Title}{(project.Customer.Length > 0 ? $" ({project.Customer})" : "")}";

    /// <summary>Whether this computer keeps the project the same with the website (it linked it); the others get it through MatCloud.</summary>
    public static bool IsSyncedHere(Project project) => project.IsWebLinked && project.WebSyncDevice == SettingsService.InstallId();

    /// <summary>
    /// Links a project with a project on the website: from the next round on, its documents, remarks, style sheet and working time are kept the same there
    /// (documents of both sides appear on the other), by this computer. Another link before is ended; linking the same project again (here or on another
    /// computer) goes on where it stopped and lets this computer do the sync.
    /// </summary>
    public static Project LinkProject(Guid projectId, Contract.ProjectSummary webProject)
    {
        using var gate = DataGate.Enter();
        var project = AccessGuard.EnsureWritable(projectId);
        if (!IsConnected)
        {
            throw new BusinessException("Melde die Desktop-App zuerst bei der Website an (Einstellungen › Website).");
        }

        var other = ProjectService.List().FirstOrDefault(candidate => candidate.Id != projectId && candidate.WebProjectId == webProject.Id);
        if (other is not null)
        {
            throw new BusinessException($"„{other.Title}“ ist schon mit diesem Projekt der Website verknüpft.", nameof(Project.WebProjectId));
        }

        // the links of the documents belong to another project of the website: they start over
        var sameAsBefore = project.WebLinkedProjectId == webProject.Id;
        if (!sameAsBefore)
        {
            ClearDocumentLinks(projectId);
        }

        var linked = project with
        {
            WebProjectId = webProject.Id,
            WebProjectName = NameOf(webProject),
            WebLinkedProjectId = webProject.Id,
            WebSyncDevice = SettingsService.InstallId(),
            WebSyncDeviceName = AppInfo.MachineName,
            WebDeletedDocuments = sameAsBefore ? project.WebDeletedDocuments : [],
            UpdateDate = AppClock.Stamp(),
        };
        KkStore.Save(linked);
        DataEvents.Raise(EntityKind.Project, projectId, projectId);
        Log.Info($"Project {projectId} linked with web project {webProject.Id}");
        Kick();
        return linked;
    }

    /// <summary>Ends the link: both sides keep what they have, nothing is synced any more (linked again, it goes on where it stopped).</summary>
    public static Project UnlinkProject(Guid projectId)
    {
        using var gate = DataGate.Enter();
        var project = AccessGuard.EnsureWritable(projectId);
        var unlinked = project with { WebProjectId = null, WebProjectName = "", WebSyncDevice = null, WebSyncDeviceName = "", UpdateDate = AppClock.Stamp() };
        KkStore.Save(unlinked);
        DataEvents.Raise(EntityKind.Project, projectId, projectId);
        return unlinked;
    }

    // ---- The loop ---------------------------------------------------------------------------------------------------

    /// <summary>Starts the background loop when this computer is signed in.</summary>
    public static void Start()
    {
        if (!IsConnected)
        {
            SetStatus(new WebStatus(WebState.Off, NotConnected));
            return;
        }

        lock (Gate)
        {
            if (_loop is { IsCompleted: false })
            {
                return;
            }

            _stop = new CancellationTokenSource();
            var token = _stop.Token;
            _loop = Task.Run(() => RunAsync(token), token);
        }
    }

    public static void Stop()
    {
        lock (Gate)
        {
            _stop?.Cancel();
            _stop = null;
            _kick.Cancel();
        }

        try
        {
            _loop?.Wait(TimeSpan.FromSeconds(3));
        }
        catch (AggregateException)
        {
        }

        _loop = null;
    }

    /// <summary>Something changed here (a save, a remark): sync soon instead of waiting.</summary>
    public static void Kick()
    {
        lock (Gate)
        {
            _kick.Cancel();
        }
    }

    /// <summary>
    /// One round over every linked project (tests, "Jetzt abgleichen" waits for it). A problem is a <see cref="BusinessException"/> with the website's message;
    /// a device removed on the website signs out, as in the background.
    /// </summary>
    public static async Task SyncOnceAsync(CancellationToken cancellationToken = default)
    {
        var web = SettingsService.Get().Web;
        using var client = await ClientOrThrowAsync(cancellationToken);
        try
        {
            await RoundAsync(client, cancellationToken);
            SetStatus(new WebStatus(WebState.Online, "Mit der Website abgeglichen", DateTimeOffset.Now));
        }
        catch (WebException exception) when (exception.IsUnauthorized)
        {
            SignedOut(web, "Diese Desktop-App wurde auf der Website getrennt – bitte neu anmelden.");
            throw new BusinessException(exception.Message);
        }
        catch (Exception exception) when (exception is WebException or HttpRequestException or IOException or System.Text.Json.JsonException
                                              || (exception is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw Unreachable(exception);
        }
    }

    /// <summary>Tests start disconnected.</summary>
    internal static void ResetForTests()
    {
        Stop();
        _status = new WebStatus(WebState.Off, NotConnected);
    }

    private static async Task RunAsync(CancellationToken stopToken)
    {
        var delay = TimeSpan.FromSeconds(5);
        while (!stopToken.IsCancellationRequested)
        {
            CancellationToken kickToken;
            lock (Gate)
            {
                if (_kick.IsCancellationRequested)
                {
                    _kick.Dispose();
                    _kick = new CancellationTokenSource();
                }

                kickToken = _kick.Token;
            }

            var web = SettingsService.Get().Web;
            var token = ReadToken(web);
            if (IsConnected && token is null && OperatingSystem.IsLinux() && await LinuxApp.WaitForKeyringAsync(stopToken,
                    () => SetStatus(new WebStatus(WebState.Offline, "Schlüsselbund gesperrt – zum Entsperren die App neu starten", _status.LastSync))))
            {
                continue; // still signed in: a computer that signs in without a password has a closed keyring
            }

            if (!IsConnected || token is null)
            {
                SignedOut(web, "Der Zugang zur Website fehlt – bitte neu anmelden.");
                return;
            }

            TimeSpan wait;
            try
            {
                using var client = WebClient.Create(web.Address, token);
                SetStatus(_status with { State = WebState.Syncing, Message = "Gleiche mit der Website ab …" });
                await RoundAsync(client, stopToken);
                SetStatus(new WebStatus(WebState.Online, "Mit der Website abgeglichen", DateTimeOffset.Now));
                delay = TimeSpan.FromSeconds(5);
                wait = TimeSpan.FromSeconds(IntervalSeconds);
            }
            catch (OperationCanceledException) when (stopToken.IsCancellationRequested)
            {
                return;
            }
            catch (WebException exception) when (exception.IsUnauthorized)
            {
                SignedOut(web, "Diese Desktop-App wurde auf der Website getrennt – bitte neu anmelden.");
                return;
            }
            catch (Exception exception) when (exception is WebException or HttpRequestException or TaskCanceledException or IOException or System.Text.Json.JsonException)
            {
                Log.Warning($"Web sync: {exception.GetType().Name}: {exception.Message}");
                SetStatus(new WebStatus(WebState.Offline, exception is WebException ? exception.Message : "Website nicht erreichbar – neuer Versuch folgt", _status.LastSync));
                wait = delay;
                delay = TimeSpan.FromSeconds(Math.Min(120, delay.TotalSeconds * 2));
            }

            try
            {
                using var waitToken = CancellationTokenSource.CreateLinkedTokenSource(stopToken, kickToken);
                await Task.Delay(wait, waitToken.Token);
            }
            catch (OperationCanceledException) when (stopToken.IsCancellationRequested)
            {
                return;
            }
            catch (OperationCanceledException)
            {
                // a local change: a little pause so that a burst of saves is one round
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(2), stopToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    private static async Task RoundAsync(WebClient client, CancellationToken ct)
    {
        TimeTracker.Flush();
        foreach (var project in ProjectService.List().Where(project => IsSyncedHere(project) && !project.IsArchived))
        {
            await SyncProjectAsync(client, project.Id, ct);
        }
    }

    // ---- One project ------------------------------------------------------------------------------------------------

    private static async Task SyncProjectAsync(WebClient client, Guid projectId, CancellationToken ct)
    {
        if (ProjectService.Get(projectId) is not { WebProjectId: { } webProjectId } project)
        {
            return;
        }

        // what was deleted here goes there first (else it would come back)
        foreach (var webDocumentId in project.WebDeletedDocuments)
        {
            await client.DeleteDocumentAsync(webDocumentId, ct);
        }

        if (project.WebDeletedDocuments.Count > 0)
        {
            RemoveDeletedDocuments(projectId, project.WebDeletedDocuments);
        }

        Contract.ProjectState state;
        try
        {
            state = await client.ProjectAsync(webProjectId, ct);
        }
        catch (WebException exception) when (exception.IsNotFound)
        {
            Log.Warning($"Web project {webProjectId} is gone: project {projectId} is unlinked");
            UnlinkProject(projectId);
            return;
        }

        // the style sheet: merged on both sides
        var merged = await client.MergeStyleAsync(webProjectId, project.StyleSheet.Select(entry => new Contract.StyleEntry(entry.Category.ToString(), entry.Term,
            NullIfEmpty(entry.Decision), NullIfEmpty(entry.Note))).ToList(), ct);
        MergeStyle(projectId, merged);

        var heads = state.Documents.ToDictionary(head => head.Id);
        foreach (var document in KkStore.Load<Document>(projectId))
        {
            if (document.WebDocumentId is not { } webId)
            {
                await CreateOnWebAsync(client, webProjectId, document, ct);
            }
            else if (heads.TryGetValue(webId, out var head))
            {
                await SyncDocumentAsync(client, document.Id, head, ct);
            }
            else if (DeletedOnWeb(document) && KkStore.Find<Document>(document.Id) is { } kept)
            {
                await CreateOnWebAsync(client, webProjectId, kept, ct);
            }
        }

        var known = KkStore.Load<Document>(projectId).Select(document => document.WebDocumentId).OfType<long>().ToHashSet();
        foreach (var head in state.Documents.Where(head => !known.Contains(head.Id)))
        {
            await CreateFromWebAsync(client, projectId, head, ct);
        }

        foreach (var document in KkStore.Load<Document>(projectId).Where(document => document.IsWebLinked))
        {
            await SyncRemarksAsync(client, document.Id, ct);
        }

        await PushTimeAsync(client, projectId, webProjectId, ct);
    }

    // ---- Documents and versions -------------------------------------------------------------------------------------

    /// <summary>A document made here goes there with its first version (and its Word file); its other versions follow with the sync.</summary>
    private static async Task CreateOnWebAsync(WebClient client, long webProjectId, Document document, CancellationToken ct)
    {
        var first = KkStore.LoadChildren<DocumentVersion>(document.Id).FirstOrDefault(version => version.Number == 1);
        if (first is null)
        {
            return; // its versions are still on their way from the cloud
        }

        byte[]? file = null;
        if (document.OriginalFileId is { } fileId)
        {
            file = FileService.Read(fileId);
            if (file is null)
            {
                return; // the original is still on its way from the cloud
            }
        }

        var head = await client.CreateDocumentAsync(webProjectId, new Contract.DocumentCreate(document.Title,
            document.FileName.Length > 0 ? document.FileName : document.Title + ".txt", document.Kind.ToString(), first.Paragraphs,
            file is null ? null : Convert.ToBase64String(file), document.Id), ct);
        using (DataGate.Enter())
        {
            if (KkStore.Find<Document>(document.Id) is not { } current)
            {
                return;
            }

            SaveLink(current with { WebDocumentId = head.Id }, 1, Contract.HashOf(first.Paragraphs), true);
        }

        Log.Info($"Document {document.Id} created on the website as {head.Id}");
        await SyncDocumentAsync(client, document.Id, head, ct);
    }

    /// <summary>A document made on the website comes here with all its versions and files.</summary>
    private static async Task CreateFromWebAsync(WebClient client, Guid projectId, Contract.DocumentHead head, CancellationToken ct)
    {
        var versions = await client.VersionsAsync(head.Id, 1, ct);
        if (versions.Count == 0)
        {
            return;
        }

        var files = await FilesOfAsync(client, head.Id, versions, _ => true, ct);
        using var gate = DataGate.Enter();
        if (KkStore.Load<Document>(projectId).Any(document => document.WebDocumentId == head.Id) || ProjectService.Get(projectId) is not { IsWebLinked: true })
        {
            return;
        }

        var now = AppClock.Stamp();
        var document = new Document
        {
            ProjectId = projectId,
            Title = head.Title,
            FileName = head.FileName,
            Kind = Enum.TryParse<DocumentKind>(head.Kind, out var kind) ? kind : DocumentKind.Text,
            WebDocumentId = head.Id,
            CreateDate = now,
            UpdateDate = now,
        };
        KkStore.InTransaction(() =>
        {
            KkStore.Save(document);
            ApplyVersions(document, versions, files);
        });
        var latest = KkStore.LoadChildren<DocumentVersion>(document.Id).MaxBy(version => version.Number)!;
        SaveLink(KkStore.Find<Document>(document.Id)!, latest.Number, Contract.HashOf(latest.Paragraphs), latest.IsClosed);
        Log.Info($"Document {head.Id} of the website came here as {document.Id}");
        DataEvents.Raise(EntityKind.Document, projectId, document.Id, isRemote: true);
    }

    /// <summary>
    /// Keeps one document the same on both sides. The state of the last sync (number, fingerprint, closed) tells which side changed: one side → its versions go
    /// to the other; both → the website's versions take their numbers here and this computer's versions go behind them (the first named "Konflikt …").
    /// </summary>
    private static async Task SyncDocumentAsync(WebClient client, Guid documentId, Contract.DocumentHead head, CancellationToken ct, bool afterConflict = false)
    {
        if (KkStore.Find<Document>(documentId) is not { } document)
        {
            return;
        }

        var versions = LocalVersions(documentId);
        if (versions.Count == 0)
        {
            return;
        }

        var latest = versions[^1];
        var synced = Math.Min(document.WebSyncedVersion, head.CurrentVersion);
        var localChanged = latest.Number != document.WebSyncedVersion || Contract.HashOf(latest.Paragraphs) != document.WebSyncedHash || latest.IsClosed != document.WebSyncedClosed;
        var webChanged = head.CurrentVersion != document.WebSyncedVersion || head.CurrentHash != document.WebSyncedHash || head.CurrentClosed != document.WebSyncedClosed;
        if (!localChanged && !webChanged)
        {
            return;
        }

        if (localChanged && !webChanged)
        {
            await PushAsync(client, document, versions.Where(version => version.Number >= Math.Max(2, synced)).ToList(), ct, afterConflict);
            return;
        }

        var webVersions = await client.VersionsAsync(head.Id, Math.Max(1, synced), ct);
        var files = await FilesOfAsync(client, head.Id, webVersions, number => NeedsFile(document, versions, synced, number), ct);
        List<DocumentVersion> aside;
        using (DataGate.Enter())
        {
            // the text here may have changed while the website answered: the next round sees it
            var now = LocalVersions(documentId);
            if (now.Count != versions.Count || Contract.HashOf(now[^1].Paragraphs) != Contract.HashOf(latest.Paragraphs) || KkStore.Find<Document>(documentId) is not { } current)
            {
                return;
            }

            aside = localChanged
                ? now.Where(version => version.Number > synced || (version.Number == synced
                    && (Contract.HashOf(version.Paragraphs) != document.WebSyncedHash || version.IsClosed != document.WebSyncedClosed))).ToList()
                : [];
            KkStore.InTransaction(() =>
            {
                var index = 0;
                foreach (var version in aside)
                {
                    KkStore.Save(version with { Number = AsideBase + index++ });
                }

                ApplyVersions(current, webVersions, files);
            });
            var webLatest = webVersions.Count > 0 ? webVersions[^1] : null;
            var reached = LocalVersions(documentId).Where(version => version.Number < AsideBase).MaxBy(version => version.Number)!;
            SaveLink(KkStore.Find<Document>(documentId)!, reached.Number, Contract.HashOf(reached.Paragraphs), reached.IsClosed);
            if (aside.Count > 0)
            {
                AppendAside(documentId, aside, reached.Number);
                Log.Info($"Document {documentId}: changed here and on the website; this computer's text went behind version {webLatest?.Number}");
            }
        }

        DataEvents.Raise(EntityKind.Version, document.ProjectId, documentId, isRemote: true);
        if (aside.Count > 0 && KkStore.Find<Document>(documentId) is { } moved)
        {
            await PushAsync(client, moved, LocalVersions(documentId).Where(version => version.Number > moved.WebSyncedVersion).ToList(), ct, afterConflict: true);
        }
    }

    /// <summary>Sends versions of this computer (in their order); a conflict on the way starts the document over (once).</summary>
    private static async Task PushAsync(WebClient client, Document document, IReadOnlyList<DocumentVersion> versions, CancellationToken ct, bool afterConflict)
    {
        Contract.DocumentHead? head = null;
        DocumentVersion? last = null;
        foreach (var version in versions)
        {
            byte[]? file = null;
            if (version.SourceFileId is { } fileId && (file = FileService.Read(fileId)) is null)
            {
                break; // the customer's file is still on its way from the cloud
            }

            var put = new Contract.VersionPut(version.Origin.ToString(), NullIfEmpty(version.Label), NullIfEmpty(version.Comment), version.Paragraphs, version.IsClosed,
                file is null ? null : StoredFileName(version.SourceFileId), file is null ? null : Convert.ToBase64String(file));
            var (applied, answer) = await client.PutVersionAsync(document.WebDocumentId!.Value, version.Number, put, ct);
            head = answer;
            if (!applied)
            {
                if (!afterConflict)
                {
                    await SyncDocumentAsync(client, document.Id, answer, ct, afterConflict: true);
                }

                return;
            }

            last = version;
        }

        if (last is null || head is null)
        {
            return;
        }

        using var gate = DataGate.Enter();
        if (KkStore.Find<Document>(document.Id) is { } current && LocalVersions(document.Id).FirstOrDefault(version => version.Number == last.Number) is { } now
            && Contract.HashOf(now.Paragraphs) == Contract.HashOf(last.Paragraphs) && now.IsClosed == last.IsClosed)
        {
            SaveLink(current, last.Number, Contract.HashOf(last.Paragraphs), last.IsClosed);
        }
    }

    /// <summary>
    /// The website deleted the document: it goes here too – unless it changed here since, then it stays and becomes a document of the website again (true: the
    /// caller sends it there).
    /// </summary>
    private static bool DeletedOnWeb(Document document)
    {
        using var gate = DataGate.Enter();
        var latest = LocalVersions(document.Id).LastOrDefault();
        var unchanged = latest is null || (latest.Number == document.WebSyncedVersion && Contract.HashOf(latest.Paragraphs) == document.WebSyncedHash);
        if (!unchanged)
        {
            KkStore.Save(document with { WebDocumentId = null, WebSyncedVersion = 0, WebSyncedHash = "", WebSyncedClosed = false, WebDeletedRemarks = [], UpdateDate = AppClock.Stamp() });
            foreach (var remark in KkStore.LoadChildren<Remark>(document.Id).Where(remark => remark.WebCommentId is not null))
            {
                KkStore.Save(remark with { WebCommentId = null, WebUpdated = null, WebSyncedAt = null, UpdateDate = AppClock.Stamp() });
            }

            Log.Info($"Document {document.Id} was deleted on the website but changed here: it goes there again");
            return true;
        }

        var when = AppClock.Stamp();
        var keep = SyncService.IsConnected;
        KkStore.InTransaction(() =>
        {
            foreach (var kind in new[] { EntityKind.Version, EntityKind.Remark, EntityKind.TimeBlock })
            {
                foreach (var id in kind == EntityKind.TimeBlock
                             ? KkStore.Load<TimeBlock>(document.ProjectId).Where(block => block.DocumentId == document.Id).Select(block => block.Id).ToList()
                             : KkStore.ChildIds(kind, document.Id))
                {
                    KkStore.Delete(kind, id, when, keep);
                }
            }

            foreach (var id in KkStore.ChildIds(EntityKind.File, document.Id))
            {
                FileService.Delete(id, when, keep);
            }

            KkStore.Delete(EntityKind.Document, document.Id, when, keep);
        });
        Log.Info($"Document {document.Id} was deleted on the website: deleted here too");
        DataEvents.Raise(EntityKind.Document, document.ProjectId, document.Id, isRemote: true);
        return false;
    }

    /// <summary>Puts versions of the website in by their numbers (a version that is here is replaced; an open one before a new one is closed); their files with them.</summary>
    private static void ApplyVersions(Document document, IReadOnlyList<Contract.Version> versions, IReadOnlyDictionary<int, (byte[] Bytes, string FileName)> files)
    {
        var now = AppClock.Stamp();
        foreach (var web in versions)
        {
            var local = LocalVersions(document.Id);
            var existing = local.FirstOrDefault(version => version.Number == web.Number);
            var before = local.LastOrDefault(version => version.Number < web.Number);
            if (existing is null && local.LastOrDefault(version => version.Number < AsideBase) is { IsClosed: false } open && open.Number < web.Number)
            {
                KkStore.Save(open with { IsClosed = true, Origin = VersionOrigin.Manual, UpdateDate = now });
            }

            var paragraphs = DocumentService.Normalize(web.Paragraphs);
            var stats = before is null ? DiffStats.None : DocumentDiff.Stats(DocumentDiff.Compare(before.Paragraphs, paragraphs));
            var origin = Enum.TryParse<VersionOrigin>(web.Origin, out var parsed) ? parsed : VersionOrigin.Manual;
            var version = (existing ?? new DocumentVersion { ProjectId = document.ProjectId, DocumentId = document.Id, CreateDate = now }) with
            {
                Number = web.Number,
                Label = web.Label ?? "",
                Comment = web.Comment ?? "",
                Origin = origin,
                Paragraphs = paragraphs,
                IsClosed = web.IsClosed,
                Words = TextMetrics.CountWords(paragraphs),
                Characters = TextMetrics.CountCharacters(paragraphs),
                WordsAdded = stats.WordsAdded,
                WordsRemoved = stats.WordsRemoved,
                WordsChanged = stats.WordsChanged,
                UpdateDate = now,
            };
            if (files.TryGetValue(web.Number, out var file))
            {
                var stored = FileService.Store(document.ProjectId, document.Id, file.FileName, file.Bytes);
                if (web.Number == 1)
                {
                    document = (KkStore.Find<Document>(document.Id) ?? document) with { OriginalFileId = stored.Id };
                    KkStore.Save(document);
                }
                else
                {
                    version = version with { SourceFileId = stored.Id };
                }
            }

            KkStore.Save(version);
        }

        DocumentService.RefreshLatest(document.Id);
    }

    /// <summary>The versions of this computer that went aside behind the ones of the website: the first named "Konflikt …", all closed but the last.</summary>
    private static void AppendAside(Guid documentId, IReadOnlyList<DocumentVersion> aside, int after)
    {
        var now = AppClock.Stamp();
        var latest = LocalVersions(documentId).Where(version => version.Number < AsideBase).MaxBy(version => version.Number);
        KkStore.InTransaction(() =>
        {
            if (latest is { IsClosed: false })
            {
                KkStore.Save(latest with { IsClosed = true, Origin = VersionOrigin.Manual, UpdateDate = now });
            }

            for (var index = 0; index < aside.Count; index++)
            {
                var version = aside[index];
                var isLast = index == aside.Count - 1;
                KkStore.Save(version with
                {
                    Number = after + 1 + index,
                    Label = index == 0 ? $"Konflikt ({AppInfo.MachineName})" : version.Label,
                    IsClosed = !isLast || version.IsClosed,
                    Origin = !isLast && !version.IsClosed ? VersionOrigin.Manual : version.Origin,
                    UpdateDate = now,
                });
            }
        });
        DocumentService.RefreshLatest(documentId);
    }

    /// <summary>Whether the file of version <paramref name="number"/> has to come from the website: not when this computer has the same version with its file already.</summary>
    private static bool NeedsFile(Document document, IReadOnlyList<DocumentVersion> versions, int synced, int number)
    {
        var local = versions.FirstOrDefault(version => version.Number == number);
        var hasFile = number == 1 ? document.OriginalFileId is not null : local?.SourceFileId is not null;
        var same = local is not null && (number < synced || (number == synced && Contract.HashOf(local.Paragraphs) == document.WebSyncedHash));
        return !(hasFile && same);
    }

    /// <summary>The Word files of the versions that have one (number → bytes and name); they are kept as files of the document when the versions are put in.</summary>
    private static async Task<IReadOnlyDictionary<int, (byte[] Bytes, string FileName)>> FilesOfAsync(WebClient client, long webDocumentId,
        IReadOnlyList<Contract.Version> versions, Func<int, bool> needed, CancellationToken ct)
    {
        var files = new Dictionary<int, (byte[] Bytes, string FileName)>();
        foreach (var version in versions.Where(version => version.HasFile && needed(version.Number)))
        {
            if (await client.FileAsync(webDocumentId, version.Number, ct) is { } file)
            {
                files[version.Number] = file;
            }
        }

        return files;
    }

    // ---- Remarks ----------------------------------------------------------------------------------------------------

    private static async Task SyncRemarksAsync(WebClient client, Guid documentId, CancellationToken ct)
    {
        if (KkStore.Find<Document>(documentId) is not { WebDocumentId: { } webId } document)
        {
            return;
        }

        foreach (var deleted in document.WebDeletedRemarks)
        {
            await client.DeleteCommentAsync(webId, deleted, ct);
        }

        if (document.WebDeletedRemarks.Count > 0)
        {
            using var gate = DataGate.Enter();
            if (KkStore.Find<Document>(documentId) is { } current)
            {
                KkStore.Save(current with { WebDeletedRemarks = current.WebDeletedRemarks.Except(document.WebDeletedRemarks).ToList(), UpdateDate = AppClock.Stamp() });
            }
        }

        // written here, not there yet (first: the list of the website below has them then)
        foreach (var remark in KkStore.LoadChildren<Remark>(documentId).Where(remark => remark.WebCommentId is null && remark.Source.Length == 0))
        {
            var comment = await client.AddCommentAsync(webId, PutOf(remark), ct);
            Linked(remark, comment);
        }

        var web = await client.CommentsAsync(webId, ct);
        var local = KkStore.LoadChildren<Remark>(documentId);
        foreach (var comment in web)
        {
            var remark = local.FirstOrDefault(candidate => candidate.WebCommentId == comment.Id) ?? local.FirstOrDefault(candidate => candidate.Id == comment.ClientId);
            if (remark is null)
            {
                if (!document.WebDeletedRemarks.Contains(comment.Id))
                {
                    AddFromWeb(document, comment);
                }

                continue;
            }

            var changedHere = remark.WebSyncedAt is null || remark.UpdateDate > remark.WebSyncedAt;
            var changedThere = remark.WebUpdated is null || comment.Updated > remark.WebUpdated.Value.UtcDateTime.AddSeconds(1);
            if (changedThere && (!changedHere || comment.Updated >= remark.UpdateDate.UtcDateTime))
            {
                TakeFromWeb(remark, comment);
            }
            else if (changedHere)
            {
                var updated = await client.UpdateCommentAsync(webId, comment.Id, PutOf(remark), ct);
                Linked(remark, updated);
            }
        }

        // deleted on the website: deleted here too
        var onWeb = web.Select(comment => comment.Id).ToHashSet();
        foreach (var remark in local.Where(remark => remark.WebCommentId is { } id && !onWeb.Contains(id)))
        {
            using var gate = DataGate.Enter();
            KkStore.Delete(EntityKind.Remark, remark.Id, AppClock.Stamp(), SyncService.IsConnected);
            DataEvents.Raise(EntityKind.Remark, document.ProjectId, documentId, isRemote: true);
        }
    }

    private static Contract.CommentPut PutOf(Remark remark) =>
        new(remark.Id, remark.Version, remark.Paragraph, NullIfEmpty(remark.Quote), remark.Text, remark.IsDone);

    private static void Linked(Remark remark, Contract.Comment comment)
    {
        using var gate = DataGate.Enter();
        if (KkStore.Find<Remark>(remark.Id) is not { } current)
        {
            return;
        }

        var stamp = AppClock.Stamp();
        KkStore.Save(current with { WebCommentId = comment.Id, WebUpdated = comment.Updated, WebSyncedAt = stamp, UpdateDate = stamp });
    }

    private static void TakeFromWeb(Remark remark, Contract.Comment comment)
    {
        using var gate = DataGate.Enter();
        var stamp = AppClock.Stamp();
        KkStore.Save(remark with
        {
            Text = comment.Text,
            IsDone = comment.IsResolved,
            Quote = comment.Quote ?? "",
            Paragraph = comment.Paragraph,
            WebCommentId = comment.Id,
            WebUpdated = comment.Updated,
            WebSyncedAt = stamp,
            UpdateDate = stamp,
        });
        DataEvents.Raise(EntityKind.Remark, remark.ProjectId, remark.DocumentId, isRemote: true);
    }

    private static void AddFromWeb(Document document, Contract.Comment comment)
    {
        using var gate = DataGate.Enter();
        var stamp = AppClock.Stamp();
        KkStore.Save(new Remark
        {
            ProjectId = document.ProjectId,
            DocumentId = document.Id,
            Version = comment.Version,
            Paragraph = comment.Paragraph,
            Quote = comment.Quote ?? "",
            Text = comment.Text,
            Author = comment.Author,
            IsDone = comment.IsResolved,
            // the remarks of customers (portal, share link) stay out of the Word export, as on the website
            Source = comment.IsStaff ? "" : "web",
            Written = comment.Written,
            WebCommentId = comment.Id,
            WebUpdated = comment.Updated,
            WebSyncedAt = stamp,
            CreateDate = stamp,
            UpdateDate = stamp,
        });
        DataEvents.Raise(EntityKind.Remark, document.ProjectId, document.Id, isRemote: true);
    }

    // ---- Style sheet and time ---------------------------------------------------------------------------------------

    private static void MergeStyle(Guid projectId, IReadOnlyList<Contract.StyleEntry> entries)
    {
        using var gate = DataGate.Enter();
        if (ProjectService.Get(projectId) is not { } project)
        {
            return;
        }

        var sheet = project.StyleSheet.ToList();
        var changed = false;
        foreach (var entry in entries)
        {
            if (!Enum.TryParse<StyleCategory>(entry.Category, out var category) || string.IsNullOrWhiteSpace(entry.Term))
            {
                continue;
            }

            var index = sheet.FindIndex(existing => existing.Category == category && string.Equals(existing.Term, entry.Term, StringComparison.CurrentCultureIgnoreCase));
            if (index < 0)
            {
                sheet.Add(new StyleEntry { Category = category, Term = entry.Term.Trim(), Decision = entry.Decision ?? "", Note = entry.Note ?? "" });
                changed = true;
                continue;
            }

            var existing = sheet[index];
            var filled = existing with
            {
                Decision = existing.Decision.Length == 0 ? entry.Decision ?? "" : existing.Decision,
                Note = existing.Note.Length == 0 ? entry.Note ?? "" : existing.Note,
            };
            if (filled != existing)
            {
                sheet[index] = filled;
                changed = true;
            }
        }

        if (changed)
        {
            KkStore.Save(project with { StyleSheet = sheet, UpdateDate = AppClock.Stamp() });
            DataEvents.Raise(EntityKind.Project, projectId, projectId, isRemote: true);
        }
    }

    private static async Task PushTimeAsync(WebClient client, Guid projectId, long webProjectId, CancellationToken ct)
    {
        var documents = KkStore.Load<Document>(projectId).ToDictionary(document => document.Id, document => document.WebDocumentId);
        var blocks = KkStore.Load<TimeBlock>(projectId).Where(block => block.Seconds > 0 && block.Seconds != block.WebSeconds).ToList();
        foreach (var chunk in blocks.Chunk(200))
        {
            await client.PutTimeAsync(webProjectId, chunk.Select(block => new Contract.TimeBlock(block.Id, documents.GetValueOrDefault(block.DocumentId),
                block.Start.UtcDateTime, block.End.UtcDateTime, block.Seconds, block.Keystrokes, block.WordsAdded, block.WordsChanged, block.WordsRemoved)).ToList(), ct);
            using var gate = DataGate.Enter();
            foreach (var block in chunk)
            {
                if (KkStore.Find<TimeBlock>(block.Id) is { } current && current.Seconds == block.Seconds)
                {
                    KkStore.Save(current with { WebSeconds = block.Seconds, UpdateDate = AppClock.Stamp() });
                }
            }
        }
    }

    // ---- Plumbing ---------------------------------------------------------------------------------------------------

    private static List<DocumentVersion> LocalVersions(Guid documentId) =>
        [.. KkStore.LoadChildren<DocumentVersion>(documentId).OrderBy(version => version.Number)];

    private static void SaveLink(Document document, int number, string hash, bool closed) =>
        KkStore.Save(document with { WebSyncedVersion = number, WebSyncedHash = hash, WebSyncedClosed = closed, UpdateDate = AppClock.Stamp() });

    private static void ClearDocumentLinks(Guid projectId)
    {
        var stamp = AppClock.Stamp();
        foreach (var document in KkStore.Load<Document>(projectId).Where(document => document.IsWebLinked))
        {
            KkStore.Save(document with { WebDocumentId = null, WebSyncedVersion = 0, WebSyncedHash = "", WebSyncedClosed = false, WebDeletedRemarks = [], UpdateDate = stamp });
        }

        foreach (var remark in KkStore.Load<Remark>(projectId).Where(remark => remark.WebCommentId is not null))
        {
            KkStore.Save(remark with { WebCommentId = null, WebUpdated = null, WebSyncedAt = null, UpdateDate = stamp });
        }

        foreach (var block in KkStore.Load<TimeBlock>(projectId).Where(block => block.WebSeconds != 0))
        {
            KkStore.Save(block with { WebSeconds = 0, UpdateDate = stamp });
        }
    }

    private static void RemoveDeletedDocuments(Guid projectId, IReadOnlyList<long> done)
    {
        using var gate = DataGate.Enter();
        if (ProjectService.Get(projectId) is { } project)
        {
            KkStore.Save(project with { WebDeletedDocuments = project.WebDeletedDocuments.Except(done).ToList(), UpdateDate = AppClock.Stamp() });
        }
    }

    private static string? StoredFileName(Guid? fileId) => fileId is { } id ? KkStore.Find<StoredFile>(id)?.FileName : null;

    private static string? NullIfEmpty(string text) => text.Length == 0 ? null : text;

    /// <summary>Beside the thread of the window: on Linux the desktop may ask for the password of its keyring.</summary>
    private static async Task<WebClient> ClientOrThrowAsync(CancellationToken cancellationToken)
    {
        var web = SettingsService.Get().Web;
        if (IsConnected && await Task.Run(() => ReadToken(web), cancellationToken).WaitAsync(cancellationToken) is { } token)
        {
            return WebClient.Create(web.Address, token);
        }

        throw new BusinessException(IsConnected && TokenStore.IsLocked(AccountKey(web.Address, web.Email))
            ? "Der Schlüsselbund ist gesperrt. Starte KommasKorrektus neu und gib sein Kennwort ein."
            : "Melde die Desktop-App zuerst bei der Website an (Einstellungen › Website).");
    }

    private static BusinessException Unreachable(Exception exception) => exception is WebException web
        ? new BusinessException(web.Message)
        : new BusinessException("Die Website ist nicht erreichbar.");

    private static void Complete(string url, string token, Contract.Account account)
    {
        var protectedToken = TokenStore.Save(AccountKey(url, account.Email), token);
        SettingsService.UpdateWeb(settings => settings with
        {
            WebAddress = url,
            Web = new WebSettings
            {
                Address = url,
                Email = account.Email,
                DisplayName = account.DisplayName,
                DeviceName = account.DeviceName,
                DeviceId = account.DeviceId,
                ProtectedToken = protectedToken,
            },
        });
        Log.Info($"Signed in at the website {url} as device {account.DeviceId}");
        SetStatus(new WebStatus(WebState.Online, "Verbunden"));
        Start();
    }

    private static void SignedOut(WebSettings web, string message)
    {
        Log.Warning($"Web sync: signed out ({message})");
        Forget(web);
        SetStatus(new WebStatus(WebState.SignedOut, message));
    }

    private static void Forget(WebSettings web)
    {
        if (web.Address.Length > 0)
        {
            TokenStore.Delete(AccountKey(web.Address, web.Email));
        }

        SettingsService.UpdateWeb(settings => settings with { Web = new WebSettings() });
    }

    private static string? ReadToken(WebSettings web) =>
        web.IsConnected ? TokenStore.Read(AccountKey(web.Address, web.Email), web.ProtectedToken) : null;

    private static string AccountKey(string address, string email) => $"web:{email}@{address}";

    private static void SetStatus(WebStatus status)
    {
        if (status == _status)
        {
            return;
        }

        _status = status;
        StatusChanged?.Invoke(null, status);
    }
}
