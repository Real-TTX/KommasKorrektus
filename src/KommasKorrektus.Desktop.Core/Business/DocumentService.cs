using KommasKorrektus.Core.Diff;
using KommasKorrektus.Core.Documents;
using KommasKorrektus.Core.Writing;
using KommasKorrektus.Desktop.Core.Infrastructure;
using KommasKorrektus.Desktop.Core.Models;

namespace KommasKorrektus.Desktop.Core.Business;

/// <summary>What an import made: the document (or the new version of one), what the reading had to guess and how many remarks came with the file.</summary>
public sealed record ImportResult(Document Document, DocumentVersion Version, IReadOnlyList<string> Notes, int Remarks);

/// <summary>
/// What a save did: the version the text is in now, whether it began a new version (the pass before was closed), and whether the text met a change made
/// elsewhere meanwhile (then it went into a version of its own and nothing was lost).
/// </summary>
public sealed record SaveResult(DocumentVersion Version, bool IsNewVersion, bool IsConflict)
{
    /// <summary>What this save changed against the text before it (words added, changed, removed: the working time counts them).</summary>
    public DiffStats Delta { get; init; } = DiffStats.None;
}

/// <summary>
/// The documents of a project and their versions – the same rules as the web app's DocumentService: the import of a file (Word, PDF, text), saving (a version
/// is a pass over the text: saves go into the version being worked on until the editor closes it, then the next change begins a new one), a file the customer
/// sent back as the next version (the next round), putting an old version back, and the comparison of two versions. Nothing is ever overwritten except the
/// version still being worked on.
/// </summary>
public static class DocumentService
{
    public const int MaxTitleLength = 200;
    public const int MaxNotesLength = 20_000;
    public const int MaxLabelLength = 120;

    /// <summary>The file types the import reads.</summary>
    public static readonly IReadOnlyList<string> Extensions = [".docx", ".pdf", ".txt", ".md"];

    /// <summary>The documents of a project, by title.</summary>
    public static List<Document> List(Guid projectId)
    {
        AccessGuard.EnsureReadable(projectId);
        return KkStore.Load<Document>(projectId);
    }

    public static Document? Get(Guid id) => KkStore.Find<Document>(id);

    // ---- Import -----------------------------------------------------------------------------------------------------

    /// <summary>Reads a file and makes a document with its first version (the text as the author delivered it); a Word file is kept for the export.</summary>
    public static ImportResult Import(Guid projectId, string fileName, byte[] bytes, string? title = null, bool importRemarks = true)
    {
        using var gate = DataGate.Enter();
        AccessGuard.EnsureWritable(projectId);
        var read = DocumentReader.Read(fileName, bytes, importRemarks);
        var now = AppClock.Stamp();
        var documentId = Guid.NewGuid();
        StoredFile? original = null;
        var version = NewVersion(projectId, documentId, 1, read.Paragraphs, VersionOrigin.Import, "Original", closed: true, DiffStats.None, now);
        var document = new Document
        {
            Id = documentId,
            ProjectId = projectId,
            Title = CleanTitle(string.IsNullOrWhiteSpace(title) ? Path.GetFileNameWithoutExtension(fileName) : title),
            FileName = Path.GetFileName(fileName),
            Kind = read.Kind,
            CurrentVersion = 1,
            Words = version.Words,
            Characters = version.Characters,
            ImportNotes = string.Join(' ', read.Notes),
            CreateDate = now,
            UpdateDate = now,
        };
        KkStore.InTransaction(() =>
        {
            if (read.Kind == DocumentKind.Docx)
            {
                original = FileService.Store(projectId, documentId, fileName, bytes);
            }

            KkStore.Save(document = document with { OriginalFileId = original?.Id });
            KkStore.Save(version);
            AddImportedRemarks(document, 1, read);
        });

        Log.Info($"Document {documentId} imported ({read.Kind}, {read.Paragraphs.Count} paragraphs, {read.Remarks.Count} remarks)");
        Changed(EntityKind.Document, projectId, documentId);
        return new ImportResult(document, version, read.Notes, read.Remarks.Count);
    }

