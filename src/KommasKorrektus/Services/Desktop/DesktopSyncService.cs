using KommasKorrektus.Core.Desktop;
using KommasKorrektus.Core.Diff;
using KommasKorrektus.Core.Writing;
using KommasKorrektus.Data;
using KommasKorrektus.Data.Entities;
using KommasKorrektus.Storage;
using Microsoft.EntityFrameworkCore;
using Contract = KommasKorrektus.Core.Desktop.DesktopContract;

namespace KommasKorrektus.Services.Desktop;

/// <summary>
/// What a desktop app reads and writes of a linked project (the device API, <see cref="DesktopContract"/>): the projects, the style sheet (merged, nothing
/// deleted), the documents with their versions and Word files, the remarks, and the working time of the desktop editor. Every function checks itself that the
/// caller is staff (the device acts as the editor who connected it) and that the record exists; a record that is not there is 404.
///
/// The versions follow the rules of the contract: version n is the same on both sides, a PUT writes the next version, the open one again, or nothing (the
/// same text); anything else is a conflict and leaves the website's text as it is.
/// </summary>
public sealed class DesktopSyncService(KkDbContext db, ICurrentUser current, FileStoreService files, ProjectService projects, TimeProvider clock)
{
    // ---- Projects and the style sheet -------------------------------------------------------------------------------

    public async Task<List<Contract.ProjectSummary>> ProjectsAsync(CancellationToken ct = default)
    {
        RequireStaff();
        var rows = await db.Project.AsNoTracking().Include(p => p.Customer)
            .Where(p => p.Status != ProjectStatus.Archived && p.Status != ProjectStatus.Cancelled)
            .OrderBy(p => p.Title).ToListAsync(ct);
        return [.. rows.Select(Summary)];
    }

    public async Task<Contract.ProjectState> ProjectStateAsync(long projectId, CancellationToken ct = default)
    {
        var project = await ProjectAsync(projectId, ct);
        var style = await db.StyleEntry.AsNoTracking().Where(s => s.ProjectId == projectId).OrderBy(s => s.Term).ToListAsync(ct);
        var documents = await db.Document.AsNoTracking().Where(d => d.ProjectId == projectId).OrderBy(d => d.Id).ToListAsync(ct);
        var heads = new List<Contract.DocumentHead>();
        foreach (var document in documents)
        {
            heads.Add(await HeadOfAsync(document, ct));
        }

        return new Contract.ProjectState(Summary(project), [.. style.Select(StyleOf)], heads);
    }

    /// <summary>Adds the entries the website does not have yet (by kind and term, ignoring case) and fills empty decisions and notes; returns the whole style sheet.</summary>
    public async Task<List<Contract.StyleEntry>> MergeStyleAsync(long projectId, IReadOnlyList<Contract.StyleEntry> entries, CancellationToken ct = default)
    {
        await ProjectAsync(projectId, ct);
        var existing = await db.StyleEntry.Where(s => s.ProjectId == projectId).ToListAsync(ct);
        foreach (var entry in entries.Take(2000))
        {
            var term = (entry.Term ?? "").Trim();
            if (term.Length is 0 or > 200 || !Enum.TryParse<StyleCategory>(entry.Category, out var category))
            {
                continue;
            }

            var match = existing.FirstOrDefault(s => s.Category == category && string.Equals(s.Term, term, StringComparison.CurrentCultureIgnoreCase));
            if (match is null)
            {
                match = new StyleEntry { ProjectId = projectId, Category = category, Term = term };
                db.StyleEntry.Add(match);
                existing.Add(match);
            }

            if (string.IsNullOrWhiteSpace(match.Decision) && !string.IsNullOrWhiteSpace(entry.Decision))
            {
                match.Decision = Clip(entry.Decision, 2000);
            }

            if (string.IsNullOrWhiteSpace(match.Note) && !string.IsNullOrWhiteSpace(entry.Note))
            {
                match.Note = Clip(entry.Note, 2000);
            }
        }

        await db.SaveChangesAsync(ct);
        return [.. existing.OrderBy(s => s.Term).Select(StyleOf)];
    }

