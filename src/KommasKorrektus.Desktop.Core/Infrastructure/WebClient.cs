using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using KommasKorrektus.Core.Desktop;
using Contract = KommasKorrektus.Core.Desktop.DesktopContract;

namespace KommasKorrektus.Desktop.Core.Infrastructure;

/// <summary>An answer of the website that is no success: its German message (<see cref="Contract.Error"/>) and the status.</summary>
internal sealed class WebException(string message, HttpStatusCode status, string? field = null) : Exception(message)
{
    public HttpStatusCode Status { get; } = status;

    public string? Field { get; } = field;

    public bool IsUnauthorized => Status == HttpStatusCode.Unauthorized;

    public bool IsNotFound => Status == HttpStatusCode.NotFound;
}

/// <summary>
/// The HTTP calls of the desktop app to the website (the device API of <see cref="DesktopContract"/>). One instance per address and token; only
/// <see cref="Business.WebSyncService"/> uses it. A version that meets a conflict comes back as its head (409), everything else that is no success as a
/// <see cref="WebException"/>.
/// </summary>
internal sealed class WebClient : IDisposable
{
    private readonly HttpClient _http;

    private WebClient(string address, string? token)
    {
        _http = HandlerForTests?.Invoke() is { } handler ? new HttpClient(handler, disposeHandler: true) : new HttpClient();
        _http.BaseAddress = new Uri(address.TrimEnd('/') + "/");
        _http.Timeout = TimeSpan.FromMinutes(5);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(CloudClient.UserAgent);
        if (token is not null)
        {
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
    }

    /// <summary>Tests talk to an in-memory website.</summary>
    internal static Func<HttpMessageHandler>? HandlerForTests { get; set; }

    public static WebClient Create(string address, string? token) => new(address, token);

    public Task<Contract.LinkStart> StartLinkAsync(string deviceName, CancellationToken ct) =>
        PostAsync<Contract.LinkStart>(Contract.LinkStartRoute, new Contract.LinkRequest(deviceName, AppInfo.PlatformName, AppInfo.Version), ct);

    public Task<Contract.LinkState> PollLinkAsync(string pollToken, CancellationToken ct) =>
        PostAsync<Contract.LinkState>(Contract.LinkPollRoute, new Contract.LinkPoll(pollToken), ct);

    public Task<Contract.Account> AccountAsync(CancellationToken ct) => GetAsync<Contract.Account>(Contract.AccountRoute, ct);

    public async Task LogoutAsync(CancellationToken ct) => await SendAsync(new HttpRequestMessage(HttpMethod.Post, Rel(Contract.LogoutRoute)), ct);

    public Task<List<Contract.ProjectSummary>> ProjectsAsync(CancellationToken ct) => GetAsync<List<Contract.ProjectSummary>>(Contract.ProjectsRoute, ct);

    public Task<Contract.ProjectState> ProjectAsync(long id, CancellationToken ct) => GetAsync<Contract.ProjectState>(Contract.ProjectRoute(id), ct);

    public Task<List<Contract.StyleEntry>> MergeStyleAsync(long projectId, IReadOnlyList<Contract.StyleEntry> entries, CancellationToken ct) =>
        PostAsync<List<Contract.StyleEntry>>(Contract.StyleSheetRoute(projectId), entries, ct);

    public Task<Contract.DocumentHead> CreateDocumentAsync(long projectId, Contract.DocumentCreate create, CancellationToken ct) =>
        PostAsync<Contract.DocumentHead>(Contract.DocumentsRoute(projectId), create, ct);

    public Task<Contract.TimeResult> PutTimeAsync(long projectId, IReadOnlyList<Contract.TimeBlock> blocks, CancellationToken ct) =>
        PostAsync<Contract.TimeResult>(Contract.TimeRoute(projectId), blocks, ct);

    public async Task DeleteDocumentAsync(long id, CancellationToken ct)
    {
        try
        {
            await SendAsync(new HttpRequestMessage(HttpMethod.Delete, Rel(Contract.DocumentRoute(id))), ct);
        }
        catch (WebException exception) when (exception.IsNotFound)
        {
            // gone already
        }
    }

    public Task<List<Contract.Version>> VersionsAsync(long documentId, int from, CancellationToken ct) =>
        GetAsync<List<Contract.Version>>(Contract.VersionsRoute(documentId, from), ct);

    /// <summary>Writes a version; the head and whether it was taken (false: a conflict, the website's text stays).</summary>
    public async Task<(bool Applied, Contract.DocumentHead Head)> PutVersionAsync(long documentId, int number, Contract.VersionPut put, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, Rel(Contract.VersionRoute(documentId, number))) { Content = JsonContent.Create(put, options: Contract.Json) };
        using var response = await _http.SendAsync(request, ct);
        if (response.StatusCode is HttpStatusCode.OK or HttpStatusCode.Conflict)
        {
            var head = await response.Content.ReadFromJsonAsync<Contract.DocumentHead>(Contract.Json, ct) ?? throw new WebException("Leere Antwort der Website.", response.StatusCode);
            return (response.StatusCode == HttpStatusCode.OK, head);
        }

        throw await ErrorOf(response, ct);
    }

