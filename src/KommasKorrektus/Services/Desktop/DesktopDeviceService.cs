using System.Security.Cryptography;
using System.Text;
using KommasKorrektus.Configuration;
using KommasKorrektus.Core.Desktop;
using KommasKorrektus.Data;
using KommasKorrektus.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace KommasKorrektus.Services.Desktop;

/// <summary>A rule of the device API was not met: the message is German and meant for the person; <see cref="Status"/> is the HTTP status of the answer.</summary>
public sealed class DesktopApiException(string message, int status = StatusCodes.Status400BadRequest, string? field = null) : Exception(message)
{
    public int Status { get; } = status;

    public string? Field { get; } = field;
}

/// <summary>
/// The desktop apps of the editors: the sign-in in the browser (a code the app shows, confirmed on <see cref="DesktopContract.ConfirmPage"/> by a signed-in
/// editor), the token check of every call of the device API, the list of an editor's devices and signing one out. Only staff (administrators and users) may
/// connect a desktop app; a client never. Only the SHA-256 of a token is stored.
/// </summary>
public sealed class DesktopDeviceService(KkDbContext db, ICurrentUser current, SecretProtector secrets, TimeProvider clock, ActivityLogger log)
{
    public static readonly TimeSpan LinkLifetime = TimeSpan.FromMinutes(10);

    public const int PollIntervalSeconds = 2;

    private const string CodeAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    /// <summary>A desktop app asks to be signed in: a code to show, the page to open, the secret to poll with.</summary>
    public async Task<DesktopContract.LinkStart> StartAsync(DesktopContract.LinkRequest request, Func<string, string> absoluteUrl, CancellationToken ct = default)
    {
        var name = (request.DeviceName ?? "").Trim();
        if (name.Length is 0 or > 100)
        {
            throw new DesktopApiException("Bitte gib dem Gerät einen Namen (höchstens 100 Zeichen).", field: "deviceName");
        }

        var now = clock.GetUtcNow().UtcDateTime;
        await db.DesktopLink.Where(l => l.ExpiresDate < now.AddDays(-1)).ExecuteDeleteAsync(ct);
        var pollToken = NewSecret();
        var link = new DesktopLink
        {
            Code = await NewCodeAsync(ct),
            PollTokenHash = HashOf(pollToken),
            DeviceName = name,
            Platform = Short(request.Platform, 40),
            AppVersion = Short(request.AppVersion, 60),
            ExpiresDate = now + LinkLifetime,
        };
        db.DesktopLink.Add(link);
        await db.SaveChangesAsync(ct);
        return new DesktopContract.LinkStart(link.Code, absoluteUrl($"{DesktopContract.ConfirmPage}?code={Uri.EscapeDataString(link.Code)}"), pollToken,
            (int)LinkLifetime.TotalSeconds, PollIntervalSeconds);
    }

    /// <summary>A code that waits for its confirmation (null: unknown, expired, already answered).</summary>
    public async Task<DesktopLink?> FindPendingAsync(string? code, CancellationToken ct = default)
    {
        var clean = (code ?? "").Trim().ToUpperInvariant();
        if (clean.Length == 0)
        {
            return null;
        }

        var now = clock.GetUtcNow().UtcDateTime;
        return await db.DesktopLink.AsNoTracking()
            .FirstOrDefaultAsync(l => l.Code == clean && l.ExpiresDate > now && l.ApprovedDate == null && l.RefusedDate == null, ct);
    }

    /// <summary>The signed-in editor confirms a code: the device is made (it acts as this editor) and its token waits for the app's next poll.</summary>
    public async Task<DesktopDevice> ApproveAsync(string code, CancellationToken ct = default)
    {
        var user = await RequireStaffAsync(ct);
        var link = await TrackedPendingAsync(code, ct);
        var token = NewSecret();
        var now = clock.GetUtcNow().UtcDateTime;
        var device = new DesktopDevice
        {
            TokenHash = HashOf(token),
            UserId = user.Id,
            Name = link.DeviceName,
            Platform = link.Platform,
            AppVersion = link.AppVersion,
            LastSeenDate = now,
        };
        db.DesktopDevice.Add(device);
        await db.SaveChangesAsync(ct);
        link.ApprovedUserId = user.Id;
        link.ApprovedDate = now;
        link.DeviceId = device.Id;
        link.PendingToken = secrets.Protect(token);
        await db.SaveChangesAsync(ct);
        await log.LogAsync("Desktop-App verbunden", "DesktopDevice", device.Id, device.Name);
        return device;
    }

