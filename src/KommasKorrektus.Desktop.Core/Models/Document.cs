namespace KommasKorrektus.Desktop.Core.Models;

/// <summary>What a document came from (the same as the web app's <c>DocumentKind</c>).</summary>
public enum DocumentKind
{
    Docx = 0,
    Pdf = 1,
    Text = 2,
}

/// <summary>How a version came about (the same as the web app's <c>VersionOrigin</c>).</summary>
public enum VersionOrigin
{
    /// <summary>Version 1: the text as the author delivered it.</summary>
    Import = 0,

    /// <summary>A pass that the editor closed on purpose ("Durchgang abschließen"): the next change begins a new version.</summary>
    Manual = 1,

    /// <summary>The version being worked on: every save updates it until the pass is closed.</summary>
    Working = 2,

    /// <summary>An older version that was put back.</summary>
    Restore = 3,

    /// <summary>A file the customer sent back: the next round of the ping pong between editor and customer. Its text is the version, the file is kept with it.</summary>
    Upload = 4,
}

/// <summary>
/// A text of a project: a manuscript, a chapter, a blurb. Its states are <see cref="DocumentVersion"/>s; the file it came from is kept (<see cref="OriginalFileId"/>)
/// so that the Word export writes the changes into the author's own file.
/// </summary>
public sealed record Document : KkEntity
{
    public string Title { get; init; } = "";

    /// <summary>The name of the file it was imported from ("" for a text written here).</summary>
    public string FileName { get; init; } = "";

    public DocumentKind Kind { get; init; } = DocumentKind.Text;

    /// <summary>The imported file as it came (<see cref="StoredFile"/>): the base of an export with tracked changes.</summary>
    public Guid? OriginalFileId { get; init; }

    /// <summary>The number of the newest version.</summary>
    public int CurrentVersion { get; init; }

    /// <summary>The words and characters of the newest version (for the lists).</summary>
    public int Words { get; init; }

    public int Characters { get; init; }

    public string Notes { get; init; } = "";

    /// <summary>What the import could not carry over (a PDF loses its layout).</summary>
    public string ImportNotes { get; init; } = "";

    /// <summary>The document on the website this one is kept the same with (the project is linked); null: not (yet) there.</summary>
    public long? WebDocumentId { get; init; }

    /// <summary>The last version both sides had the same: its number, the fingerprint of its text (DesktopContract.HashOf) and whether it was closed.</summary>
    public int WebSyncedVersion { get; init; }

    public string WebSyncedHash { get; init; } = "";

    public bool WebSyncedClosed { get; init; }

    /// <summary>Remarks of the website that were deleted here and still have to be deleted there.</summary>
    public IReadOnlyList<long> WebDeletedRemarks { get; init; } = [];

    public bool IsWebLinked => WebDocumentId is not null;
}

/// <summary>
/// One state of the text of a document: its paragraphs (a line break inside a paragraph is U+2028). Nothing is ever overwritten except the version still being
/// worked on (<see cref="IsClosed"/> false): a closed pass is never touched, "everything is versioned".
/// </summary>
public sealed record DocumentVersion : KkEntity
{
    public Guid DocumentId { get; init; }

    public int Number { get; init; }

    public string Label { get; init; } = "";

    public VersionOrigin Origin { get; init; } = VersionOrigin.Working;

    public IReadOnlyList<string> Paragraphs { get; init; } = [];

    /// <summary>The pass is closed: the next change makes the next version.</summary>
    public bool IsClosed { get; init; }

    public int Words { get; init; }

    public int Characters { get; init; }

    /// <summary>Compared with the version before: words that came in, went away, were replaced.</summary>
    public int WordsAdded { get; init; }

    public int WordsRemoved { get; init; }

    public int WordsChanged { get; init; }

    public string Comment { get; init; } = "";

    /// <summary>The file a customer's version came from (<see cref="VersionOrigin.Upload"/>): the base of the formatting from this version on.</summary>
    public Guid? SourceFileId { get; init; }
}

/// <summary>A remark of the editor on a paragraph of a document (or one imported from the comments of a Word file or the notes of a PDF).</summary>
public sealed record Remark : KkEntity
{
    public Guid DocumentId { get; init; }

    /// <summary>The version the remark was written on.</summary>
    public int Version { get; init; }

    public int Paragraph { get; init; }

    /// <summary>The words the remark is about, so that it can be found again when the paragraph has moved, and so that a Word comment sits on them.</summary>
    public string Quote { get; init; } = "";

    public string Text { get; init; } = "";

    public string Author { get; init; } = "";

    public bool IsDone { get; init; }

    /// <summary>Where it came from when it was not written here: "docx" or "pdf".</summary>
    public string Source { get; init; } = "";

    /// <summary>When it was written, as the file says (an imported remark).</summary>
    public DateTimeOffset? Written { get; init; }

    /// <summary>The remark on the website (a linked document); null: not there yet.</summary>
    public long? WebCommentId { get; init; }

    /// <summary>When the website changed the remark last, as it said at the last sync.</summary>
    public DateTimeOffset? WebUpdated { get; init; }

    /// <summary>The change of this remark the website has (<see cref="KkEntity.UpdateDate"/> at the last sync): a later change goes there.</summary>
    public DateTimeOffset? WebSyncedAt { get; init; }
}

/// <summary>
/// A block of working time in the editor of a document: from the first keystroke until a pause longer than five minutes, the seconds with activity, the keys and
/// the words added, changed and removed. A block of a project linked with the website goes there as working time (the web app's invoices bill it).
/// </summary>
public sealed record TimeBlock : KkEntity
{
    public Guid DocumentId { get; init; }

    public DateTimeOffset Start { get; init; }

    public DateTimeOffset End { get; init; }

    public int Seconds { get; init; }

    public int Keystrokes { get; init; }

    public int WordsAdded { get; init; }

    public int WordsChanged { get; init; }

    public int WordsRemoved { get; init; }

    /// <summary>The seconds the website has of this block (a block that grew goes there again).</summary>
    public int WebSeconds { get; init; }
}

/// <summary>
/// A file kept with a document (the author's original, a file the customer sent back). Its bytes are in <see cref="FilePart"/>s of at most 1 MB, so that each
/// part fits into one item of the cloud.
/// </summary>
public sealed record StoredFile : KkEntity
{
    public Guid DocumentId { get; init; }

    public string FileName { get; init; } = "";

    public long Size { get; init; }

    /// <summary>SHA-256 of the bytes (hex): the parts are put together only when it matches.</summary>
    public string Sha256 { get; init; } = "";

    public int PartCount { get; init; }
}

/// <summary>A piece of the bytes of a <see cref="StoredFile"/> (base64).</summary>
public sealed record FilePart : KkEntity
{
    public Guid FileId { get; init; }

    public int Index { get; init; }

    public string Data { get; init; } = "";
}

/// <summary>What the form of a document sends to the business layer.</summary>
public sealed record DocumentInput(string Title, string Notes);
