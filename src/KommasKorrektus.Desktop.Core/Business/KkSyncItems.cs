using MatCloud.Contract;
using KommasKorrektus.Desktop.Core.Infrastructure;
using KommasKorrektus.Desktop.Core.Models;

namespace KommasKorrektus.Desktop.Core.Business;

/// <summary>
/// KommasKorrektus's items in the general sync of MatCloud (app "komma"): one collection per kind of row (projects, files, file-parts, documents, versions,
/// remarks; see <see cref="EntityKinds.Collection"/>), key = the GUID of the row, data = the record as JSON – the same JSON the store keeps. The last writer wins
/// by UpdatedAt (MatCloud's rule) with two exceptions for the text, which is never thrown away:
///   - a version being worked on that changed here (not in the cloud yet) and elsewhere: the other text takes the version, this one becomes the next version
///     ("Konflikt Gerät") – the sync pulls before it pushes, so this is where two writers meet;
///   - two computers that began a version with the same number (both closed a pass offline): the version with the greater id moves to the next free number.
/// </summary>
internal static class KkSyncItems
{
    /// <summary>The item for a pending row (null when the row is gone meanwhile or too large for the cloud).</summary>
    public static SyncItemDto? ToItem(PendingRow row)
    {
        var collection = EntityKinds.Collection(row.Kind);
        var key = row.Id.ToString("D");
        if (row.IsDeleted)
        {
            return new SyncItemDto { Collection = collection, Key = key, UpdatedAt = row.ClientUpdateDate, IsDeleted = true };
        }

        var data = KkStore.ReadData(row.Kind, row.Id);
        if (data is null || data.Length > SyncContract.MaxDataLength)
        {
            return null;
        }

        return new SyncItemDto { Collection = collection, Key = key, Data = data, UpdatedAt = row.ClientUpdateDate };
    }

    /// <summary>The order items are applied in: projects before their files and documents, documents before their versions …</summary>
    public static int OrderOf(SyncItemDto item) => EntityKinds.FromCollection(item.Collection) is { } kind ? (int)kind : int.MaxValue;

    /// <summary>Applies an item of the cloud here (when it is newer than what this computer has).</summary>
    public static void Apply(SyncItemDto item)
    {
        if (EntityKinds.FromCollection(item.Collection) is not { } kind || !Guid.TryParse(item.Key, out var id))
        {
            return;
        }

        var local = KkStore.StateOf(kind, id);
        var concurrentVersion = kind == EntityKind.Version && local is { State: SyncState.Pending, IsDeleted: false } && !item.IsDeleted && item.Data is not null
                                && !IsFromThisDevice(item);
        if (local is { } known && known.Updated >= item.UpdatedAt && !concurrentVersion)
        {
            return;
        }

        if (item.IsDeleted || item.Data is null)
        {
            ApplyDelete(kind, id, local);
            return;
        }

        if (KkStore.Deserialize(kind, item.Data) is not { } entity || entity.Id != id)
        {
            Log.Warning($"Sync: item {item.Collection}/{item.Key} could not be read");
            return;
        }

        entity = entity with { UpdateDate = item.UpdatedAt };
        if (kind != EntityKind.Project && KkStore.Find<Project>(entity.ProjectId) is null && KkStore.StateOf(EntityKind.Project, entity.ProjectId) is { IsDeleted: true })
        {
            return; // the project was deleted here: what still comes for it is not wanted
        }

        if (entity is DocumentVersion remote)
        {
            ApplyVersion(remote, local, item, concurrentVersion);
            return;
        }

        KkStore.Save(entity, SyncState.Synced);
        if (entity is Document document)
        {
            DocumentService.RefreshLatest(document.Id);
        }

        DataEvents.Raise(kind, entity.ProjectId, ParentOf(entity) ?? id, isRemote: true);
    }

