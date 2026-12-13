// MatCloud.Contract 1.32.0 – a copy from MatCloud, do not edit here
namespace MatCloud.Contract.Store;

/// <summary>
/// The sign-in of MatLauncher at the store of the Thix apps (thixapps.de): MatCloud vouches for the account with a short ticket (a compact JWS,
/// ES256) that the store checks with MatCloud's public key. Only a device of <see cref="CloudApps.Launcher"/> gets one; the store never sees a
/// device token. See MatLauncher docs/PERSONAL-APPS.md.
/// </summary>
public static class StoreContract
{
    /// <summary>POST (only a device of <see cref="CloudApps.Launcher"/>): <see cref="StoreTicketRequest"/> → <see cref="StoreTicket"/>.</summary>
    public const string Ticket = "/api/v1/store/ticket";

    /// <summary>GET, anonymous: the public keys of the tickets as a JSON Web Key Set.</summary>
    public const string Keys = "/.well-known/jwks.json";

    /// <summary>The audience of a ticket for the store on thixapps.de (claim "aud").</summary>
    public const string Audience = "thixapps-store";

    /// <summary>The signature of a ticket: ECDSA P-256 with SHA-256.</summary>
    public const string Algorithm = "ES256";

    /// <summary>How long a ticket is valid (claim "exp" = "iat" + this).</summary>
    public const int TicketLifetimeSeconds = 300;
}

/// <summary>The store a ticket is for (<see cref="StoreContract.Audience"/>).</summary>
public sealed record StoreTicketRequest(string Audience);

/// <summary>A ticket for the store, when it ends and its issuer (claim "iss"); the launcher keeps it in memory and uses it until shortly
/// before, and sends it only to a store that trusts the issuer.</summary>
public sealed record StoreTicket(string Ticket, DateTimeOffset ExpiresAt, string Issuer);
