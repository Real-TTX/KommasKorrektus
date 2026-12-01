using KommasKorrektus.Core.Documents;
using KommasKorrektus.Desktop.Core.Models;

namespace KommasKorrektus.Desktop.Core.Business;

/// <summary>
/// Reads a file into paragraphs, the same way as the web app (its DocumentService.ReadFile): a Word file (by its content, whatever its ending), a PDF (the
/// paragraphs are guessed), a text file (UTF-8, else Windows-1252). The comments of a Word file and the notes of a PDF come along when they are wanted;
/// reading them never fails an import (a note says so instead).
/// </summary>
public static class DocumentReader
{
    /// <summary>The kind, the paragraphs, the remarks in the file, and what the reading had to guess (German sentences for the person).</summary>
    public sealed record Result(DocumentKind Kind, IReadOnlyList<string> Paragraphs, IReadOnlyList<string> Notes, IReadOnlyList<ImportedComment> Remarks);

    public static DocumentKind DetectKind(string fileName, byte[] bytes)
    {
        if (bytes.Length >= 4 && bytes[0] == 0x50 && bytes[1] == 0x4B)
        {
            return DocumentKind.Docx;
        }

        if (bytes.Length >= 4 && bytes[0] == 0x25 && bytes[1] == 0x50 && bytes[2] == 0x44 && bytes[3] == 0x46)
        {
            return DocumentKind.Pdf;
        }

        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        return extension is ".txt" or ".md" or ".text"
            ? DocumentKind.Text
            : throw new BusinessException("Dieses Dateiformat kann KommasKorrektus nicht lesen. Bitte wähle eine Word-Datei (.docx), ein PDF oder eine Textdatei (.txt).");
    }

    public static Result Read(string fileName, byte[] bytes, bool withRemarks = true)
    {
        if (bytes.Length == 0)
        {
            throw new BusinessException("Die Datei ist leer.");
        }

        if (bytes.LongLength > FileService.MaxFileBytes)
        {
            throw new BusinessException($"Die Datei ist zu groß (höchstens {FileService.MaxFileBytes / 1024 / 1024} MB).");
        }

        var kind = DetectKind(fileName, bytes);
        IReadOnlyList<string> paragraphs;
        IReadOnlyList<ImportedComment> remarks = [];
        var notes = new List<string>();
        try
        {
            switch (kind)
            {
                case DocumentKind.Docx:
                    paragraphs = DocxReader.ReadParagraphs(bytes);
                    remarks = withRemarks ? ReadWordComments(bytes, notes) : [];
                    if (!Path.GetExtension(fileName).Equals(".docx", StringComparison.OrdinalIgnoreCase))
                    {
                        notes.Add("Die Datei ist ein Word-Dokument, hat aber eine andere Endung.");
                    }

                    break;
                case DocumentKind.Pdf:
                    var pdf = PdfTextReader.Read(bytes);
                    paragraphs = pdf.Paragraphs;
                    remarks = withRemarks ? pdf.Comments : [];
                    notes.AddRange(pdf.Notes);
                    break;
                default:
                    paragraphs = PlainTextReader.Read(DecodeText(bytes)).Paragraphs;
                    break;
            }
        }
        catch (Exception exception) when (exception is InvalidDataException or DocumentFormat.OpenXml.Packaging.OpenXmlPackageException or IOException
                                              or InvalidOperationException or UglyToad.PdfPig.Core.PdfDocumentFormatException)
        {
            throw new BusinessException("Die Datei lässt sich nicht lesen. Ist sie beschädigt oder mit einem Kennwort geschützt?");
        }

        if (paragraphs.Count == 0 || paragraphs.All(string.IsNullOrWhiteSpace))
        {
            throw new BusinessException(notes.FirstOrDefault(note => note.Contains("keinen Text", StringComparison.Ordinal)) ?? "In der Datei steht kein Text.");
        }

        if (remarks.Count > 0)
        {
            notes.Add(remarks.Count == 1 ? "Ein Kommentar aus der Datei wurde übernommen." : $"{remarks.Count} Kommentare aus der Datei wurden übernommen.");
        }

        return new Result(kind, paragraphs, notes, remarks);
    }

    /// <summary>The comments of a Word file. They are a bonus: a file whose comments cannot be read is imported without them.</summary>
    private static IReadOnlyList<ImportedComment> ReadWordComments(byte[] bytes, List<string> notes)
    {
        try
        {
            return DocxComments.Read(bytes);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            notes.Add("Die Kommentare der Word-Datei ließen sich nicht lesen.");
            return [];
        }
    }

    /// <summary>UTF-8 with or without a mark; a file that is not valid UTF-8 is taken as Windows-1252 (an old text file from a German word processor).</summary>
    private static string DecodeText(byte[] bytes)
    {
        try
        {
            return new System.Text.UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes).TrimStart((char)0xfeff);
        }
        catch (System.Text.DecoderFallbackException)
        {
            System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
            return System.Text.Encoding.GetEncoding(1252).GetString(bytes);
        }
    }
}
