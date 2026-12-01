using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace KommasKorrektus.Core.Desktop;

/// <summary>
/// The contract between the web app and the desktop app (one file, used by both): the routes of the device API, its messages and the rules both sides follow.
///
/// Signing a desktop in works like MatCloud's sign-in in the browser: the app asks for a code (<see cref="LinkStart"/>), opens <see cref="ConfirmPage"/> where a
/// signed-in editor confirms it, and polls (<see cref="LinkPoll"/>) until it gets its device token. Every other call carries the token as a bearer token and acts
/// as the editor who confirmed it (staff only: an administrator or a user, never a client).
///
/// A linked project keeps its documents the same on both sides, automatically and in both directions. The **version numbers are the keys**: version n of a
/// linked document is the same on both sides. <see cref="VersionRoute"/> (PUT) writes version n: the next one (n = current + 1), the open one again (n = current, a
/// version in work changed or closed), or the same text again (nothing to do); anything else is a conflict (409 with the head of the document) and the desktop
/// moves its own text behind the versions of the website ("Konflikt …"), so that nothing is lost. A version is closed unless its origin is "Working".
/// </summary>
public static class DesktopContract
{
    public const int ProtocolVersion = 1;

    /// <summary>The header with the protocol version every answer carries.</summary>
    public const string ProtocolHeader = "X-KommasKorrektus-Desktop";

    public const string Base = "/api/desktop/v1";

    /// <summary>POST <see cref="LinkRequest"/> → <see cref="LinkStart"/> (anonymous).</summary>
    public const string LinkStartRoute = Base + "/link";

    /// <summary>POST <see cref="LinkPoll"/> → <see cref="LinkState"/> (anonymous).</summary>
    public const string LinkPollRoute = Base + "/link/poll";

    /// <summary>The page where a signed-in editor confirms a code: <c>/Account/Desktop?code=ABCD-EFGH</c>.</summary>
    public const string ConfirmPage = "/Account/Desktop";

    /// <summary>GET → <see cref="Account"/>.</summary>
    public const string AccountRoute = Base + "/account";

    /// <summary>POST: the device signs itself out (its token is revoked).</summary>
    public const string LogoutRoute = Base + "/logout";

    /// <summary>GET → <see cref="ProjectSummary"/>[] (the projects that are not archived or cancelled).</summary>
    public const string ProjectsRoute = Base + "/projects";

    /// <summary>GET → <see cref="ProjectState"/> (the project, its style sheet, the heads of its documents).</summary>
    public static string ProjectRoute(long id) => $"{ProjectsRoute}/{id}";

    /// <summary>POST <see cref="StyleEntry"/>[] → the merged style sheet (entries are added by kind and term, empty fields filled, nothing deleted).</summary>
    public static string StyleSheetRoute(long projectId) => $"{ProjectRoute(projectId)}/style";

    /// <summary>POST <see cref="DocumentCreate"/> → <see cref="DocumentHead"/> (a document made on the desktop: its first version exactly as sent).</summary>
    public static string DocumentsRoute(long projectId) => $"{ProjectRoute(projectId)}/documents";

    /// <summary>POST <see cref="TimeBlock"/>[] → <see cref="TimeResult"/> (working time of the desktop editor; a block is kept by its client id).</summary>
    public static string TimeRoute(long projectId) => $"{ProjectRoute(projectId)}/time";

    /// <summary>GET → <see cref="DocumentHead"/>; DELETE: the document was deleted on the desktop.</summary>
    public static string DocumentRoute(long id) => $"{Base}/documents/{id}";

    /// <summary>GET → <see cref="Version"/>[] with a number of at least <paramref name="from"/>.</summary>
    public static string VersionsRoute(long documentId, int from) => $"{DocumentRoute(documentId)}/versions?from={from}";

    /// <summary>PUT <see cref="VersionPut"/> → <see cref="DocumentHead"/> (200) or the head as it is (409).</summary>
    public static string VersionRoute(long documentId, int number) => $"{DocumentRoute(documentId)}/versions/{number}";

    /// <summary>GET → the Word file a version came from (version 1: the original; a file of the customer), or 404.</summary>
    public static string FileRoute(long documentId, int number) => $"{VersionRoute(documentId, number)}/file";

    /// <summary>GET → <see cref="Comment"/>[]; POST <see cref="CommentPut"/> → <see cref="Comment"/> (kept by its client id).</summary>
    public static string CommentsRoute(long documentId) => $"{DocumentRoute(documentId)}/comments";

