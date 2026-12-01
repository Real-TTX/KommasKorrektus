using KommasKorrektus.Desktop.Core.Infrastructure;
using KommasKorrektus.Desktop.Core.Models;

namespace KommasKorrektus.Desktop.Core.Business;

/// <summary>
/// The remarks of the editor on the paragraphs of a document (and those that came with an imported file): write, change, tick off, delete. The open remarks
/// written here go into the Word export with changes as comments of Word (<see cref="ExportService"/>).
/// </summary>
public static class RemarkService
{
    public const int MaxTextLength = 5000;
    public const int MaxQuoteLength = 500;

    /// <summary>The remarks of a document, in the order of the text.</summary>
    public static List<Remark> List(Guid documentId)
    {
        AccessGuard.EnsureDocumentReadable(documentId);
        return [.. KkStore.LoadChildren<Remark>(documentId).OrderBy(remark => remark.Paragraph).ThenBy(remark => remark.CreateDate)];
    }

    /// <summary>The open remarks of the documents of a project, by document (for the lists).</summary>
    public static IReadOnlyDictionary<Guid, int> OpenByDocument(Guid projectId)
    {
        AccessGuard.EnsureReadable(projectId);
        return KkStore.Load<Remark>(projectId).Where(remark => !remark.IsDone).GroupBy(remark => remark.DocumentId).ToDictionary(group => group.Key, group => group.Count());
    }

    /// <summary>A remark on a paragraph of the version <paramref name="version"/>; <paramref name="quote"/> are the words it is about (may be empty).</summary>
    public static Remark Add(Guid documentId, int version, int paragraph, string? quote, string text)
    {
        using var gate = DataGate.Enter();
        var (document, _) = AccessGuard.EnsureDocumentWritable(documentId);
        var now = AppClock.Stamp();
        var remark = new Remark
        {
            ProjectId = document.ProjectId,
            DocumentId = documentId,
            Version = Math.Max(1, version),
            Paragraph = Math.Max(0, paragraph),
            Quote = CleanQuote(quote),
            Text = CleanText(text),
            Author = SettingsService.AuthorName,
            CreateDate = now,
            UpdateDate = now,
        };
        KkStore.Save(remark);
        Changed(document.ProjectId, documentId);
        return remark;
    }

    public static Remark Update(Guid remarkId, string text)
    {
        using var gate = DataGate.Enter();
        var (remark, document) = Writable(remarkId);
        var changed = remark with { Text = CleanText(text), UpdateDate = AppClock.Stamp() };
        KkStore.Save(changed);
        Changed(document.ProjectId, document.Id);
        return changed;
    }

    /// <summary>Ticks a remark off (it stays, greyed, and no longer goes into the export) or opens it again.</summary>
    public static Remark SetDone(Guid remarkId, bool isDone)
    {
        using var gate = DataGate.Enter();
        var (remark, document) = Writable(remarkId);
        var changed = remark with { IsDone = isDone, UpdateDate = AppClock.Stamp() };
        KkStore.Save(changed);
        Changed(document.ProjectId, document.Id);
        return changed;
    }

    public static void Delete(Guid remarkId)
    {
        using var gate = DataGate.Enter();
        var (remark, document) = Writable(remarkId);
        var when = AppClock.Stamp();
        KkStore.InTransaction(() =>
        {
            // a remark of the website goes there too (the sync deletes it with the next round)
            if (remark.WebCommentId is { } webId && document.IsWebLinked)
            {
                KkStore.Save(document with { WebDeletedRemarks = [.. document.WebDeletedRemarks, webId], UpdateDate = when });
            }

            KkStore.Delete(EntityKind.Remark, remarkId, when, SyncService.IsConnected);
        });
        Changed(document.ProjectId, document.Id);
    }

    private static (Remark Remark, Document Document) Writable(Guid remarkId)
    {
        var remark = KkStore.Find<Remark>(remarkId) ?? throw new BusinessException("Diese Anmerkung gibt es nicht mehr.");
        var (document, _) = AccessGuard.EnsureDocumentWritable(remark.DocumentId);
        return (remark, document);
    }

    private static string CleanText(string? text)
    {
        var clean = (text ?? "").Trim();
        if (clean.Length == 0)
        {
            throw new BusinessException("Bitte schreib, was zu sagen ist.", nameof(Remark.Text));
        }

        return clean.Length > MaxTextLength
            ? throw new BusinessException($"Die Anmerkung ist zu lang (höchstens {MaxTextLength:N0} Zeichen).", nameof(Remark.Text))
            : clean;
    }

    private static string CleanQuote(string? quote)
    {
        var clean = (quote ?? "").Replace((char)0x2028, ' ').Trim();
        return clean.Length > MaxQuoteLength ? clean[..MaxQuoteLength] : clean;
    }

    private static void Changed(Guid projectId, Guid documentId)
    {
        DataEvents.Raise(EntityKind.Remark, projectId, documentId);
        SyncService.Kick();
    }
}