    /// <summary>A document written here: its first version is the given text (pasted or empty).</summary>
    public static Document Create(Guid projectId, string title, string? text = null)
    {
        using var gate = DataGate.Enter();
        AccessGuard.EnsureWritable(projectId);
        var cleanTitle = CleanTitle(title);
        var paragraphs = string.IsNullOrWhiteSpace(text) ? new List<string> { "" } : PlainTextReader.Read(text).Paragraphs.ToList();
        var now = AppClock.Stamp();
        var documentId = Guid.NewGuid();
        var version = NewVersion(projectId, documentId, 1, paragraphs, VersionOrigin.Import, "Original", closed: true, DiffStats.None, now);
        var document = new Document
        {
            Id = documentId,
            ProjectId = projectId,
            Title = cleanTitle,
            Kind = DocumentKind.Text,
            CurrentVersion = 1,
            Words = version.Words,
            Characters = version.Characters,
            CreateDate = now,
            UpdateDate = now,
        };
        KkStore.InTransaction(() =>
        {
            KkStore.Save(document);
            KkStore.Save(version);
        });
        Changed(EntityKind.Document, projectId, documentId);
        return document;
    }

    /// <summary>
    /// A file the customer sent back is the next version of the document: its text becomes the version (compared with the one before, so that "what did the customer
    /// change" is the comparison of the last two), the file is kept with it and is the base of the formatting from here on (a new round). An open pass ends with it.
    /// </summary>
    public static ImportResult AddCustomerFile(Guid documentId, string fileName, byte[] bytes, string? label = null, bool importRemarks = true)
    {
        using var gate = DataGate.Enter();
        var (document, _) = AccessGuard.EnsureDocumentWritable(documentId);
        var read = DocumentReader.Read(fileName, bytes, importRemarks);
        var latest = Latest(documentId);
        var number = latest.Number + 1;
        var now = AppClock.Stamp();
        var cleanLabel = CleanLabel(string.IsNullOrWhiteSpace(label) ? $"Datei vom Kunden ({Path.GetFileName(fileName)})" : label);
        var stats = DocumentDiff.Stats(DocumentDiff.Compare(latest.Paragraphs, read.Paragraphs));
        DocumentVersion version = null!;
        KkStore.InTransaction(() =>
        {
            if (!latest.IsClosed)
            {
                KkStore.Save(latest with { IsClosed = true, Origin = VersionOrigin.Manual, UpdateDate = now });
            }

            var file = read.Kind == DocumentKind.Docx ? FileService.Store(document.ProjectId, documentId, fileName, bytes) : null;
            version = NewVersion(document.ProjectId, documentId, number, read.Paragraphs, VersionOrigin.Upload, cleanLabel, closed: true, stats, now) with { SourceFileId = file?.Id };
            KkStore.Save(version);
            KkStore.Save(document = WithLatest(document, version, now));
            AddImportedRemarks(document, number, read);
        });

        Changed(EntityKind.Version, document.ProjectId, documentId);
        return new ImportResult(document, version, read.Notes, read.Remarks.Count);
    }

    // ---- Change and delete ------------------------------------------------------------------------------------------

    public static Document Update(Guid documentId, DocumentInput input)
    {
        using var gate = DataGate.Enter();
        var (document, _) = AccessGuard.EnsureDocumentWritable(documentId);
        var notes = (input.Notes ?? "").Trim();
        if (notes.Length > MaxNotesLength)
        {
            throw new BusinessException($"Die Notizen sind zu lang (höchstens {MaxNotesLength:N0} Zeichen).", nameof(DocumentInput.Notes));
        }

        var changed = document with { Title = CleanTitle(input.Title), Notes = notes, UpdateDate = AppClock.Stamp() };
        KkStore.Save(changed);
        Changed(EntityKind.Document, document.ProjectId, documentId);
        return changed;
    }