    public async Task RefuseAsync(string code, CancellationToken ct = default)
    {
        await RequireStaffAsync(ct);
        var link = await TrackedPendingAsync(code, ct);
        link.RefusedDate = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>The app polls: pending, refused, expired, or approved with the token (once: the next poll says expired).</summary>
    public async Task<DesktopContract.LinkState> PollAsync(string? pollToken, CancellationToken ct = default)
    {
        var hash = HashOf(pollToken ?? "");
        var link = await db.DesktopLink.FirstOrDefaultAsync(l => l.PollTokenHash == hash, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        if (link is null)
        {
            return new DesktopContract.LinkState("expired");
        }

        if (link.RefusedDate is not null)
        {
            return new DesktopContract.LinkState("refused");
        }

        if (link.ApprovedDate is not null && link.PendingToken is { Length: > 0 } pending && link.DeviceId is { } deviceId)
        {
            var token = secrets.Unprotect(pending);
            link.PendingToken = null;
            await db.SaveChangesAsync(ct);
            var device = await db.DesktopDevice.AsNoTracking().Include(d => d.User).FirstAsync(d => d.Id == deviceId, ct);
            return token.Length == 0 ? new DesktopContract.LinkState("expired") : new DesktopContract.LinkState("approved", token, AccountOf(device, device.User!));
        }

        return link.ApprovedDate is null && link.ExpiresDate > now ? new DesktopContract.LinkState("pending") : new DesktopContract.LinkState("expired");
    }

    /// <summary>The device of a bearer token and its editor (null: unknown, revoked, the editor inactive or no longer staff). Notes when it was last seen.</summary>
    public async Task<(DesktopDevice Device, User User)?> AuthenticateAsync(string? token, string? ipAddress, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return null;
        }

        var hash = HashOf(token);
        var device = await db.DesktopDevice.Include(d => d.User).FirstOrDefaultAsync(d => d.TokenHash == hash && d.RevokedDate == null, ct);
        if (device?.User is not { IsActive: true, Role: UserRole.Admin or UserRole.User } user)
        {
            return null;
        }

        var now = clock.GetUtcNow().UtcDateTime;
        if (now - device.LastSeenDate > TimeSpan.FromMinutes(1))
        {
            device.LastSeenDate = now;
            device.IpAddress = ipAddress;
            await db.SaveChangesAsync(ct);
        }

        return (device, user);
    }

    public static DesktopContract.Account AccountOf(DesktopDevice device, User user) =>
        new(user.Email, user.DisplayName, user.Role.ToString(), device.Id, device.Name);

    /// <summary>The desktop apps of the signed-in editor, newest first.</summary>
    public async Task<List<DesktopDevice>> ListMineAsync(CancellationToken ct = default)
    {
        var user = await RequireStaffAsync(ct);
        return await db.DesktopDevice.AsNoTracking().Where(d => d.UserId == user.Id && d.RevokedDate == null).OrderByDescending(d => d.LastSeenDate).ToListAsync(ct);
    }

    /// <summary>Signs a desktop app of the signed-in editor out: its token stops working at once (its data on the computer stays there).</summary>
    public async Task<bool> RevokeAsync(long deviceId, CancellationToken ct = default)
    {
        var user = await RequireStaffAsync(ct);
        var device = await db.DesktopDevice.FirstOrDefaultAsync(d => d.Id == deviceId && d.UserId == user.Id && d.RevokedDate == null, ct);
        if (device is null)
        {
            return false;
        }

        device.RevokedDate = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        await log.LogAsync("Desktop-App getrennt", "DesktopDevice", device.Id, device.Name);
        return true;
    }

    /// <summary>The app signs itself out (Einstellungen › Website › Abmelden).</summary>
    public async Task LogoutAsync(long deviceId, CancellationToken ct = default)
    {
        var device = await db.DesktopDevice.FirstOrDefaultAsync(d => d.Id == deviceId, ct);
        if (device is not null && device.RevokedDate is null)
        {
            device.RevokedDate = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
        }
    }

    public static string HashOf(string secret) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret))).ToLowerInvariant();

    private async Task<User> RequireStaffAsync(CancellationToken ct)
    {
        var user = current.UserId is { } id ? await db.User.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id && u.IsActive, ct) : null;
        return user is { Role: UserRole.Admin or UserRole.User }
            ? user
            : throw new DesktopApiException("Nur das Lektorat (Administratoren und Benutzer) kann eine Desktop-App verbinden.", StatusCodes.Status403Forbidden);
    }

    private async Task<DesktopLink> TrackedPendingAsync(string code, CancellationToken ct)
    {
        var pending = await FindPendingAsync(code, ct) ?? throw new DesktopApiException("Diesen Code gibt es nicht (mehr). Starte die Anmeldung in der Desktop-App neu.", StatusCodes.Status404NotFound);
        return await db.DesktopLink.FirstAsync(l => l.Id == pending.Id, ct);
    }

    private async Task<string> NewCodeAsync(CancellationToken ct)
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var chars = new char[8];
            for (var i = 0; i < chars.Length; i++)
            {
                chars[i] = CodeAlphabet[RandomNumberGenerator.GetInt32(CodeAlphabet.Length)];
            }

            var code = $"{new string(chars, 0, 4)}-{new string(chars, 4, 4)}";
            if (!await db.DesktopLink.AnyAsync(l => l.Code == code, ct))
            {
                return code;
            }
        }

        throw new InvalidOperationException("No free code");
    }

    private static string NewSecret() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string Short(string? text, int max)
    {
        var clean = (text ?? "").Trim();
        return clean.Length > max ? clean[..max] : clean;
    }
}