    private static void ApplyVersion(DocumentVersion remote, (DateTimeOffset Updated, bool IsDeleted, SyncState State)? local, SyncItemDto item, bool concurrent)
    {
        DocumentVersion? conflictCopy = null;
        if (concurrent && KkStore.Find<DocumentVersion>(remote.Id) is { } mine)
        {
            if (mine.Paragraphs.SequenceEqual(remote.Paragraphs, StringComparer.Ordinal))
            {
                if (local!.Value.Updated >= item.UpdatedAt)
                {
                    return; // the same text: the newer details of this computer go up as they are
                }
            }
            else
            {
                conflictCopy = mine;
            }
        }

        var siblings = KkStore.LoadChildren<DocumentVersion>(remote.DocumentId).Where(version => version.Id != remote.Id).ToList();
        var next = siblings.Select(version => version.Number).Append(remote.Number).Max() + 1;
        var clash = siblings.FirstOrDefault(version => version.Number == remote.Number);
        if (clash is not null && clash.Id.CompareTo(remote.Id) < 0)
        {
            // the other computer's version came first by id: this one moves on (and goes up again with its new number)
            remote = remote with { Number = next++, UpdateDate = AppClock.Stamp() };
            KkStore.Save(remote, SyncState.Pending);
        }
        else
        {
            KkStore.Save(remote, SyncState.Synced);
            if (clash is not null)
            {
                KkStore.Save(clash with { Number = next++, UpdateDate = AppClock.Stamp() }, SyncState.Pending);
            }
        }

        if (conflictCopy is not null)
        {
            var now = AppClock.Stamp();
            KkStore.Save(conflictCopy with
            {
                Id = Guid.NewGuid(),
                Number = next,
                Label = $"Konflikt ({AppInfo.MachineName})",
                IsClosed = false,
                Origin = VersionOrigin.Working,
                CreateDate = now,
                UpdateDate = now,
            });
            if (!remote.IsClosed)
            {
                KkStore.Save(remote with { IsClosed = true, Origin = VersionOrigin.Manual, UpdateDate = now });
            }

            Log.Info($"Sync: version {remote.Id} changed here and elsewhere; the text of this computer became version {next}");
        }

        DocumentService.RefreshLatest(remote.DocumentId);
        DataEvents.Raise(EntityKind.Version, remote.ProjectId, remote.DocumentId, isRemote: true);
    }

    private static void ApplyDelete(EntityKind kind, Guid id, (DateTimeOffset Updated, bool IsDeleted, SyncState State)? local)
    {
        if (local is null || local.Value.IsDeleted)
        {
            return;
        }

        if (kind == EntityKind.Project)
        {
            ProjectService.ApplyRemoteDelete(id);
            return;
        }

        var entity = FindAny(kind, id);
        KkStore.Delete(kind, id, AppClock.Stamp(), keepTombstone: false);
        if (entity is null)
        {
            return;
        }

        if (entity is DocumentVersion version)
        {
            DocumentService.RefreshLatest(version.DocumentId);
        }

        DataEvents.Raise(kind, entity.ProjectId, ParentOf(entity) ?? id, isRemote: true);
    }

    /// <summary>The cloud names the device that wrote an item last: is it this one (our own change coming back)?</summary>
    private static bool IsFromThisDevice(SyncItemDto item)
    {
        var device = SettingsService.Get().Cloud.DeviceName;
        return item.Source is null || (device.Length > 0 && string.Equals(item.Source, device, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The document a version or a remark belongs to (what the pages listen for), the file of a part.</summary>
    private static Guid? ParentOf(KkEntity entity) => entity switch
    {
        DocumentVersion version => version.DocumentId,
        Remark remark => remark.DocumentId,
        StoredFile file => file.DocumentId,
        FilePart part => part.FileId,
        TimeBlock block => block.DocumentId,
        _ => null,
    };

    private static KkEntity? FindAny(EntityKind kind, Guid id) => kind switch
    {
        EntityKind.File => KkStore.Find<StoredFile>(id),
        EntityKind.FilePart => KkStore.Find<FilePart>(id),
        EntityKind.Document => KkStore.Find<Document>(id),
        EntityKind.Version => KkStore.Find<DocumentVersion>(id),
        EntityKind.Remark => KkStore.Find<Remark>(id),
        EntityKind.TimeBlock => KkStore.Find<TimeBlock>(id),
        _ => KkStore.Find<Project>(id),
    };
}
