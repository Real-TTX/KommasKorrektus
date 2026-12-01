using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using KommasKorrektus.Desktop.Core.Infrastructure;
using Contract = KommasKorrektus.Core.Desktop.DesktopContract;

namespace KommasKorrektus.Desktop.Tests;

/// <summary>
/// The website (KommasKorrektus on the server) in memory, after the rules of <see cref="Contract"/>: the sign-in in the browser (a code that is confirmed
/// or refused), the projects, the style sheet, documents with their versions and Word files, remarks and working time – the same version rules as
/// <c>DesktopSyncService.PutVersionAsync</c> of the web app (the integration tests of the web app check those against PostgreSQL). Its clock is
/// <see cref="AppClock"/>, so a test that moves the clock moves both sides. The methods that are not the handler are what a person does on the website.
/// </summary>
internal sealed partial class FakeWeb : HttpMessageHandler
{
    public const string Address = "https://lektorat.example.test";
    public const string Email = "anna@lektorat.test";
    public const string DisplayName = "Anna Berger";

    private readonly object _gate = new();
    private readonly Dictionary<string, Link> _links = [];
    private readonly Dictionary<string, long> _devices = [];
    private long _lastId = 100;

    /// <summary>A code is confirmed as soon as it is asked for (the person is quick); false: <see cref="Approve"/> or <see cref="Refuse"/> does it.</summary>
    public bool ApproveAtOnce { get; set; } = true;

    public List<WebProject> Projects { get; } = [];

    public List<WebDocument> Documents { get; } = [];

    public List<WebComment> Comments { get; } = [];

    /// <summary>The working time by the client id of the block.</summary>
    public Dictionary<Guid, (long ProjectId, Contract.TimeBlock Block)> Time { get; } = [];

    /// <summary>"POST /api/desktop/v1/projects/101/documents" … every call, in order.</summary>
    public List<string> Calls { get; } = [];

    public string? LastCode
    {
        get
        {
            lock (_gate)
            {
                return _links.Values.LastOrDefault()?.Code;
            }
        }
    }

    // ---- What a person does on the website ------------------------------------------------------------------------

    public WebProject AddProject(string title, string customer = "")
    {
        lock (_gate)
        {
            var project = new WebProject { Id = ++_lastId, Number = $"P-2026-{Projects.Count + 1:D3}", Title = title, Customer = customer };
            Projects.Add(project);
            return project;
        }
    }

    /// <summary>A document uploaded on the website: version 1 is the import (closed), with the Word file when there is one.</summary>
    public WebDocument AddDocument(WebProject project, string title, IReadOnlyList<string> paragraphs, byte[]? docx = null)
    {
        lock (_gate)
        {
            var document = new WebDocument
            {
                Id = ++_lastId,
                ProjectId = project.Id,
                Title = title,
                FileName = docx is null ? title + ".txt" : title + ".docx",
                Kind = docx is null ? "Text" : "Docx",
                Original = docx,
                Updated = Now,
            };
            document.Versions.Add(new WebVersion { Number = 1, Origin = Contract.Origins.Import, Label = "Original", Paragraphs = [.. paragraphs], Created = Now });
            Documents.Add(document);
            return document;
        }
    }

    /// <summary>The editor of the website saves: into the version in work, or a new one after a closed version.</summary>
    public void Write(WebDocument document, params string[] paragraphs)
    {
        lock (_gate)
        {
            var latest = document.Latest;
            if (latest.IsClosed)
            {
                document.Versions.Add(new WebVersion { Number = latest.Number + 1, Origin = Contract.Origins.Working, Paragraphs = [.. paragraphs], Created = Now });
            }
            else
            {
                latest.Paragraphs = [.. paragraphs];
            }

            document.Updated = Now;
        }
    }

    /// <summary>"Durchgang abschließen" on the website.</summary>
    public void ClosePass(WebDocument document, string label)
    {
        lock (_gate)
        {
            document.Latest.Origin = Contract.Origins.Manual;
            document.Latest.Label = label;
            document.Updated = Now;
        }
    }

    public WebComment AddComment(WebDocument document, string text, bool isStaff = true, string author = "Anna Berger", int paragraph = 0)
    {
        lock (_gate)
        {
            var comment = new WebComment
            {
                Id = ++_lastId,
                DocumentId = document.Id,
                Version = document.Latest.Number,
                Paragraph = paragraph,
                Text = text,
                Author = author,
                IsStaff = isStaff,
                Written = Now,
                Updated = Now,
            };
            Comments.Add(comment);
            return comment;
        }
    }