    /// <summary>Deletes a document with its versions, remarks and files.</summary>
    public static void Delete(Guid documentId)
    {
        using var gate = DataGate.Enter();
        var (document, project) = AccessGuard.EnsureDocumentWritable(documentId);
        var keepTombstones = SyncService.IsConnected;
        var when = AppClock.Stamp();
        KkStore.InTransaction(() =>
        {
            // a document of the website goes there too (the sync deletes it with the next round)
            if (document.WebDocumentId is { } webId && project.IsWebLinked)
            {
                KkStore.Save(project with { WebDeletedDocuments = [.. project.WebDeletedDocuments, webId], UpdateDate = when });
            }

            foreach (var id in KkStore.ChildIds(EntityKind.Version, documentId))
            {
                KkStore.Delete(EntityKind.Version, id, when, keepTombstones);
            }

            foreach (var id in KkStore.ChildIds(EntityKind.Remark, documentId))
            {
                KkStore.Delete(EntityKind.Remark, id, when, keepTombstones);
            }

            foreach (var id in KkStore.ChildIds(EntityKind.File, documentId))
            {
                FileService.Delete(id, when, keepTombstones);
            }

            KkStore.Delete(EntityKind.Document, documentId, when, keepTombstones);
        });
        Log.Info($"Document {documentId} deleted");
        Changed(EntityKind.Document, document.ProjectId, documentId);
    }

    // ---- Versions ---------------------------------------------------------------------------------------------------

    /// <summary>The versions of a document, oldest first.</summary>
    public static List<DocumentVersion> Versions(Guid documentId)
    {
        AccessGuard.EnsureDocumentReadable(documentId);
        return [.. KkStore.LoadChildren<DocumentVersion>(documentId).OrderBy(version => version.Number)];
    }

    /// <summary>One version, or a BusinessException.</summary>
    public static DocumentVersion Version(Guid documentId, int number) =>
        Versions(documentId).FirstOrDefault(version => version.Number == number) ?? throw new BusinessException($"Die Version {number} gibt es nicht.");

    /// <summary>The newest version (every document has one).</summary>
    public static DocumentVersion Latest(Guid documentId) =>
        Versions(documentId).LastOrDefault() ?? throw new BusinessException("Dieses Dokument hat noch keinen Text (er ist noch nicht aus der Cloud angekommen).");

    /// <summary>
    /// What the editor compares the text with ("the version before"): the one below a version in work, but the version itself when it is closed (a pass that
    /// begins is changed against it). The editor fixes this number when it opens a text, so that the first save of a pass (which makes the next version) does not move it.
    /// </summary>
    public static int ReferenceOf(DocumentVersion latest) => latest.IsClosed ? latest.Number : Math.Max(1, latest.Number - 1);

