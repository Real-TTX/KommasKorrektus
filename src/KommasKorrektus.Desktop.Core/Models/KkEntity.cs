using System.Text.Json.Serialization;

namespace KommasKorrektus.Desktop.Core.Models;

/// <summary>Whether a row still has to go to the cloud.</summary>
public enum SyncState
{
    Synced = 0,
    Pending = 1,

    /// <summary>The cloud refused it: it stays on this computer only.</summary>
    LocalOnly = 2,
}

/// <summary>
/// Everything KommasKorrektus keeps: one row in the store (KkStore) and one item in the general sync of MatCloud. Every entity belongs to a
/// project (a project to itself). The JSON of a record is what the store keeps and what the cloud gets; <see cref="SyncState"/> is local only.
/// </summary>
public abstract record KkEntity
{
    public Guid Id { get; init; } = Guid.NewGuid();

    /// <summary>The project this belongs to (a project: its own id).</summary>
    public Guid ProjectId { get; init; }

    public DateTimeOffset CreateDate { get; init; }

    /// <summary>The last change (the cloud: the last writer wins by this).</summary>
    public DateTimeOffset UpdateDate { get; init; }

    [JsonIgnore]
    public SyncState SyncState { get; init; }
}
