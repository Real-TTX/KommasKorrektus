using KommasKorrektus.Desktop.Core.Infrastructure;
using KommasKorrektus.Desktop.Core.Models;

namespace KommasKorrektus.Desktop.Core.Business;

/// <summary>
/// The projects: list, create, change, delete with everything in them, and the style sheet. Every check is here: the fields, and that the project exists
/// (and is not archived for a change). Deleting is final on this computer; with the cloud the deletion travels to every device (tombstones).
/// </summary>
public static class ProjectService
{
    public const int MaxTitleLength = 200;
    public const int MaxCustomerLength = 200;
    public const int MaxTextLength = 20_000;
    public const int MaxStyleEntries = 2000;

    /// <summary>The projects, by title.</summary>
    public static List<Project> List() => KkStore.LoadProjects();

    public static Project? Get(Guid id) => KkStore.Find<Project>(id);

    public static Project Create(ProjectInput input)
    {
        var clean = Validate(input);
        var now = AppClock.Stamp();
        var id = Guid.NewGuid();
        var project = new Project
        {
            Id = id,
            ProjectId = id,
            Title = clean.Title,
            Customer = clean.Customer,
            Status = clean.Status,
            Deadline = clean.Deadline,
            Description = clean.Description,
            NormPageCharacters = clean.NormPageCharacters,
            Notes = clean.Notes,
            CreateDate = now,
            UpdateDate = now,
        };
        KkStore.Save(project);
        Log.Info($"Project {id} created");
        Changed(id);
        return project;
    }

    /// <summary>Changes the fields of a project (also of an archived one: its status is how it is taken out of the archive).</summary>
    public static Project Update(Guid id, ProjectInput input)
    {
        using var gate = DataGate.Enter();
        var current = AccessGuard.EnsureReadable(id);
        var clean = Validate(input);
        var project = current with
        {
            Title = clean.Title,
            Customer = clean.Customer,
            Status = clean.Status,
            Deadline = clean.Deadline,
            Description = clean.Description,
            NormPageCharacters = clean.NormPageCharacters,
            Notes = clean.Notes,
            UpdateDate = AppClock.Stamp(),
        };
        KkStore.Save(project);
        Changed(id);
        return project;
    }

    /// <summary>Adds or changes an entry of the style sheet (by its id).</summary>
    public static StyleEntry SaveStyleEntry(Guid projectId, StyleEntry entry)
    {
        using var gate = DataGate.Enter();
        var project = AccessGuard.EnsureWritable(projectId);
        var clean = entry with { Term = (entry.Term ?? "").Trim(), Decision = (entry.Decision ?? "").Trim(), Note = (entry.Note ?? "").Trim() };
        if (clean.Term.Length == 0)
        {
            throw new BusinessException("Bitte den Namen, das Wort oder die Regel angeben.", nameof(StyleEntry.Term));
        }

        if (clean.Term.Length > MaxTitleLength)
        {
            throw new BusinessException($"Der Eintrag ist zu lang (höchstens {MaxTitleLength} Zeichen).", nameof(StyleEntry.Term));
        }

        if (clean.Decision.Length > 2000 || clean.Note.Length > 2000)
        {
            throw new BusinessException("Der Text ist zu lang (höchstens 2000 Zeichen).", nameof(StyleEntry.Decision));
        }

        if (!Enum.IsDefined(clean.Category))
        {
            throw new BusinessException("Diese Art gibt es nicht.", nameof(StyleEntry.Category));
        }

        var others = project.StyleSheet.Where(existing => existing.Id != clean.Id).ToList();
        if (others.Any(existing => existing.Category == clean.Category && string.Equals(existing.Term, clean.Term, StringComparison.CurrentCultureIgnoreCase)))
        {
            throw new BusinessException($"„{clean.Term}“ steht schon im Stilblatt.", nameof(StyleEntry.Term));
        }

        if (others.Count >= MaxStyleEntries)
        {
            throw new BusinessException($"Ein Stilblatt hat höchstens {MaxStyleEntries} Einträge.");
        }

        var index = project.StyleSheet.ToList().FindIndex(existing => existing.Id == clean.Id);
        var sheet = project.StyleSheet.ToList();
        if (index >= 0)
        {
            sheet[index] = clean;
        }
        else
        {
            sheet.Add(clean);
        }

        KkStore.Save(project with { StyleSheet = sheet, UpdateDate = AppClock.Stamp() });
        Changed(projectId);
        return clean;
    }