    // ---- Documents and versions -------------------------------------------------------------------------------------

    /// <summary>A document made on the desktop: its first version exactly as it is there, the Word file it came from kept as its original.</summary>
    public async Task<Contract.DocumentHead> CreateDocumentAsync(long projectId, Contract.DocumentCreate create, CancellationToken ct = default)
    {
        var project = await ProjectAsync(projectId, ct);
        var title = (create.Title ?? "").Trim();
        if (title.Length is 0 or > 200)
        {
            throw new DesktopApiException("Bitte gib dem Dokument einen Titel (höchstens 200 Zeichen).", field: "title");
        }

        // sent again (the answer got lost on the way): the document that is there
        if (create.ClientId is { } clientId && await db.Document.FirstOrDefaultAsync(d => d.ProjectId == project.Id && d.ClientId == clientId, ct) is { } known)
        {
            return await HeadOfAsync(known, ct);
        }

        var kind = Enum.TryParse<DocumentKind>(create.Kind, out var parsed) ? parsed : DocumentKind.Text;
        var bytes = FileOf(create.FileBase64);
        var fileName = FileStoreService.SafeFileName(string.IsNullOrWhiteSpace(create.FileName) ? title + ".txt" : create.FileName);
        var paragraphs = Clean(create.Paragraphs);
        StoredFile? original = null;
        if (bytes is not null)
        {
            original = await files.SaveAsync(bytes, fileName, ContentTypeOf(kind), FileKind.Original, projectId: project.Id, customerId: project.CustomerId, ct: ct);
        }

        var document = new Document
        {
            ProjectId = project.Id,
            Title = title,
            FileName = fileName,
            Kind = kind,
            OriginalFile = original,
            CurrentVersionNo = 1,
            ClientId = create.ClientId,
        };
        document.Versions.Add(NewVersion(1, paragraphs, VersionOrigin.Import, "Original", null, DiffStats.None));
        db.Document.Add(document);
        projects.AddHistory(project.CustomerId, $"Dokument „{title}“ aus der Desktop-App", null, project.Id);
        await db.SaveChangesAsync(ct);
        return await HeadOfAsync(document, ct);
    }

    public async Task<Contract.DocumentHead> HeadAsync(long documentId, CancellationToken ct = default) => await HeadOfAsync(await DocumentAsync(documentId, ct), ct);

    public async Task<List<Contract.Version>> VersionsAsync(long documentId, int from, CancellationToken ct = default)
    {
        await DocumentAsync(documentId, ct);
        var versions = await db.DocumentVersion.AsNoTracking().Where(v => v.DocumentId == documentId && v.VersionNo >= from).OrderBy(v => v.VersionNo).ToListAsync(ct);
        var original = await db.Document.AsNoTracking().Where(d => d.Id == documentId).Select(d => d.OriginalFileId).FirstAsync(ct);
        return [.. versions.Select(v => new Contract.Version(v.VersionNo, v.Origin.ToString(), v.Label, v.Comment, DocumentService.ParagraphsOf(v), v.Origin != VersionOrigin.Working,
            v.SourceFileId is not null || (v.VersionNo == 1 && original is not null), v.CreateDate))];
    }