    public void Change(WebComment comment, string? text = null, bool? resolved = null)
    {
        lock (_gate)
        {
            comment.Text = text ?? comment.Text;
            comment.IsResolved = resolved ?? comment.IsResolved;
            comment.Updated = Now;
        }
    }

    public void Delete(WebComment comment)
    {
        lock (_gate)
        {
            comment.IsDeleted = true;
        }
    }

    public void Delete(WebDocument document)
    {
        lock (_gate)
        {
            document.IsDeleted = true;
        }
    }

    /// <summary>The person confirms the code on the page (signed in as an editor).</summary>
    public void Approve(string code) => SetLink(code, "approved");

    public void Refuse(string code) => SetLink(code, "refused");

    /// <summary>"Trennen" on the page of the account: every device answers 401 from now on.</summary>
    public void RemoveDevices()
    {
        lock (_gate)
        {
            _devices.Clear();
        }
    }

    public List<WebDocument> LiveDocuments(WebProject project)
    {
        lock (_gate)
        {
            return Documents.Where(document => document.ProjectId == project.Id && !document.IsDeleted).ToList();
        }
    }

    public List<WebComment> LiveComments(WebDocument document)
    {
        lock (_gate)
        {
            return Comments.Where(comment => comment.DocumentId == document.Id && !comment.IsDeleted).ToList();
        }
    }

    // ---- The device API ---------------------------------------------------------------------------------------------

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        var method = request.Method.Method;
        lock (_gate)
        {
            Calls.Add($"{method} {path}");
        }

        if (path == Contract.LinkStartRoute && method == "POST")
        {
            var start = (await request.Content!.ReadFromJsonAsync<Contract.LinkRequest>(Contract.Json, cancellationToken))!;
            lock (_gate)
            {
                var link = new Link($"ABCD-{_links.Count + 1:D4}", start.DeviceName, Guid.NewGuid().ToString("N")) { State = ApproveAtOnce ? "approved" : "pending" };
                _links[link.PollToken] = link;
                return Json(HttpStatusCode.OK, new Contract.LinkStart(link.Code, $"{Address}{Contract.ConfirmPage}?code={link.Code}", link.PollToken, 600, 1));
            }
        }

        if (path == Contract.LinkPollRoute && method == "POST")
        {
            var poll = (await request.Content!.ReadFromJsonAsync<Contract.LinkPoll>(Contract.Json, cancellationToken))!;
            lock (_gate)
            {
                if (!_links.TryGetValue(poll.PollToken, out var link) || link.IsFetched)
                {
                    return Json(HttpStatusCode.OK, new Contract.LinkState("expired"));
                }

                if (link.State != "approved")
                {
                    return Json(HttpStatusCode.OK, new Contract.LinkState(link.State));
                }

                link.IsFetched = true;
                var token = Guid.NewGuid().ToString("N");
                var deviceId = ++_lastId;
                _devices[token] = deviceId;
                return Json(HttpStatusCode.OK, new Contract.LinkState("approved", token, new Contract.Account(Email, DisplayName, "Administrator", deviceId, link.DeviceName)));
            }
        }

        lock (_gate)
        {
            if (request.Headers.Authorization is not { Scheme: "Bearer", Parameter: { } bearer } || !_devices.TryGetValue(bearer, out var device))
            {
                return Json(HttpStatusCode.Unauthorized, new Contract.Error("Diese Desktop-App ist nicht (mehr) angemeldet."));
            }

            if (path == Contract.AccountRoute)
            {
                return Json(HttpStatusCode.OK, new Contract.Account(Email, DisplayName, "Administrator", device, "Gerät"));
            }

            if (path == Contract.LogoutRoute)
            {
                _devices.Remove(bearer);
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            if (path == Contract.ProjectsRoute)
            {
                return Json(HttpStatusCode.OK, Projects.Select(SummaryOf).ToList());
            }
        }

        var match = RoutePattern().Match(path);
        if (!match.Success)
        {
            return Json(HttpStatusCode.NotFound, new Contract.Error("Nicht gefunden."));
        }

        var id = long.Parse(match.Groups["id"].Value);
        var part = match.Groups["part"].Value;
        var number = match.Groups["number"].Success ? long.Parse(match.Groups["number"].Value) : (long?)null;
        var isFile = match.Groups["file"].Success;
        return match.Groups["area"].Value == "projects"
            ? await ProjectCallAsync(request, id, part, cancellationToken)
            : await DocumentCallAsync(request, id, part, number, isFile, cancellationToken);
    }

