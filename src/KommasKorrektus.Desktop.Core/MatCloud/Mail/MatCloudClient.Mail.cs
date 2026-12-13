// MatCloud.Contract 1.32.0 – a copy from MatCloud, do not edit here
using System.Net.Http.Json;
using MatCloud.Contract.Mail;

namespace MatCloud.Contract;

public sealed partial class MatCloudClient
{
    /// <summary>Whether the cloud can send mail for this device, and the limits (<see cref="MailContract.Status"/>).</summary>
    public Task<MailStatus> GetMailStatusAsync(CancellationToken ct) =>
        SendAsync<MailStatus>(HttpMethod.Get, MailContract.Status, null, RequestTimeout, ct);

    /// <summary>
    /// Sends a mail through the cloud (<see cref="MailContract.Send"/>). A refusal is a <see cref="CloudException"/> with the German message: 400 a field,
    /// 413 too large, 429 the daily limit, 502 the mail server, 503 no mail in this cloud.
    /// </summary>
    public Task<MailSent> SendMailAsync(MailMessage message, CancellationToken ct) =>
        SendAsync<MailSent>(HttpMethod.Post, MailContract.Send, JsonContent.Create(message, options: CloudContract.Json), TransferTimeout, ct);
}