    /// <summary>Writes version <paramref name="number"/> by the rules of the contract; false (and nothing written) on a conflict.</summary>
    public async Task<(bool Applied, Contract.DocumentHead Head)> PutVersionAsync(long documentId, int number, Contract.VersionPut put, CancellationToken ct = default)
    {
        var document = await DocumentAsync(documentId, ct, tracked: true);
        var paragraphs = Clean(put.Paragraphs);
        var hash = Contract.HashOf(paragraphs);
        var origin = OriginOf(put);
        var latest = await db.DocumentVersion.FirstAsync(v => v.DocumentId == documentId && v.VersionNo == document.CurrentVersionNo, ct);
        var latestHash = Contract.HashOf(DocumentService.ParagraphsOf(latest));
        var latestClosed = latest.Origin != VersionOrigin.Working;

        if (number == document.CurrentVersionNo + 1)
        {
            if (!latestClosed)
            {
                latest.Origin = VersionOrigin.Manual; // the pass ends with the next version
            }

            var version = NewVersion(number, paragraphs, origin, Label(put.Label), Label(put.Comment, 2000),
                DocumentDiff.Stats(DocumentDiff.Compare(DocumentService.ParagraphsOf(latest), paragraphs)));
            version.DocumentId = documentId;
            if (FileOf(put.FileBase64) is { } bytes)
            {
                var project = await db.Project.AsNoTracking().FirstAsync(p => p.Id == document.ProjectId, ct);
                version.SourceFile = await files.SaveAsync(bytes, FileStoreService.SafeFileName(put.FileName ?? "Datei.docx"), ContentTypeOf(DocumentKind.Docx), FileKind.Original,
                    projectId: project.Id, customerId: project.CustomerId, ct: ct);
            }

            db.DocumentVersion.Add(version);
            document.CurrentVersionNo = number;
            await db.SaveChangesAsync(ct);
            return (true, await HeadOfAsync(document, ct));
        }

        if (number == document.CurrentVersionNo)
        {
            if (latestHash == hash && latestClosed == put.IsClosed)
            {
                if (put.IsClosed && (Label(put.Label) != latest.Label || Label(put.Comment, 2000) != latest.Comment) && put.Label is not null)
                {
                    latest.Label = Label(put.Label);
                    latest.Comment = Label(put.Comment, 2000);
                    await db.SaveChangesAsync(ct);
                }

                return (true, await HeadOfAsync(document, ct));
            }

            if (latestClosed)
            {
                return (false, await HeadOfAsync(document, ct)); // a closed version is never changed: the website's text stays
            }

            var before = await db.DocumentVersion.AsNoTracking().FirstOrDefaultAsync(v => v.DocumentId == documentId && v.VersionNo == number - 1, ct);
            var stats = before is null ? DiffStats.None : DocumentDiff.Stats(DocumentDiff.Compare(DocumentService.ParagraphsOf(before), paragraphs));
            Fill(latest, paragraphs, stats);
            if (put.IsClosed)
            {
                latest.Origin = origin;
                latest.Label = Label(put.Label) ?? latest.Label;
                latest.Comment = Label(put.Comment, 2000) ?? latest.Comment;
            }

            await db.SaveChangesAsync(ct);
            return (true, await HeadOfAsync(document, ct));
        }

        if (number >= 1 && number < document.CurrentVersionNo)
        {
            var old = await db.DocumentVersion.AsNoTracking().FirstAsync(v => v.DocumentId == documentId && v.VersionNo == number, ct);
            return (Contract.HashOf(DocumentService.ParagraphsOf(old)) == hash, await HeadOfAsync(document, ct));
        }

        return (false, await HeadOfAsync(document, ct));
    }

    /// <summary>The Word file a version came from (version 1: the original of a Word document; a file of the customer), or null.</summary>
    public async Task<(byte[] Bytes, string FileName)?> FileAsync(long documentId, int number, CancellationToken ct = default)
    {
        var document = await DocumentAsync(documentId, ct);
        var version = await db.DocumentVersion.AsNoTracking().FirstOrDefaultAsync(v => v.DocumentId == documentId && v.VersionNo == number, ct);
        var fileId = version?.SourceFileId ?? (number == 1 ? document.OriginalFileId : null);
        var file = fileId is null ? null : await db.StoredFile.AsNoTracking().FirstOrDefaultAsync(f => f.Id == fileId, ct);
        if (file is null)
        {
            return null;
        }

        return (await files.ReadAllAsync(file, ct), file.FileName);
    }

    /// <summary>The document was deleted on the desktop: it goes here too (with its versions and remarks).</summary>
    public async Task DeleteDocumentAsync(long documentId, CancellationToken ct = default)
    {
        var document = await DocumentAsync(documentId, ct, tracked: true);
        var customerId = await db.Project.AsNoTracking().Where(p => p.Id == document.ProjectId).Select(p => p.CustomerId).FirstAsync(ct);
        db.Document.Remove(document);
        projects.AddHistory(customerId, $"Dokument „{document.Title}“ in der Desktop-App gelöscht", null, document.ProjectId);
        await db.SaveChangesAsync(ct);
    }