    /// <summary>
    /// Saves the text of the editor. <paramref name="baseNumber"/> and <paramref name="baseParagraphs"/> are what the editor loaded or saved last: when the newest
    /// version is still that, the text goes into it (or into a new one, when its pass is closed). When the text changed elsewhere meanwhile (another computer), this
    /// text becomes a version of its own after it ("Konflikt …"), so that neither is lost.
    /// </summary>
    public static SaveResult SaveText(Guid documentId, int baseNumber, IReadOnlyList<string> baseParagraphs, IReadOnlyList<string> paragraphs)
    {
        using var gate = DataGate.Enter();
        var (document, _) = AccessGuard.EnsureDocumentWritable(documentId);
        var text = Normalize(paragraphs);
        var versions = Versions(documentId);
        var latest = versions.Last();
        var now = AppClock.Stamp();
        var isConflict = latest.Number != baseNumber || !latest.Paragraphs.SequenceEqual(Normalize(baseParagraphs), StringComparer.Ordinal);
        if (!isConflict && latest.Paragraphs.SequenceEqual(text, StringComparer.Ordinal))
        {
            return new SaveResult(latest, false, false);
        }

        DocumentVersion saved;
        var isNew = isConflict || latest.IsClosed;
        if (isNew)
        {
            var label = isConflict ? CleanLabel($"Konflikt ({AppInfo.MachineName})") : "";
            saved = NewVersion(document.ProjectId, documentId, latest.Number + 1, text, VersionOrigin.Working, label, closed: false,
                DocumentDiff.Stats(DocumentDiff.Compare(latest.Paragraphs, text)), now);
        }
        else
        {
            var before = versions.LastOrDefault(version => version.Number < latest.Number);
            var stats = before is null ? DiffStats.None : DocumentDiff.Stats(DocumentDiff.Compare(before.Paragraphs, text));
            saved = latest with
            {
                Paragraphs = text,
                Words = TextMetrics.CountWords(text),
                Characters = TextMetrics.CountCharacters(text),
                WordsAdded = stats.WordsAdded,
                WordsRemoved = stats.WordsRemoved,
                WordsChanged = stats.WordsChanged,
                UpdateDate = now,
            };
        }

        KkStore.InTransaction(() =>
        {
            if (isConflict && !latest.IsClosed)
            {
                KkStore.Save(latest with { IsClosed = true, Origin = VersionOrigin.Manual, UpdateDate = now });
            }

            KkStore.Save(saved);
            KkStore.Save(WithLatest(document, saved, now));
        });

        if (isConflict)
        {
            Log.Info($"Document {documentId}: the text changed elsewhere meanwhile; this text became version {saved.Number}");
        }

        Changed(EntityKind.Version, document.ProjectId, documentId);
        return new SaveResult(saved, isNew, isConflict) { Delta = DocumentDiff.Stats(DocumentDiff.Compare(latest.Paragraphs, text)) };
    }

    /// <summary>Closes the pass (the version being worked on): it keeps its text for good, the next change begins the next version.</summary>
    public static DocumentVersion ClosePass(Guid documentId, string? label = null, string? comment = null)
    {
        using var gate = DataGate.Enter();
        var (document, _) = AccessGuard.EnsureDocumentWritable(documentId);
        var latest = Latest(documentId);
        if (latest.IsClosed)
        {
            throw new BusinessException("Es gibt keinen offenen Durchgang: Seit dem letzten Abschluss wurde nichts geändert.");
        }

        var cleanComment = (comment ?? "").Trim();
        if (cleanComment.Length > 2000)
        {
            throw new BusinessException("Die Bemerkung ist zu lang (höchstens 2000 Zeichen).", "Comment");
        }

        var now = AppClock.Stamp();
        var closed = latest with
        {
            IsClosed = true,
            Origin = VersionOrigin.Manual,
            Label = string.IsNullOrWhiteSpace(label) ? latest.Label.Length > 0 ? latest.Label : $"Durchgang {latest.Number - 1}" : CleanLabel(label),
            Comment = cleanComment,
            UpdateDate = now,
        };
        KkStore.InTransaction(() =>
        {
            KkStore.Save(closed);
            KkStore.Save(document with { UpdateDate = now });
        });
        Changed(EntityKind.Version, document.ProjectId, documentId);
        return closed;
    }

    /// <summary>Puts an old version back: its text becomes a new version (nothing in between is lost). An open pass is closed first.</summary>
    public static DocumentVersion Restore(Guid documentId, int number)
    {
        using var gate = DataGate.Enter();
        var (document, _) = AccessGuard.EnsureDocumentWritable(documentId);
        var source = Version(documentId, number);
        var latest = Latest(documentId);
        var now = AppClock.Stamp();
        var restored = NewVersion(document.ProjectId, documentId, latest.Number + 1, source.Paragraphs, VersionOrigin.Restore, CleanLabel($"Version {number} wiederhergestellt"),
            closed: true, DocumentDiff.Stats(DocumentDiff.Compare(latest.Paragraphs, source.Paragraphs)), now);
        KkStore.InTransaction(() =>
        {
            if (!latest.IsClosed)
            {
                KkStore.Save(latest with { IsClosed = true, Origin = VersionOrigin.Manual, UpdateDate = now });
            }

            KkStore.Save(restored);
            KkStore.Save(WithLatest(document, restored, now));
        });
        Changed(EntityKind.Version, document.ProjectId, documentId);
        return restored;
    }

