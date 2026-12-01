using System.Security.Cryptography;
using KommasKorrektus.Desktop.Core.Infrastructure;
using KommasKorrektus.Desktop.Core.Models;

namespace KommasKorrektus.Desktop.Core.Business;

/// <summary>
/// The files kept with a document (the author's Word file, a file the customer sent back). They live in the store as <see cref="StoredFile"/> with its bytes in
/// <see cref="FilePart"/>s of 1 MB (base64), so that every part is one item of the cloud and the files travel with the project to every device.
/// </summary>
public static class FileService
{
    /// <summary>The largest file a document takes (bytes).</summary>
    public const long MaxFileBytes = 60L * 1024 * 1024;

    /// <summary>The bytes of one part (1 MB: as base64 1.4 million characters, below the 2 million of an item of the cloud).</summary>
    internal const int PartBytes = 1024 * 1024;

    /// <summary>Keeps a file with a document (inside the caller's transaction); returns its id.</summary>
    internal static StoredFile Store(Guid projectId, Guid documentId, string fileName, byte[] bytes)
    {
        if (bytes.LongLength > MaxFileBytes)
        {
            throw new BusinessException($"Die Datei ist zu groß (höchstens {MaxFileBytes / 1024 / 1024} MB).");
        }

        var now = AppClock.Stamp();
        var partCount = Math.Max(1, (int)Math.Ceiling(bytes.Length / (double)PartBytes));
        var file = new StoredFile
        {
            ProjectId = projectId,
            DocumentId = documentId,
            FileName = Path.GetFileName(fileName),
            Size = bytes.LongLength,
            Sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
            PartCount = partCount,
            CreateDate = now,
            UpdateDate = now,
        };
        KkStore.InTransaction(() =>
        {
            KkStore.Save(file);
            for (var index = 0; index < partCount; index++)
            {
                var start = index * PartBytes;
                var length = Math.Min(PartBytes, bytes.Length - start);
                KkStore.Save(new FilePart
                {
                    ProjectId = projectId,
                    FileId = file.Id,
                    Index = index,
                    Data = Convert.ToBase64String(bytes, start, Math.Max(0, length)),
                    CreateDate = now,
                    UpdateDate = now,
                });
            }
        });
        return file;
    }

    /// <summary>
    /// The bytes of a file, or null when it is not (completely) here: a part that is still on its way from the cloud, or a damaged one (the checksum says it).
    /// The project must be readable.
    /// </summary>
    public static byte[]? Read(Guid fileId)
    {
        var file = KkStore.Find<StoredFile>(fileId);
        if (file is null)
        {
            return null;
        }

        AccessGuard.EnsureReadable(file.ProjectId);
        var parts = KkStore.LoadChildren<FilePart>(fileId).OrderBy(part => part.Index).ToList();
        if (parts.Count != file.PartCount || parts.Select(part => part.Index).Distinct().Count() != file.PartCount)
        {
            return null;
        }

        try
        {
            using var stream = new MemoryStream();
            foreach (var part in parts)
            {
                stream.Write(Convert.FromBase64String(part.Data));
            }

            var bytes = stream.ToArray();
            return Convert.ToHexString(SHA256.HashData(bytes)).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase) ? bytes : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>A file with its parts (inside the caller's transaction).</summary>
    internal static void Delete(Guid fileId, DateTimeOffset when, bool keepTombstones)
    {
        foreach (var partId in KkStore.ChildIds(EntityKind.FilePart, fileId))
        {
            KkStore.Delete(EntityKind.FilePart, partId, when, keepTombstones);
        }

        KkStore.Delete(EntityKind.File, fileId, when, keepTombstones);
    }
}