    // ---- Remarks ----------------------------------------------------------------------------------------------------

    public async Task<List<Contract.Comment>> CommentsAsync(long documentId, CancellationToken ct = default)
    {
        await DocumentAsync(documentId, ct);
        var rows = await db.DocumentComment.AsNoTracking().Where(c => c.DocumentId == documentId).OrderBy(c => c.Id).ToListAsync(ct);
        var authors = await AuthorsAsync(rows, ct);
        return [.. rows.Select(c => CommentOf(c, authors))];
    }

    /// <summary>A remark of the desktop (the same client id twice stays one remark).</summary>
    public async Task<Contract.Comment> AddCommentAsync(long documentId, Contract.CommentPut put, CancellationToken ct = default)
    {
        await DocumentAsync(documentId, ct);
        var comment = await db.DocumentComment.FirstOrDefaultAsync(c => c.DocumentId == documentId && c.ClientId == put.ClientId, ct);
        if (comment is null)
        {
            comment = new DocumentComment
            {
                DocumentId = documentId,
                ClientId = put.ClientId,
                AuthorUserId = current.UserId,
                AuthorName = current.Name,
            };
            db.DocumentComment.Add(comment);
        }

        Apply(comment, put);
        await db.SaveChangesAsync(ct);
        return CommentOf(comment, await AuthorsAsync([comment], ct));
    }

    public async Task<Contract.Comment> UpdateCommentAsync(long documentId, long commentId, Contract.CommentPut put, CancellationToken ct = default)
    {
        await DocumentAsync(documentId, ct);
        var comment = await db.DocumentComment.FirstOrDefaultAsync(c => c.DocumentId == documentId && c.Id == commentId, ct)
                      ?? throw new DesktopApiException("Diese Anmerkung gibt es nicht mehr.", StatusCodes.Status404NotFound);
        Apply(comment, put);
        await db.SaveChangesAsync(ct);
        return CommentOf(comment, await AuthorsAsync([comment], ct));
    }

    public async Task DeleteCommentAsync(long documentId, long commentId, CancellationToken ct = default)
    {
        await DocumentAsync(documentId, ct);
        await db.DocumentComment.Where(c => c.DocumentId == documentId && c.Id == commentId).ExecuteDeleteAsync(ct);
    }

    // ---- Working time -----------------------------------------------------------------------------------------------

    /// <summary>
    /// Working time of the desktop editor as automatic time entries of the project (kept by the client id: a block that grew replaces the one here), with the
    /// words of the block as an activity. A block that is already on an invoice stays as it was.
    /// </summary>
    public async Task<Contract.TimeResult> PutTimeAsync(long projectId, IReadOnlyList<Contract.TimeBlock> blocks, CancellationToken ct = default)
    {
        await ProjectAsync(projectId, ct);
        var userId = current.UserId!.Value;
        var documentIds = await db.Document.AsNoTracking().Where(d => d.ProjectId == projectId).Select(d => d.Id).ToListAsync(ct);
        int saved = 0, billed = 0;
        foreach (var block in blocks.Take(500))
        {
            if (block.Seconds <= 0 || block.End < block.Start)
            {
                continue;
            }

            var entry = await db.TimeEntry.IgnoreQueryFilters().FirstOrDefaultAsync(t => t.ClientId == block.ClientId, ct);
            if (entry is { InvoiceLineId: not null } || entry is { UpdateState: UpdateState.Deleted })
            {
                billed += entry.InvoiceLineId is null ? 0 : 1;
                continue; // billed, or deleted on the website on purpose: it stays as it is
            }

            if (entry is not null && entry.ProjectId != projectId)
            {
                continue;
            }

            if (entry is null)
            {
                entry = new TimeEntry { ProjectId = projectId, UserId = userId, Kind = TimeEntryKind.Auto, ClientId = block.ClientId, Note = "Desktop-App" };
                db.TimeEntry.Add(entry);
            }

            entry.DocumentId = block.DocumentId is { } documentId && documentIds.Contains(documentId) ? documentId : null;
            entry.StartDate = DateTime.SpecifyKind(block.Start, DateTimeKind.Utc);
            entry.EndDate = DateTime.SpecifyKind(block.End, DateTimeKind.Utc);
            entry.Seconds = Math.Clamp(block.Seconds, 0, 24 * 3600);
            await db.SaveChangesAsync(ct);

            if (entry.DocumentId is { } activityDocument)
            {
                var activity = await db.WorkActivity.FirstOrDefaultAsync(a => a.TimeEntryId == entry.Id, ct);
                if (activity is null)
                {
                    activity = new WorkActivity { UserId = userId, ProjectId = projectId, DocumentId = activityDocument, TimeEntryId = entry.Id };
                    db.WorkActivity.Add(activity);
                }

                activity.At = entry.EndDate;
                activity.ActiveSeconds = entry.Seconds;
                activity.Keystrokes = Math.Clamp(block.Keystrokes, 0, 10_000_000);
                activity.WordsAdded = Math.Max(0, block.WordsAdded);
                activity.WordsChanged = Math.Max(0, block.WordsChanged);
                activity.WordsRemoved = Math.Max(0, block.WordsRemoved);
                await db.SaveChangesAsync(ct);
            }

            saved++;
        }

        return new Contract.TimeResult(saved, billed);
    }

