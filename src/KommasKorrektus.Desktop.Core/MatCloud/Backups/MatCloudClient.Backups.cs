// MatCloud.Contract 1.32.0 – a copy from MatCloud, do not edit here
using System.Net.Http.Headers;
using MatCloud.Contract.Backups;

namespace MatCloud.Contract;

public sealed partial class MatCloudClient
{
    /// <summary>A backup may take its time: two gigabytes over a slow upload.</summary>
    public static readonly TimeSpan BackupTimeout = TimeSpan.FromHours(2);

    /// <summary>The backups of this app in the account, of every device, the newest first (<see cref="BackupContract.List"/>).</summary>
    public Task<BackupList> ListBackupsAsync(CancellationToken ct) =>
        SendAsync<BackupList>(HttpMethod.Get, BackupContract.List, null, RequestTimeout, ct);

    /// <summary>
    /// Uploads a backup (<see cref="BackupContract.Upload"/>): the bytes of <paramref name="content"/> from its position on (read, never closed). A refusal
    /// is a <see cref="CloudException"/> with the German message: 400 the name, 413 too large, 507 the space of the account is full.
    /// </summary>
    public Task<BackupInfo> UploadBackupAsync(string name, Stream content, CancellationToken ct, int? keep = null, bool encrypted = false)
    {
        var body = new StreamContent(new KeepOpenStream(content), 81920);
        body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        if (content.CanSeek)
        {
            body.Headers.ContentLength = content.Length - content.Position;
        }

        return SendAsync<BackupInfo>(HttpMethod.Put, BackupContract.Upload(name, keep, encrypted), body, BackupTimeout, ct);
    }

    /// <summary>Writes the bytes of a backup into <paramref name="destination"/> (nothing is held in memory). 404 is a <see cref="CloudException"/>.</summary>
    public async Task DownloadBackupAsync(string id, Stream destination, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(BackupTimeout);
        using var response = await _http.GetAsync(BackupContract.Item(id).TrimStart('/'), HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        await ThrowIfFailedAsync(response, timeout.Token);
        await using var body = await response.Content.ReadAsStreamAsync(timeout.Token);
        await body.CopyToAsync(destination, timeout.Token);
    }

    /// <summary>Removes a backup (<see cref="BackupContract.Item"/>, 204).</summary>
    public Task DeleteBackupAsync(string id, CancellationToken ct) =>
        SendAsync<object>(HttpMethod.Delete, BackupContract.Item(id), null, RequestTimeout, ct, expectBody: false);
}