    private async Task<HttpResponseMessage> ProjectCallAsync(HttpRequestMessage request, long id, string part, CancellationToken ct)
    {
        var project = Projects.FirstOrDefault(candidate => candidate.Id == id);
        if (project is null)
        {
            return Json(HttpStatusCode.NotFound, new Contract.Error("Das Projekt gibt es nicht."));
        }

        switch (part, request.Method.Method)
        {
            case ("", "GET"):
                lock (_gate)
                {
                    return Json(HttpStatusCode.OK, new Contract.ProjectState(SummaryOf(project), [.. project.Style], LiveDocuments(project).Select(HeadOf).ToList()));
                }

            case ("style", "POST"):
            {
                var entries = (await request.Content!.ReadFromJsonAsync<List<Contract.StyleEntry>>(Contract.Json, ct))!;
                lock (_gate)
                {
                    foreach (var entry in entries)
                    {
                        var index = project.Style.FindIndex(existing => existing.Category == entry.Category && string.Equals(existing.Term, entry.Term.Trim(), StringComparison.CurrentCultureIgnoreCase));
                        if (index < 0)
                        {
                            project.Style.Add(entry with { Term = entry.Term.Trim() });
                            continue;
                        }

                        var existing = project.Style[index];
                        project.Style[index] = existing with
                        {
                            Decision = string.IsNullOrWhiteSpace(existing.Decision) ? entry.Decision : existing.Decision,
                            Note = string.IsNullOrWhiteSpace(existing.Note) ? entry.Note : existing.Note,
                        };
                    }

                    return Json(HttpStatusCode.OK, project.Style.ToList());
                }
            }

            case ("documents", "POST"):
            {
                var create = (await request.Content!.ReadFromJsonAsync<Contract.DocumentCreate>(Contract.Json, ct))!;
                lock (_gate)
                {
                    if (create.ClientId is { } clientId && LiveDocuments(project).FirstOrDefault(document => document.ClientId == clientId) is { } known)
                    {
                        return Json(HttpStatusCode.OK, HeadOf(known));
                    }

                    var document = new WebDocument
                    {
                        Id = ++_lastId,
                        ProjectId = project.Id,
                        Title = create.Title,
                        FileName = create.FileName,
                        Kind = create.Kind,
                        ClientId = create.ClientId,
                        Original = create.FileBase64 is null ? null : Convert.FromBase64String(create.FileBase64),
                        Updated = Now,
                    };
                    document.Versions.Add(new WebVersion { Number = 1, Origin = Contract.Origins.Import, Label = "Original", Paragraphs = [.. create.Paragraphs], Created = Now });
                    Documents.Add(document);
                    return Json(HttpStatusCode.OK, HeadOf(document));
                }
            }

            case ("time", "POST"):
            {
                var blocks = (await request.Content!.ReadFromJsonAsync<List<Contract.TimeBlock>>(Contract.Json, ct))!;
                lock (_gate)
                {
                    foreach (var block in blocks)
                    {
                        Time[block.ClientId] = (project.Id, block);
                    }

                    return Json(HttpStatusCode.OK, new Contract.TimeResult(blocks.Count, 0));
                }
            }

            default:
                return Json(HttpStatusCode.NotFound, new Contract.Error("Nicht gefunden."));
        }
    }

