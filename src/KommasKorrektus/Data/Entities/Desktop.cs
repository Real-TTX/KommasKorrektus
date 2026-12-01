namespace KommasKorrektus.Data.Entities;

/// <summary>
/// A desktop app (KommasKorrektus Desktop on a PC or Mac) signed in for an editor. It calls the device API with a bearer token; only the SHA-256 of the
/// token is kept here. The device acts as the editor who confirmed it; revoking it (or deactivating the editor) ends it at once.
/// </summary>
public class DesktopDevice : AuditedEntity
{
    /// <summary>SHA-256 (hex) of the device token; the token itself is never stored.</summary>
    public string TokenHash { get; set; } = "";

    public long UserId { get; set; }

    public User? User { get; set; }

    public string Name { get; set; } = "";

    /// <summary>"Windows" or "macOS".</summary>
    public string Platform { get; set; } = "";

    public string AppVersion { get; set; } = "";

    public DateTime LastSeenDate { get; set; }

    public string? IpAddress { get; set; }

    public DateTime? RevokedDate { get; set; }
}

/// <summary>
/// The sign-in of a desktop app in the browser: the app asks for a code, an editor who is signed in on the website confirms it (or refuses), the app polls
/// with <see cref="PollTokenHash"/> and takes its device token once. A link is valid for ten minutes.
/// </summary>
public class DesktopLink : AuditedEntity
{
    /// <summary>"ABCD-EFGH": what the person compares in the app and in the browser.</summary>
    public string Code { get; set; } = "";

    /// <summary>SHA-256 (hex) of the secret the app polls with.</summary>
    public string PollTokenHash { get; set; } = "";

    public string DeviceName { get; set; } = "";

    public string Platform { get; set; } = "";

    public string AppVersion { get; set; } = "";

    public DateTime ExpiresDate { get; set; }

    public long? ApprovedUserId { get; set; }

    public DateTime? ApprovedDate { get; set; }

    public DateTime? RefusedDate { get; set; }

    /// <summary>The device made on approval; its token goes to the app with the first poll after it (then <see cref="PendingToken"/> is cleared).</summary>
    public long? DeviceId { get; set; }

    /// <summary>The device token between the approval and the poll that takes it (protected with the key ring of the application).</summary>
    public string? PendingToken { get; set; }
}