    public static void DeleteStyleEntry(Guid projectId, Guid entryId)
    {
        using var gate = DataGate.Enter();
        var project = AccessGuard.EnsureWritable(projectId);
        if (project.StyleSheet.All(entry => entry.Id != entryId))
        {
            return;
        }

        KkStore.Save(project with { StyleSheet = project.StyleSheet.Where(entry => entry.Id != entryId).ToList(), UpdateDate = AppClock.Stamp() });
        Changed(projectId);
    }

    /// <summary>Deletes a project with its documents, versions, remarks and files.</summary>
    public static void Delete(Guid id)
    {
        using var gate = DataGate.Enter();
        AccessGuard.EnsureReadable(id);
        var keepTombstones = SyncService.IsConnected;
        var when = AppClock.Stamp();
        KkStore.InTransaction(() =>
        {
            foreach (var kind in EntityKinds.All.Where(kind => kind != EntityKind.Project))
            {
                foreach (var rowId in KkStore.IdsOf(kind, id))
                {
                    KkStore.Delete(kind, rowId, when, keepTombstones);
                }
            }

            KkStore.Delete(EntityKind.Project, id, when, keepTombstones);
        });

        Log.Info($"Project {id} deleted");
        DataEvents.Raise(EntityKind.Project, id, id);
        SyncService.Kick();
    }

    /// <summary>The documents, words and open remarks of a project, and when it was last worked on.</summary>
    public static ProjectSummary Summarize(Guid id)
    {
        var project = KkStore.Find<Project>(id);
        var documents = KkStore.Load<Document>(id);
        var openRemarks = KkStore.Load<Remark>(id).Count(remark => !remark.IsDone);
        var last = documents.Select(document => document.UpdateDate).Append(project?.UpdateDate ?? DateTimeOffset.MinValue).Max();
        return new ProjectSummary(documents.Count, documents.Sum(document => document.Words), openRemarks, last);
    }

    /// <summary>The cloud deleted a project: it goes here too, without tombstones (the other device sent them).</summary>
    internal static void ApplyRemoteDelete(Guid id)
    {
        KkStore.InTransaction(() =>
        {
            foreach (var kind in EntityKinds.All)
            {
                foreach (var rowId in KkStore.IdsOf(kind, id))
                {
                    KkStore.Delete(kind, rowId, AppClock.Stamp(), keepTombstone: false);
                }
            }
        });
        DataEvents.Raise(EntityKind.Project, id, id, isRemote: true);
    }

    private static ProjectInput Validate(ProjectInput input)
    {
        var title = (input.Title ?? "").Trim();
        if (title.Length == 0)
        {
            throw new BusinessException("Bitte gib dem Projekt einen Titel.", nameof(ProjectInput.Title));
        }

        if (title.Length > MaxTitleLength)
        {
            throw new BusinessException($"Der Titel ist zu lang (höchstens {MaxTitleLength} Zeichen).", nameof(ProjectInput.Title));
        }

        var customer = (input.Customer ?? "").Trim();
        if (customer.Length > MaxCustomerLength)
        {
            throw new BusinessException($"Der Name ist zu lang (höchstens {MaxCustomerLength} Zeichen).", nameof(ProjectInput.Customer));
        }

        if (!Enum.IsDefined(input.Status))
        {
            throw new BusinessException("Diesen Status gibt es nicht.", nameof(ProjectInput.Status));
        }

        if (input.Deadline is { Year: < 2000 or > 2200 })
        {
            throw new BusinessException("Bitte ein Datum zwischen 2000 und 2200 wählen.", nameof(ProjectInput.Deadline));
        }

        if (input.NormPageCharacters is < 500 or > 10_000)
        {
            throw new BusinessException("Eine Normseite hat zwischen 500 und 10 000 Zeichen (üblich sind 1 800).", nameof(ProjectInput.NormPageCharacters));
        }

        var description = (input.Description ?? "").Trim();
        if (description.Length > MaxTextLength)
        {
            throw new BusinessException($"Die Beschreibung ist zu lang (höchstens {MaxTextLength:N0} Zeichen).", nameof(ProjectInput.Description));
        }

        var notes = (input.Notes ?? "").Trim();
        if (notes.Length > MaxTextLength)
        {
            throw new BusinessException($"Die Notizen sind zu lang (höchstens {MaxTextLength:N0} Zeichen).", nameof(ProjectInput.Notes));
        }

        return input with { Title = title, Customer = customer, Description = description, Notes = notes };
    }

    private static void Changed(Guid id)
    {
        DataEvents.Raise(EntityKind.Project, id, id);
        SyncService.Kick();
    }
}
