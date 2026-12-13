// MatCloud.Contract 1.32.0 – a copy from MatCloud, do not edit here
namespace MatCloud.Contract.Backups;

/// <summary>
/// Backups to MatCloud (contract 1.29.0): every signed-in device of every app may keep backups of its data in its account – a library of MatBill on a
/// NAS, the settings of an app – without a module and without code per app in MatCloud. The cloud stores the bytes as it gets them (an app may encrypt
/// them first; the cloud never sees that password), keeps the last <see cref="DefaultKeep"/> per app and device and a space per account
/// (<c>MATCLOUD_BACKUP_QUOTA_GB</c>). The account sees them under Apps und Daten › the app › Sicherungen. See docs/CONTRACT.md "Backups".
/// </summary>
public static class BackupContract
{
    /// <summary>GET: the backups of the device's app in the account, of every device (<see cref="BackupList"/>), the newest first.</summary>
    public const string List = "/api/v1/backups";

    /// <summary>
    /// PUT with the bytes (<c>application/octet-stream</c>, up to <see cref="MaxBackupBytes"/>) → 201 <see cref="BackupInfo"/>. <paramref name="name"/> is
    /// the file name the app gives it (<c>MatBill-Nordlicht-2026-12-12.zip</c>); <paramref name="keep"/> how many of this app and device stay (1 to
    /// <see cref="DefaultKeep"/>, null: <see cref="DefaultKeep"/>; the oldest go after the upload); <paramref name="encrypted"/> marks it as encrypted
    /// by the app. 400 (<c>field</c> = <c>name</c>) a bad name, 413 too large, 507 the space of the account is full.
    /// </summary>
    public static string Upload(string name, int? keep = null, bool encrypted = false)
        => $"{List}/{Uri.EscapeDataString(name)}?keep={keep ?? DefaultKeep}&encrypted={(encrypted ? "true" : "false")}";

    /// <summary>GET: the bytes of one backup (404 unknown, or of another app or account). DELETE: removes it (204).</summary>
    public static string Item(string id) => $"{List}/{Uri.EscapeDataString(id)}";

    /// <summary>Backups kept per app and device when the app asks for nothing else.</summary>
    public const int DefaultKeep = 10;

    /// <summary>The largest backup in bytes (one request, streamed).</summary>
    public const long MaxBackupBytes = 2L * 1024 * 1024 * 1024;

    /// <summary>The longest name (characters).</summary>
    public const int MaxNameLength = 150;
}

/// <summary>
/// One backup: <see cref="Id"/> to download or delete it, the name the app gave it, its size, when it came, the device that made it
/// (<see cref="OwnDevice"/>: the asking device), whether the app encrypted it and the SHA-256 of its bytes (lower-case hex) to check a download.
/// </summary>
public sealed record BackupInfo(string Id, string Name, long Size, DateTimeOffset CreatedAt, string DeviceName, bool Encrypted, string Sha256, bool OwnDevice = false);

/// <summary>The backups of an app in the account, the newest first, and the space of the account: <see cref="UsedBytes"/> by every app, <see cref="QuotaBytes"/> null = none.</summary>
public sealed record BackupList(IReadOnlyList<BackupInfo> Items, long UsedBytes, long? QuotaBytes, int Keep);