    /// <summary>Gives a closed version a new name and remark.</summary>
    public static DocumentVersion Describe(Guid documentId, int number, string label, string comment)
    {
        using var gate = DataGate.Enter();
        var (document, _) = AccessGuard.EnsureDocumentWritable(documentId);
        var version = Version(documentId, number);
        var cleanComment = (comment ?? "").Trim();
        if (cleanComment.Length > 2000)
        {
            throw new BusinessException("Die Bemerkung ist zu lang (höchstens 2000 Zeichen).", "Comment");
        }

        var changed = version with { Label = string.IsNullOrWhiteSpace(label) ? "" : CleanLabel(label), Comment = cleanComment, UpdateDate = AppClock.Stamp() };
        KkStore.Save(changed);
        Changed(EntityKind.Version, document.ProjectId, documentId);
        return changed;
    }

    /// <summary>Two versions compared (the rows and the places) with the numbers of what changed.</summary>
    public static (TextComparison Comparison, DiffStats Stats) Compare(Guid documentId, int fromNumber, int toNumber)
    {
        var versions = Versions(documentId);
        var from = versions.FirstOrDefault(version => version.Number == fromNumber) ?? throw new BusinessException($"Die Version {fromNumber} gibt es nicht.");
        var to = versions.FirstOrDefault(version => version.Number == toNumber) ?? throw new BusinessException($"Die Version {toNumber} gibt es nicht.");
        var comparison = DocumentDiff.CompareWithPlaces(from.Paragraphs, to.Paragraphs);
        return (comparison, DocumentDiff.Stats(comparison.Rows));
    }

    /// <summary>The number of the version the round of <paramref name="number"/> began with (version 1 or a file of the customer).</summary>
    public static int RoundStart(Guid documentId, int number) =>
        Versions(documentId).Where(version => version.Number <= number && (version.Number == 1 || version.SourceFileId is not null))
            .Select(version => version.Number).DefaultIfEmpty(1).Max();

    /// <summary>
    /// The Word file an export starts from: the file of the round the target version belongs to, brought to the starting version (its text with the changes
    /// accepted, formatting kept). Null when the round did not come as Word (or its file has not arrived from the cloud yet): the export makes a plain one.
    /// </summary>
    public static byte[]? BaseDocx(Guid documentId, int fromNumber, int toNumber)
    {
        var (document, _) = AccessGuard.EnsureDocumentReadable(documentId);
        var versions = Versions(documentId);
        var start = versions.Where(version => version.Number <= toNumber && (version.Number == 1 || version.SourceFileId is not null)).MaxBy(version => version.Number);
        if (start is null)
        {
            return null;
        }

        var fileId = start.Number == 1 ? document.Kind == DocumentKind.Docx ? document.OriginalFileId : null : start.SourceFileId;
        var docx = fileId is { } id ? FileService.Read(id) : null;
        if (docx is null)
        {
            return null;
        }

        var from = versions.FirstOrDefault(version => version.Number == fromNumber);
        return from is null || fromNumber == start.Number
            ? docx
            : DocxWriter.Write(docx, start.Paragraphs, from.Paragraphs, RevisionMode.Accepted, "KommasKorrektus", AppClock.UtcNow.UtcDateTime);
    }

    // ---- Plumbing ---------------------------------------------------------------------------------------------------

