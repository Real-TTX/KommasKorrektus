// MatCloud.Contract 1.32.0 – a copy from MatCloud, do not edit here
namespace MatCloud.Contract.Mail;

/// <summary>
/// Mail through MatCloud (contract 1.23.0): every signed-in device of every app may send a mail in the name of its account – an invoice of MatBill, a
/// document of MatPaper – without SMTP settings of its own. It is a service of the platform, not of a module: no app needs code in MatCloud for it.
/// The cloud sends it from its own sender address with the app's <see cref="MailMessage.SenderName"/>, answers go to <see cref="MailMessage.ReplyTo"/>.
/// The account sees what it sent (never the text); see docs/CONTRACT.md "Mail".
/// </summary>
public static class MailContract
{
    /// <summary>GET: whether the cloud can send and the limits (<see cref="MailStatus"/>). An app asks before it offers "über MatCloud".</summary>
    public const string Status = "/api/v1/mail";

    /// <summary>
    /// POST: <see cref="MailMessage"/> → <see cref="MailSent"/>. 400 (<c>field</c>) a wrong field, 413 too large, 429 the daily limit of the account is
    /// reached, 503 the cloud has no way to send, 502 the mail server refused it (its words in the message).
    /// </summary>
    public const string Send = "/api/v1/mail/send";

    /// <summary>Recipients of one mail (to, cc and bcc together).</summary>
    public const int MaxRecipients = 50;

    /// <summary>The longest mail in bytes: the texts and the attachments (decoded) together.</summary>
    public const int MaxMessageBytes = 20 * 1024 * 1024;

    /// <summary>The longest subject (characters).</summary>
    public const int MaxSubjectLength = 300;

    /// <summary>The longest sender name (characters).</summary>
    public const int MaxSenderNameLength = 100;

    /// <summary>Attachments of one mail.</summary>
    public const int MaxAttachments = 20;
}

/// <summary>
/// What the cloud offers this account for mail: <see cref="Available"/> false when it has no mail server or an administrator stopped the account
/// (then the app does not offer it; <see cref="Note"/> says why, in German). <see cref="MaxRecipients"/> per mail (the administrator may set fewer than
/// <see cref="MailContract.MaxRecipients"/>). <see cref="DailyLimit"/> mails of the account in 24 hours (rolling), <see cref="SentToday"/> of them sent;
/// <see cref="MonthlyLimit"/> mails in 30 days (null: none), <see cref="SentMonth"/> of them sent.
/// </summary>
public sealed record MailStatus(bool Available, string? SenderAddress, int MaxRecipients, int MaxMessageBytes, int DailyLimit, int SentToday,
    int? MonthlyLimit = null, int SentMonth = 0, string? Note = null);

/// <summary>
/// A mail to send. <see cref="To"/> needs one address at least; <see cref="Text"/> is the plain text (always), <see cref="Html"/> optional. The mail is
/// from the cloud's sender address with <see cref="SenderName"/> (the company: "Muster GmbH"; null: the name of the account), answers go to
/// <see cref="ReplyTo"/> (the company's address; null: none).
/// </summary>
public sealed record MailMessage
{
    public IReadOnlyList<string> To { get; init; } = [];

    public IReadOnlyList<string>? Cc { get; init; }

    public IReadOnlyList<string>? Bcc { get; init; }

    public string Subject { get; init; } = string.Empty;

    public string Text { get; init; } = string.Empty;

    public string? Html { get; init; }

    public string? SenderName { get; init; }

    public string? ReplyTo { get; init; }

    public IReadOnlyList<MailAttachment>? Attachments { get; init; }
}

/// <summary>An attachment: its file name, its type (<c>application/pdf</c>) and its bytes (base64 in the JSON).</summary>
public sealed record MailAttachment(string FileName, string ContentType, byte[] Content);

/// <summary>The mail went out: its id in the sent mails of the account and when.</summary>
public sealed record MailSent(long Id, DateTimeOffset SentAt);