    // ---- Plumbing ---------------------------------------------------------------------------------------------------

    private void RequireStaff()
    {
        if (current.Role is not (UserRole.Admin or UserRole.User))
        {
            throw new DesktopApiException("Nur das Lektorat darf das.", StatusCodes.Status403Forbidden);
        }
    }

    private async Task<Project> ProjectAsync(long projectId, CancellationToken ct)
    {
        RequireStaff();
        return await db.Project.AsNoTracking().Include(p => p.Customer).FirstOrDefaultAsync(p => p.Id == projectId, ct)
               ?? throw new DesktopApiException("Dieses Projekt gibt es auf der Website nicht (mehr).", StatusCodes.Status404NotFound);
    }

    private async Task<Document> DocumentAsync(long documentId, CancellationToken ct, bool tracked = false)
    {
        RequireStaff();
        var query = tracked ? db.Document : db.Document.AsNoTracking();
        return await query.FirstOrDefaultAsync(d => d.Id == documentId, ct)
               ?? throw new DesktopApiException("Dieses Dokument gibt es auf der Website nicht (mehr).", StatusCodes.Status404NotFound);
    }

    private async Task<Contract.DocumentHead> HeadOfAsync(Document document, CancellationToken ct)
    {
        var latest = await db.DocumentVersion.AsNoTracking().FirstAsync(v => v.DocumentId == document.Id && v.VersionNo == document.CurrentVersionNo, ct);
        return new Contract.DocumentHead(document.Id, document.Title, document.FileName, document.Kind.ToString(), latest.VersionNo,
            Contract.HashOf(DocumentService.ParagraphsOf(latest)), latest.Origin != VersionOrigin.Working, latest.UpdateDate);
    }

    private static Contract.ProjectSummary Summary(Project project) => new(project.Id, project.Number, project.Title, CustomerName(project.Customer),
        project.Status.ToString(), project.DueDate);

    private static string CustomerName(Customer? customer) =>
        customer is null ? "" : !string.IsNullOrWhiteSpace(customer.Company) ? customer.Company! : $"{customer.FirstName} {customer.LastName}".Trim();

    private static Contract.StyleEntry StyleOf(StyleEntry entry) => new(entry.Category.ToString(), entry.Term, entry.Decision, entry.Note);

