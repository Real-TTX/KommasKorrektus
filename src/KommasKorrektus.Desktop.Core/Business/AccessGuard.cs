using KommasKorrektus.Desktop.Core.Infrastructure;
using KommasKorrektus.Desktop.Core.Models;

namespace KommasKorrektus.Desktop.Core.Business;

/// <summary>
/// The permission checks on projects and documents. Every service of the business layer calls them before it reads into or changes a project – whatever
/// the UI shows, hides or disables:
///   - the project must exist (and not be deleted, also not on another device meanwhile);
///   - an archived project is read-only (it can be opened, compared and exported, and taken out of the archive in its form);
///   - a row may only point to rows of its own project (a version or a remark to a document of the same project).
/// </summary>
public static class AccessGuard
{
    /// <summary>The project, or a BusinessException when it is not there.</summary>
    public static Project EnsureReadable(Guid projectId) =>
        KkStore.Find<Project>(projectId) ?? throw new BusinessException("Dieses Projekt gibt es nicht mehr.");

    /// <summary>The project, when it may be changed (exists, not archived).</summary>
    public static Project EnsureWritable(Guid projectId)
    {
        var project = EnsureReadable(projectId);
        if (project.IsArchived)
        {
            throw new BusinessException($"„{project.Title}“ ist archiviert und kann nicht geändert werden. Ändere den Status im Projekt, um weiterzuarbeiten.");
        }

        return project;
    }

    /// <summary>A document that may be read (its project exists).</summary>
    public static (Document Document, Project Project) EnsureDocumentReadable(Guid documentId)
    {
        var document = KkStore.Find<Document>(documentId) ?? throw new BusinessException("Dieses Dokument gibt es nicht mehr.");
        return (document, EnsureReadable(document.ProjectId));
    }

    /// <summary>A document that may be changed (its project exists and is not archived).</summary>
    public static (Document Document, Project Project) EnsureDocumentWritable(Guid documentId)
    {
        var document = KkStore.Find<Document>(documentId) ?? throw new BusinessException("Dieses Dokument gibt es nicht mehr.");
        return (document, EnsureWritable(document.ProjectId));
    }

    /// <summary>The row of <paramref name="id"/>, when it belongs to the document <paramref name="documentId"/>.</summary>
    public static T EnsureOfDocument<T>(Guid id, Guid documentId, string what) where T : KkEntity
    {
        var entity = KkStore.Find<T>(id) ?? throw new BusinessException($"{what} gibt es nicht mehr.");
        var parent = entity switch
        {
            DocumentVersion version => version.DocumentId,
            Remark remark => remark.DocumentId,
            StoredFile file => file.DocumentId,
            _ => Guid.Empty,
        };
        if (parent != documentId)
        {
            throw new BusinessException($"{what} gehört zu einem anderen Dokument.");
        }

        return entity;
    }
}
