using System.Text;
using KommasKorrektus.Core.Diff;
using KommasKorrektus.Core.Documents;
using KommasKorrektus.Core.Writing;
using KommasKorrektus.Desktop.Core.Infrastructure;
using KommasKorrektus.Desktop.Core.Models;

namespace KommasKorrektus.Desktop.Core.Business;

/// <summary>What an export makes (the same formats as the web app).</summary>
public enum ExportFormat
{
    /// <summary>Word with the changes as tracked changes (and the remarks as comments): the author accepts or rejects them in Word.</summary>
    DocxTracked = 0,

    /// <summary>Word, the new text without marks.</summary>
    DocxClean = 1,

    /// <summary>PDF proof sheet: deleted words struck through, new words underlined.</summary>
    PdfChanges = 2,

    /// <summary>PDF with the old and the new text next to each other.</summary>
    PdfSideBySide = 3,

    /// <summary>PDF of the new text.</summary>
    PdfClean = 4,

    /// <summary>Plain text of the new version.</summary>
    Text = 5,
}

/// <summary>An export: the document, the version the changes are counted from and the version they lead to, and the format.</summary>
public sealed record ExportRequest(Guid DocumentId, int FromVersion, int ToVersion, ExportFormat Format, bool WithRemarks = true);

/// <summary>The bytes of an export and the name the file is offered with.</summary>
public sealed record ExportResult(byte[] Bytes, string FileName);

/// <summary>
/// The exports of a document: Word with tracked changes in the author's own file (formatting untouched; the open remarks as comments of Word), clean Word, the
/// PDF proof sheet, both texts side by side, a clean PDF and plain text – the formats of the web app, made by the same engine (KommasKorrektus.Core).
/// </summary>
public static class ExportService
{
    public static string ExtensionOf(ExportFormat format) => format switch
    {
        ExportFormat.DocxTracked or ExportFormat.DocxClean => ".docx",
        ExportFormat.Text => ".txt",
        _ => ".pdf",
    };

    public static ExportResult Export(ExportRequest request)
    {
        var (document, project) = AccessGuard.EnsureDocumentReadable(request.DocumentId);
        if (!Enum.IsDefined(request.Format))
        {
            throw new BusinessException("Dieses Format gibt es nicht.");
        }

        var versions = DocumentService.Versions(document.Id);
        var from = versions.FirstOrDefault(version => version.Number == request.FromVersion) ?? throw new BusinessException("Die Ausgangsversion gibt es nicht.", nameof(ExportRequest.FromVersion));
        var to = versions.FirstOrDefault(version => version.Number == request.ToVersion) ?? throw new BusinessException("Die Zielversion gibt es nicht.", nameof(ExportRequest.ToVersion));
        if (from.Number > to.Number)
        {
            throw new BusinessException("Die Ausgangsversion muss vor der Zielversion liegen.", nameof(ExportRequest.FromVersion));
        }

        var author = SettingsService.AuthorName;
        var date = AppClock.UtcNow.UtcDateTime;
        var stem = Stem(document);
        var subtitle = string.Join(" · ", new[] { project.Customer, $"Version {from.Number} → {to.Number}", AppClock.Now.ToString("dd.MM.yyyy") }.Where(part => part.Length > 0));
        var header = new PdfHeader(document.Title, subtitle, project.Title);
        Log.Info($"Export of document {document.Id}: {request.Format}, {from.Number} -> {to.Number}");

        switch (request.Format)
        {
            case ExportFormat.DocxTracked:
            case ExportFormat.DocxClean:
                var baseDocx = DocumentService.BaseDocx(document.Id, from.Number, to.Number);
                var mode = request.Format == ExportFormat.DocxTracked ? RevisionMode.Tracked : RevisionMode.Accepted;
                var comments = request.WithRemarks && request.Format == ExportFormat.DocxTracked ? CommentsFor(document.Id, author) : null;
                var docx = DocxWriter.Write(baseDocx, from.Paragraphs, to.Paragraphs, mode, author, date, comments);
                return new ExportResult(docx, $"{stem} ({(request.Format == ExportFormat.DocxTracked ? "mit Änderungen" : "bereinigt")}).docx");

            case ExportFormat.PdfChanges:
                return new ExportResult(DocumentPdf.Render(header, DocumentDiff.Compare(from.Paragraphs, to.Paragraphs), PdfLayout.Changes), $"{stem} (Korrekturfahne).pdf");

            case ExportFormat.PdfSideBySide:
                return new ExportResult(DocumentPdf.Render(header, DocumentDiff.Compare(from.Paragraphs, to.Paragraphs), PdfLayout.SideBySide), $"{stem} (alt und neu).pdf");

            case ExportFormat.PdfClean:
                var cleanSubtitle = string.Join(" · ", new[] { project.Customer, $"Version {to.Number}", AppClock.Now.ToString("dd.MM.yyyy") }.Where(part => part.Length > 0));
                return new ExportResult(DocumentPdf.RenderClean(header with { Subtitle = cleanSubtitle }, to.Paragraphs), $"{stem} (bereinigt).pdf");

            default:
                var text = string.Join(Environment.NewLine + Environment.NewLine, to.Paragraphs.Where(paragraph => paragraph.Length > 0)).Replace(TextMetrics.LineBreak.ToString(), Environment.NewLine);
                return new ExportResult(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(text)).ToArray(), $"{stem}.txt");
        }
    }

    /// <summary>Writes an export to a file (the place the person chose).</summary>
    public static ExportResult ExportTo(ExportRequest request, string path)
    {
        var result = Export(request);
        try
        {
            File.WriteAllBytes(path, result.Bytes);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new BusinessException($"Die Datei ließ sich nicht schreiben: {exception.Message}");
        }

        return result with { FileName = Path.GetFileName(path) };
    }

    /// <summary>
    /// What the editor wrote to the author in this document, for the Word file: the open remarks written here (not those that are ticked off, not those that came with
    /// an imported file: the Word file keeps its own comments), as comments of Word on the words they are about.
    /// </summary>
    private static IReadOnlyList<DocxComment> CommentsFor(Guid documentId, string author) =>
        RemarkService.List(documentId)
            .Where(remark => !remark.IsDone && remark.Source.Length == 0)
            .Select(remark => new DocxComment(remark.Paragraph, remark.Quote.Length > 0 ? remark.Quote : null, remark.Text, remark.Author.Length > 0 ? remark.Author : author,
                remark.CreateDate.UtcDateTime))
            .ToList();

    /// <summary>The name of the files of a document: its file name without the ending, or its title (without characters a file name cannot have).</summary>
    private static string Stem(Document document)
    {
        var stem = document.FileName.Length > 0 ? Path.GetFileNameWithoutExtension(document.FileName) : document.Title;
        var invalid = Path.GetInvalidFileNameChars().Concat(['<', '>', ':', '"', '/', '\\', '|', '?', '*']).ToHashSet();
        var clean = new string(stem.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return clean.Length > 0 ? clean : "Dokument";
    }
}
