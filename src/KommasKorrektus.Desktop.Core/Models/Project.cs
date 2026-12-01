namespace KommasKorrektus.Desktop.Core.Models;

/// <summary>The life of a project on the desk of the editor (the web app knows more: enquiry, offer, invoice – that is the business side).</summary>
public enum ProjectStatus
{
    Open = 0,
    InProgress = 1,
    Review = 2,
    Done = 3,
    Archived = 4,
}

/// <summary>What an entry of the style sheet is about (the same categories as the web app's <c>StyleCategory</c>).</summary>
public enum StyleCategory
{
    Character = 0,
    Place = 1,
    Spelling = 2,
    Term = 3,
    Rule = 4,
    Other = 5,
}

/// <summary>
/// An entry of the style sheet (Stilblatt) of a project: how a name, a word or a rule is handled, so that the whole manuscript stays consistent.
/// Names of characters and places are what the check compares the words of the text with.
/// </summary>
public sealed record StyleEntry
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public StyleCategory Category { get; init; } = StyleCategory.Spelling;

    /// <summary>The name, the word or the rule as it is to be written.</summary>
    public string Term { get; init; } = "";

    /// <summary>What was decided (e.g. "immer mit Bindestrich", "nicht: Mayer").</summary>
    public string Decision { get; init; } = "";

    public string Note { get; init; } = "";

    public bool IsName => Category is StyleCategory.Character or StyleCategory.Place;
}

/// <summary>
/// A job of the editor: a manuscript (or several texts) of one customer, with its documents, the style sheet and notes. The customer, the price and the
/// invoice belong to the web app (KommasKorrektus on the server); here a project only names the customer.
/// </summary>
public sealed record Project : KkEntity
{
    public string Title { get; init; } = "";

    /// <summary>The author, the publisher or whoever the work is for (free text).</summary>
    public string Customer { get; init; } = "";

    public ProjectStatus Status { get; init; } = ProjectStatus.Open;

    public DateOnly? Deadline { get; init; }

    public string Description { get; init; } = "";

    /// <summary>The characters of a standard page (Normseite) in this project; 1800 when the customer does not say otherwise.</summary>
    public int NormPageCharacters { get; init; } = 1800;

    public IReadOnlyList<StyleEntry> StyleSheet { get; init; } = [];

    public string Notes { get; init; } = "";

    /// <summary>The project on the website this one is linked with (its documents, remarks, style sheet and working time are kept the same); null: not linked.</summary>
    public long? WebProjectId { get; init; }

    /// <summary>"P-2026-004 · Der Leuchtturm (Anna Berger)": how the linked project is called there (for the form while the website is not reachable).</summary>
    public string WebProjectName { get; init; } = "";

    /// <summary>Documents of the website that were deleted here and still have to be deleted there.</summary>
    public IReadOnlyList<long> WebDeletedDocuments { get; init; } = [];

    /// <summary>
    /// The installation that keeps this project the same with the website (<see cref="AppSettings.InstallId"/>, the one that linked it). One device does it: the
    /// others get everything through MatCloud, and two computers can never make the same document twice there.
    /// </summary>
    public Guid? WebSyncDevice { get; init; }

    /// <summary>The name of that computer (for the form of the project on the others).</summary>
    public string WebSyncDeviceName { get; init; } = "";

    /// <summary>The project on the website the links of the documents and remarks belong to; kept when the link ends, so that linking it again goes on where it stopped.</summary>
    public long? WebLinkedProjectId { get; init; }

    public bool IsArchived => Status == ProjectStatus.Archived;

    public bool IsWebLinked => WebProjectId is not null;
}

/// <summary>What the form of a project sends to the business layer.</summary>
public sealed record ProjectInput(string Title, string Customer, ProjectStatus Status, DateOnly? Deadline, string Description, int NormPageCharacters, string Notes);

/// <summary>The numbers of a project for the list.</summary>
public sealed record ProjectSummary(int Documents, int Words, int OpenRemarks, DateTimeOffset LastWork);