    /// <summary>
    /// The numbers a document keeps of its newest version (for the lists), after the cloud brought versions: written with the state and the time the row has, so
    /// that a value that only follows from the versions does not go up as a change of its own.
    /// </summary>
    internal static void RefreshLatest(Guid documentId)
    {
        var document = KkStore.Find<Document>(documentId);
        var latest = KkStore.LoadChildren<DocumentVersion>(documentId).Where(version => version.Number < 1_000_000).MaxBy(version => version.Number); // not the versions the web sync holds aside
        if (document is null || latest is null
            || (document.CurrentVersion == latest.Number && document.Words == latest.Words && document.Characters == latest.Characters))
        {
            return;
        }

        KkStore.Save(document with { CurrentVersion = latest.Number, Words = latest.Words, Characters = latest.Characters }, document.SyncState);
    }

    private static DocumentVersion NewVersion(Guid projectId, Guid documentId, int number, IReadOnlyList<string> paragraphs, VersionOrigin origin, string label, bool closed,
        DiffStats stats, DateTimeOffset now)
    {
        var text = Normalize(paragraphs);
        return new DocumentVersion
        {
            ProjectId = projectId,
            DocumentId = documentId,
            Number = number,
            Label = label,
            Origin = origin,
            Paragraphs = text,
            IsClosed = closed,
            Words = TextMetrics.CountWords(text),
            Characters = TextMetrics.CountCharacters(text),
            WordsAdded = stats.WordsAdded,
            WordsRemoved = stats.WordsRemoved,
            WordsChanged = stats.WordsChanged,
            CreateDate = now,
            UpdateDate = now,
        };
    }

    private static Document WithLatest(Document document, DocumentVersion latest, DateTimeOffset now) =>
        document with { CurrentVersion = latest.Number, Words = latest.Words, Characters = latest.Characters, UpdateDate = now };

    /// <summary>The paragraphs as the store keeps them: at least one, a line feed inside one is a line break (U+2028), no carriage returns.</summary>
    internal static List<string> Normalize(IReadOnlyList<string> paragraphs)
    {
        var text = paragraphs.Select(paragraph => (paragraph ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Replace('\n', TextMetrics.LineBreak)).ToList();
        return text.Count == 0 ? [""] : text;
    }

    private static void AddImportedRemarks(Document document, int version, DocumentReader.Result read)
    {
        foreach (var comment in read.Remarks)
        {
            KkStore.Save(new Remark
            {
                ProjectId = document.ProjectId,
                DocumentId = document.Id,
                Version = version,
                Paragraph = Math.Clamp(comment.ParagraphIndex, 0, Math.Max(0, read.Paragraphs.Count - 1)),
                Quote = comment.Quote ?? "",
                Text = comment.Text,
                Author = comment.Author ?? "Aus der Datei",
                IsDone = comment.Resolved,
                Source = read.Kind == DocumentKind.Docx ? "docx" : "pdf",
                Written = comment.Written is { } written ? new DateTimeOffset(DateTime.SpecifyKind(written, DateTimeKind.Utc)) : null,
                CreateDate = AppClock.Stamp(),
                UpdateDate = AppClock.Stamp(),
            });
        }
    }

    private static string CleanTitle(string? title)
    {
        var clean = (title ?? "").Trim();
        if (clean.Length == 0)
        {
            throw new BusinessException("Bitte gib dem Dokument einen Titel.", nameof(DocumentInput.Title));
        }

        return clean.Length > MaxTitleLength
            ? throw new BusinessException($"Der Titel ist zu lang (höchstens {MaxTitleLength} Zeichen).", nameof(DocumentInput.Title))
            : clean;
    }

    private static string CleanLabel(string label)
    {
        var clean = label.Trim();
        return clean.Length > MaxLabelLength ? clean[..MaxLabelLength] : clean;
    }

    private static void Changed(EntityKind kind, Guid projectId, Guid documentId)
    {
        DataEvents.Raise(kind, projectId, documentId);
        SyncService.Kick();
    }
}