    private async Task<HttpResponseMessage> DocumentCallAsync(HttpRequestMessage request, long id, string part, long? number, bool isFile, CancellationToken ct)
    {
        WebDocument? document;
        lock (_gate)
        {
            document = Documents.FirstOrDefault(candidate => candidate.Id == id && !candidate.IsDeleted);
        }

        if (document is null)
        {
            return Json(HttpStatusCode.NotFound, new Contract.Error("Das Dokument gibt es nicht."));
        }

        var method = request.Method.Method;
        switch (part)
        {
            case "" when method == "GET":
                return Json(HttpStatusCode.OK, HeadOf(document));

            case "" when method == "DELETE":
                Delete(document);
                return new HttpResponseMessage(HttpStatusCode.NoContent);

            case "versions" when number is null && method == "GET":
            {
                var from = int.Parse(System.Web.HttpUtility.ParseQueryString(request.RequestUri!.Query)["from"] ?? "1");
                lock (_gate)
                {
                    return Json(HttpStatusCode.OK, document.Versions.Where(version => version.Number >= from).Select(version => VersionOf(document, version)).ToList());
                }
            }

            case "versions" when number is { } n && isFile && method == "GET":
            {
                var version = document.Versions.FirstOrDefault(candidate => candidate.Number == n);
                var (bytes, name) = version?.File is { } file ? (file, version.FileName ?? "Datei.docx") : n == 1 && document.Original is { } original ? (original, document.FileName) : (null, "");
                if (bytes is null)
                {
                    return Json(HttpStatusCode.NotFound, new Contract.Error("Keine Datei."));
                }

                var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
                response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                response.Content.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment") { FileNameStar = name };
                return response;
            }

            case "versions" when number is { } n && method == "PUT":
            {
                var put = (await request.Content!.ReadFromJsonAsync<Contract.VersionPut>(Contract.Json, ct))!;
                lock (_gate)
                {
                    return PutVersion(document, (int)n, put);
                }
            }

            case "comments" when number is null && method == "GET":
                lock (_gate)
                {
                    return Json(HttpStatusCode.OK, LiveComments(document).Select(CommentOf).ToList());
                }

            case "comments" when number is null && method == "POST":
            {
                var put = (await request.Content!.ReadFromJsonAsync<Contract.CommentPut>(Contract.Json, ct))!;
                lock (_gate)
                {
                    if (Comments.FirstOrDefault(comment => comment.DocumentId == document.Id && comment.ClientId == put.ClientId) is { } known)
                    {
                        return Json(HttpStatusCode.OK, CommentOf(known));
                    }

                    var comment = new WebComment
                    {
                        Id = ++_lastId,
                        DocumentId = document.Id,
                        ClientId = put.ClientId,
                        Version = put.Version,
                        Paragraph = put.Paragraph,
                        Quote = put.Quote,
                        Text = put.Text,
                        IsResolved = put.IsResolved,
                        Author = DisplayName,
                        IsStaff = true,
                        Written = Now,
                        Updated = Now,
                    };
                    Comments.Add(comment);
                    return Json(HttpStatusCode.OK, CommentOf(comment));
                }
            }

            case "comments" when number is { } commentId:
            {
                var comment = LiveComments(document).FirstOrDefault(candidate => candidate.Id == commentId);
                if (comment is null)
                {
                    return Json(HttpStatusCode.NotFound, new Contract.Error("Die Anmerkung gibt es nicht."));
                }

                if (method == "DELETE")
                {
                    Delete(comment);
                    return new HttpResponseMessage(HttpStatusCode.NoContent);
                }

                var put = (await request.Content!.ReadFromJsonAsync<Contract.CommentPut>(Contract.Json, ct))!;
                lock (_gate)
                {
                    comment.Text = put.Text;
                    comment.IsResolved = put.IsResolved;
                    comment.Paragraph = put.Paragraph;
                    comment.Quote = put.Quote;
                    comment.Updated = Now;
                    return Json(HttpStatusCode.OK, CommentOf(comment));
                }
            }

            default:
                return Json(HttpStatusCode.NotFound, new Contract.Error("Nicht gefunden."));
        }
    }

    /// <summary>The rules of the web app: the next version, the open one again, the same text again; anything else is a conflict (409 with the head).</summary>
    private HttpResponseMessage PutVersion(WebDocument document, int number, Contract.VersionPut put)
    {
        var latest = document.Latest;
        var hash = Contract.HashOf(put.Paragraphs);
        var origin = !put.IsClosed ? Contract.Origins.Working : put.Origin == Contract.Origins.Working ? Contract.Origins.Manual : put.Origin;
        if (number == latest.Number + 1)
        {
            if (!latest.IsClosed)
            {
                latest.Origin = Contract.Origins.Manual;
            }

            document.Versions.Add(new WebVersion
            {
                Number = number,
                Origin = origin,
                Label = put.Label,
                Comment = put.Comment,
                Paragraphs = [.. put.Paragraphs],
                File = put.FileBase64 is null ? null : Convert.FromBase64String(put.FileBase64),
                FileName = put.FileName,
                Created = Now,
            });
            document.Updated = Now;
            return Json(HttpStatusCode.OK, HeadOf(document));
        }

        if (number == latest.Number)
        {
            if (Contract.HashOf(latest.Paragraphs) == hash && latest.IsClosed == put.IsClosed)
            {
                return Json(HttpStatusCode.OK, HeadOf(document));
            }

            if (latest.IsClosed)
            {
                return Json(HttpStatusCode.Conflict, HeadOf(document));
            }

            latest.Paragraphs = [.. put.Paragraphs];
            if (put.IsClosed)
            {
                latest.Origin = origin;
                latest.Label = put.Label ?? latest.Label;
                latest.Comment = put.Comment ?? latest.Comment;
            }

            document.Updated = Now;
            return Json(HttpStatusCode.OK, HeadOf(document));
        }

        if (number >= 1 && number < latest.Number)
        {
            var old = document.Versions.First(version => version.Number == number);
            return Json(Contract.HashOf(old.Paragraphs) == hash ? HttpStatusCode.OK : HttpStatusCode.Conflict, HeadOf(document));
        }

        return Json(HttpStatusCode.Conflict, HeadOf(document));
    }