    private async Task<Dictionary<long, (string Name, UserRole Role)>> AuthorsAsync(IReadOnlyList<DocumentComment> comments, CancellationToken ct)
    {
        var ids = comments.Where(c => c.AuthorUserId is not null).Select(c => c.AuthorUserId!.Value).Distinct().ToList();
        return await db.User.IgnoreQueryFilters().AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => (u.DisplayName, u.Role), ct);
    }

    private static Contract.Comment CommentOf(DocumentComment comment, IReadOnlyDictionary<long, (string Name, UserRole Role)> authors)
    {
        var author = comment.AuthorUserId is { } id && authors.TryGetValue(id, out var user) ? user : ((string Name, UserRole Role)?)null;
        var isStaff = comment.ShareLinkId is null && comment.Source is null && author is { Role: UserRole.Admin or UserRole.User };
        var name = !string.IsNullOrWhiteSpace(comment.AuthorName) ? comment.AuthorName! : author?.Name ?? "Unbekannt";
        return new Contract.Comment(comment.Id, comment.ClientId, comment.VersionNo, comment.ParagraphIndex, comment.Quote, comment.Text, name, comment.IsResolved, isStaff,
            DateTime.SpecifyKind(comment.WrittenDate ?? comment.CreateDate, DateTimeKind.Utc), DateTime.SpecifyKind(comment.UpdateDate, DateTimeKind.Utc));
    }

    private void Apply(DocumentComment comment, Contract.CommentPut put)
    {
        var text = (put.Text ?? "").Trim();
        if (text.Length == 0)
        {
            throw new DesktopApiException("Eine Anmerkung braucht einen Text.", field: "text");
        }

        comment.Text = Clip(text, 5000)!;
        comment.VersionNo = Math.Max(1, put.Version);
        comment.ParagraphIndex = Math.Max(0, put.Paragraph);
        comment.Quote = Clip(put.Quote, 500);
        if (comment.IsResolved != put.IsResolved)
        {
            comment.IsResolved = put.IsResolved;
            comment.ResolvedDate = put.IsResolved ? clock.GetUtcNow().UtcDateTime : null;
        }
    }

    private static VersionOrigin OriginOf(Contract.VersionPut put)
    {
        var origin = Enum.TryParse<VersionOrigin>(put.Origin, out var parsed) ? parsed : VersionOrigin.Manual;
        if (!put.IsClosed)
        {
            return VersionOrigin.Working;
        }

        return origin == VersionOrigin.Working ? VersionOrigin.Manual : origin;
    }

    private static DocumentVersion NewVersion(int number, IReadOnlyList<string> paragraphs, VersionOrigin origin, string? label, string? comment, DiffStats stats)
    {
        var version = new DocumentVersion { VersionNo = number, Origin = origin, Label = label, Comment = comment };
        Fill(version, paragraphs, stats);
        return version;
    }

    private static void Fill(DocumentVersion version, IReadOnlyList<string> paragraphs, DiffStats stats)
    {
        version.Text = TextMetrics.JoinParagraphs(paragraphs);
        version.ParagraphCount = paragraphs.Count;
        version.WordCount = TextMetrics.CountWords(paragraphs);
        version.CharCount = TextMetrics.CountCharacters(paragraphs);
        version.WordsAdded = stats.WordsAdded;
        version.WordsRemoved = stats.WordsRemoved;
        version.WordsChanged = stats.WordsChanged;
    }

    /// <summary>The paragraphs as the website keeps them: a line feed inside one is a line break (U+2028), no carriage returns.</summary>
    private static List<string> Clean(IReadOnlyList<string>? paragraphs)
    {
        var list = (paragraphs ?? []).Select(p => (p ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Replace('\n', TextMetrics.LineBreak)).ToList();
        return list.Count == 0 ? [""] : list;
    }

    private static byte[]? FileOf(string? base64)
    {
        if (string.IsNullOrEmpty(base64))
        {
            return null;
        }

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(base64);
        }
        catch (FormatException)
        {
            throw new DesktopApiException("Die Datei kam beschädigt an.", field: "file");
        }

        return bytes.LongLength > Contract.MaxFileBytes ? throw new DesktopApiException("Die Datei ist zu groß.", field: "file") : bytes;
    }

    private static string ContentTypeOf(DocumentKind kind) => kind switch
    {
        DocumentKind.Docx => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        DocumentKind.Pdf => "application/pdf",
        _ => "text/plain; charset=utf-8",
    };

    private static string? Label(string? text, int max = 120) => string.IsNullOrWhiteSpace(text) ? null : Clip(text.Trim(), max);

    private static string? Clip(string? text, int max) => text is null ? null : text.Length > max ? text[..max] : text;
}