    /// <summary>The Word file of a version and its name, or null when it has none.</summary>
    public async Task<(byte[] Bytes, string FileName)?> FileAsync(long documentId, int number, CancellationToken ct)
    {
        using var response = await _http.GetAsync(Rel(Contract.FileRoute(documentId, number)), ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        if (!response.IsSuccessStatusCode)
        {
            throw await ErrorOf(response, ct);
        }

        var disposition = response.Content.Headers.ContentDisposition;
        var name = (disposition?.FileNameStar ?? disposition?.FileName ?? "").Trim('"');
        return (await response.Content.ReadAsByteArrayAsync(ct), name.Length > 0 ? name : $"Version {number}.docx");
    }

    public Task<List<Contract.Comment>> CommentsAsync(long documentId, CancellationToken ct) => GetAsync<List<Contract.Comment>>(Contract.CommentsRoute(documentId), ct);

    public Task<Contract.Comment> AddCommentAsync(long documentId, Contract.CommentPut put, CancellationToken ct) =>
        PostAsync<Contract.Comment>(Contract.CommentsRoute(documentId), put, ct);

    public async Task<Contract.Comment> UpdateCommentAsync(long documentId, long commentId, Contract.CommentPut put, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, Rel(Contract.CommentRoute(documentId, commentId))) { Content = JsonContent.Create(put, options: Contract.Json) };
        return await ReadAsync<Contract.Comment>(request, ct);
    }

    public async Task DeleteCommentAsync(long documentId, long commentId, CancellationToken ct)
    {
        try
        {
            await SendAsync(new HttpRequestMessage(HttpMethod.Delete, Rel(Contract.CommentRoute(documentId, commentId))), ct);
        }
        catch (WebException exception) when (exception.IsNotFound)
        {
        }
    }

    public void Dispose() => _http.Dispose();

    private static string Rel(string route) => route.TrimStart('/');

    private Task<T> GetAsync<T>(string route, CancellationToken ct) => ReadAsync<T>(new HttpRequestMessage(HttpMethod.Get, Rel(route)), ct);

    private Task<T> PostAsync<T>(string route, object body, CancellationToken ct) =>
        ReadAsync<T>(new HttpRequestMessage(HttpMethod.Post, Rel(route)) { Content = JsonContent.Create(body, body.GetType(), options: Contract.Json) }, ct);

    private async Task<T> ReadAsync<T>(HttpRequestMessage request, CancellationToken ct)
    {
        using (request)
        {
            using var response = await _http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                throw await ErrorOf(response, ct);
            }

            return await response.Content.ReadFromJsonAsync<T>(Contract.Json, ct) ?? throw new WebException("Leere Antwort der Website.", response.StatusCode);
        }
    }

    private async Task SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using (request)
        {
            using var response = await _http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                throw await ErrorOf(response, ct);
            }
        }
    }

    private static async Task<WebException> ErrorOf(HttpResponseMessage response, CancellationToken ct)
    {
        Contract.Error? error = null;
        try
        {
            error = await response.Content.ReadFromJsonAsync<Contract.Error>(Contract.Json, ct);
        }
        catch (Exception exception) when (exception is System.Text.Json.JsonException or NotSupportedException or InvalidOperationException)
        {
        }

        var message = error?.Message is { Length: > 0 } text
            ? text
            : response.StatusCode == HttpStatusCode.NotFound
                ? "Die Website kennt diese Adresse nicht – ist es die Adresse von KommasKorrektus (und aktuell genug)?"
                : $"Die Website antwortet mit {(int)response.StatusCode}.";
        return new WebException(message, response.StatusCode, error?.Field);
    }
}