    private DateTime Now => AppClock.UtcNow.UtcDateTime;

    private static Contract.ProjectSummary SummaryOf(WebProject project) => new(project.Id, project.Number, project.Title, project.Customer, "InProgress", null);

    private static Contract.DocumentHead HeadOf(WebDocument document) =>
        new(document.Id, document.Title, document.FileName, document.Kind, document.Latest.Number, Contract.HashOf(document.Latest.Paragraphs), document.Latest.IsClosed, document.Updated);

    private static Contract.Version VersionOf(WebDocument document, WebVersion version) =>
        new(version.Number, version.Origin, version.Label, version.Comment, [.. version.Paragraphs], version.IsClosed,
            version.File is not null || (version.Number == 1 && document.Original is not null), version.Created);

    private static Contract.Comment CommentOf(WebComment comment) =>
        new(comment.Id, comment.ClientId, comment.Version, comment.Paragraph, comment.Quote, comment.Text, comment.Author, comment.IsResolved, comment.IsStaff, comment.Written, comment.Updated);

    private void SetLink(string code, string state)
    {
        lock (_gate)
        {
            _links.Values.Single(link => link.Code == code).State = state;
        }
    }

    private static HttpResponseMessage Json<T>(HttpStatusCode status, T body) => new(status) { Content = JsonContent.Create(body, options: Contract.Json) };

    [GeneratedRegex(@"^/api/desktop/v1/(?<area>projects|documents)/(?<id>\d+)(?:/(?<part>style|documents|time|versions|comments))?(?:/(?<number>\d+))?(?<file>/file)?$")]
    private static partial Regex RoutePattern();

    public sealed class WebProject
    {
        public long Id { get; init; }

        public string Number { get; init; } = "";

        public string Title { get; init; } = "";

        public string Customer { get; init; } = "";

        public List<Contract.StyleEntry> Style { get; } = [];
    }

    public sealed class WebDocument
    {
        public long Id { get; init; }

        public long ProjectId { get; init; }

        public string Title { get; init; } = "";

        public string FileName { get; init; } = "";

        public string Kind { get; init; } = "Text";

        public Guid? ClientId { get; init; }

        public byte[]? Original { get; init; }

        public bool IsDeleted { get; set; }

        public DateTime Updated { get; set; }

        public List<WebVersion> Versions { get; } = [];

        public WebVersion Latest => Versions[^1];
    }

    public sealed class WebVersion
    {
        public int Number { get; init; }

        public string Origin { get; set; } = Contract.Origins.Working;

        public string? Label { get; set; }

        public string? Comment { get; set; }

        public List<string> Paragraphs { get; set; } = [];

        public byte[]? File { get; init; }

        public string? FileName { get; init; }

        public DateTime Created { get; init; }

        public bool IsClosed => Origin != Contract.Origins.Working;
    }

    public sealed class WebComment
    {
        public long Id { get; init; }

        public long DocumentId { get; init; }

        public Guid? ClientId { get; init; }

        public int Version { get; init; }

        public int Paragraph { get; set; }

        public string? Quote { get; set; }

        public string Text { get; set; } = "";

        public string Author { get; init; } = "";

        public bool IsResolved { get; set; }

        public bool IsStaff { get; init; }

        public DateTime Written { get; init; }

        public DateTime Updated { get; set; }

        public bool IsDeleted { get; set; }
    }

    private sealed class Link(string code, string deviceName, string pollToken)
    {
        public string Code { get; } = code;

        public string DeviceName { get; } = deviceName;

        public string PollToken { get; } = pollToken;

        public string State { get; set; } = "pending";

        public bool IsFetched { get; set; }
    }
}