    /// <summary>PUT <see cref="CommentPut"/> (text and ticked off) → <see cref="Comment"/>; DELETE.</summary>
    public static string CommentRoute(long documentId, long commentId) => $"{CommentsRoute(documentId)}/{commentId}";

    /// <summary>The origins of a version, as both sides name them.</summary>
    public static class Origins
    {
        public const string Import = "Import";
        public const string Manual = "Manual";
        public const string Working = "Working";
        public const string Restore = "Restore";
        public const string Upload = "Upload";

        public static readonly IReadOnlyList<string> All = [Import, Manual, Working, Restore, Upload];
    }

    /// <summary>The JSON of every message: camelCase.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The fingerprint of a text both sides compare (SHA-256 hex of the paragraphs joined by a line feed).</summary>
    public static string HashOf(IEnumerable<string> paragraphs) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', paragraphs)))).ToLowerInvariant();

    /// <summary>The largest file a message carries (bytes, before base64).</summary>
    public const long MaxFileBytes = 60L * 1024 * 1024;

    // ---- Messages -----------------------------------------------------------------------------------------------------

    public sealed record LinkRequest(string DeviceName, string Platform, string AppVersion);

    public sealed record LinkStart(string Code, string VerificationUrl, string PollToken, int ExpiresInSeconds, int IntervalSeconds);

    public sealed record LinkPoll(string PollToken);

    /// <summary><see cref="State"/>: "pending", "approved" (with the token, once), "refused" or "expired".</summary>
    public sealed record LinkState(string State, string? Token = null, Account? Account = null);

    public sealed record Account(string Email, string DisplayName, string Role, long DeviceId, string DeviceName);

    public sealed record ProjectSummary(long Id, string Number, string Title, string Customer, string Status, DateOnly? DueDate);

    public sealed record ProjectState(ProjectSummary Project, IReadOnlyList<StyleEntry> StyleSheet, IReadOnlyList<DocumentHead> Documents);

    /// <summary>An entry of a style sheet; <see cref="Category"/> is a name of the web app's StyleCategory (Character, Place, Spelling, Term, Rule, Other).</summary>
    public sealed record StyleEntry(string Category, string Term, string? Decision, string? Note);

    /// <summary>Where a document stands: its newest version, the fingerprint of its text and whether it is closed.</summary>
    public sealed record DocumentHead(long Id, string Title, string FileName, string Kind, int CurrentVersion, string CurrentHash, bool CurrentClosed, DateTime Updated);

    /// <summary>
    /// A document made on the desktop: its first version as it is there (<see cref="FileBase64"/>: the Word file it came from). <see cref="ClientId"/>, the id it has on the
    /// desktop, keeps it one: sent again (the answer got lost), the document that is there answers.
    /// </summary>
    public sealed record DocumentCreate(string Title, string FileName, string Kind, IReadOnlyList<string> Paragraphs, string? FileBase64, Guid? ClientId = null);

    public sealed record Version(int Number, string Origin, string? Label, string? Comment, IReadOnlyList<string> Paragraphs, bool IsClosed, bool HasFile, DateTime Created);

    /// <summary>Writes a version; <see cref="FileBase64"/> with <see cref="FileName"/>: the Word file of a customer's version (a new round).</summary>
    public sealed record VersionPut(string Origin, string? Label, string? Comment, IReadOnlyList<string> Paragraphs, bool IsClosed, string? FileName = null, string? FileBase64 = null);

    /// <summary>A remark: <see cref="ClientId"/> when the desktop made it; <see cref="IsStaff"/> false for one of a customer (portal, share link).</summary>
    public sealed record Comment(long Id, Guid? ClientId, int Version, int Paragraph, string? Quote, string Text, string Author, bool IsResolved, bool IsStaff, DateTime Written, DateTime Updated);

    public sealed record CommentPut(Guid ClientId, int Version, int Paragraph, string? Quote, string Text, bool IsResolved);

    /// <summary>A block of working time of the desktop editor (its client id keeps it: a block that grew is sent again and replaces the one there).</summary>
    public sealed record TimeBlock(Guid ClientId, long? DocumentId, DateTime Start, DateTime End, int Seconds, int Keystrokes, int WordsAdded, int WordsChanged, int WordsRemoved);

    /// <summary>How many blocks were taken; blocks that are already on an invoice stay as they were.</summary>
    public sealed record TimeResult(int Saved, int Billed);

    /// <summary>The body of every error (4xx), in German for the person; <see cref="Field"/> names the wrong value.</summary>
    public sealed record Error(string Message, string? Field = null);
}
