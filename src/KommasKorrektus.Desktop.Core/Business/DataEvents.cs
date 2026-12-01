using KommasKorrektus.Desktop.Core.Infrastructure;

namespace KommasKorrektus.Desktop.Core.Business;

/// <summary>What changed: the kind, the project, the row (null: many rows of the project), and whether it came from the cloud.</summary>
public sealed record DataChange(EntityKind Kind, Guid ProjectId, Guid? Id, bool IsRemote = false);

/// <summary>
/// One event for every change of the data (by the business layer here or by the sync from the cloud): the pages refresh what they show.
/// Raised on any thread; the UI posts to its thread.
/// </summary>
public static class DataEvents
{
    public static event EventHandler<DataChange>? Changed;

    internal static void Raise(EntityKind kind, Guid projectId, Guid? id = null, bool isRemote = false) =>
        Changed?.Invoke(null, new DataChange(kind, projectId, id, isRemote));
}
