using KommasKorrektus.Core.Diff;
using KommasKorrektus.Desktop.Core.Infrastructure;
using KommasKorrektus.Desktop.Core.Models;

namespace KommasKorrektus.Desktop.Core.Business;

/// <summary>
/// The working time of the editor, made from what happens in it – the same rules as the web app's editor: a block begins with the first keystroke, the seconds
/// between two keystrokes count while the pause is short (up to a minute), and a pause longer than five minutes ends the block (the next keystroke opens a new
/// one). The words a save changed (added, changed, removed) are counted on the block. Blocks are kept per document (<see cref="TimeBlock"/>); those of a project
/// linked with the website go there as working time. Nothing is measured while nobody types.
/// </summary>
public static class TimeTracker
{
    public static readonly TimeSpan Idle = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan CountedGap = TimeSpan.FromMinutes(1);

    private static readonly object Gate = new();
    private static readonly Dictionary<Guid, TimeBlock> Open = [];
    private static readonly HashSet<Guid> Dirty = [];

    /// <summary>A keystroke (or another change of the text) in the editor of a document.</summary>
    public static void Activity(Guid documentId, int keystrokes = 1)
    {
        var now = AppClock.Stamp();
        lock (Gate)
        {
            var block = Current(documentId, now);
            var gap = now - block.End;
            Open[documentId] = block with
            {
                End = now,
                Seconds = block.Seconds + (gap > TimeSpan.Zero && gap <= CountedGap ? (int)Math.Round(gap.TotalSeconds) : 0),
                Keystrokes = block.Keystrokes + Math.Max(0, keystrokes),
            };
            Dirty.Add(documentId);
        }
    }

    /// <summary>The words a save changed: they count on the block of the document.</summary>
    public static void Words(Guid documentId, DiffStats delta)
    {
        if (!delta.HasChanges)
        {
            return;
        }

        var now = AppClock.Stamp();
        lock (Gate)
        {
            var block = Current(documentId, now);
            Open[documentId] = block with
            {
                WordsAdded = block.WordsAdded + delta.WordsAdded,
                WordsChanged = block.WordsChanged + delta.WordsChanged,
                WordsRemoved = block.WordsRemoved + delta.WordsRemoved,
            };
            Dirty.Add(documentId);
        }
    }

    /// <summary>Keeps the blocks that changed (a save, the sync, the end of the app).</summary>
    public static void Flush()
    {
        List<TimeBlock> blocks;
        lock (Gate)
        {
            blocks = Dirty.Where(Open.ContainsKey).Select(id => Open[id]).ToList();
            Dirty.Clear();
        }

        foreach (var block in blocks.Where(block => block.Seconds > 0 || block.WordsAdded + block.WordsChanged + block.WordsRemoved > 0))
        {
            if (KkStore.Find<Document>(block.DocumentId) is null)
            {
                continue;
            }

            using var gate = DataGate.Enter();
            var stored = KkStore.Find<TimeBlock>(block.Id);
            KkStore.Save(block with { WebSeconds = stored?.WebSeconds ?? 0, UpdateDate = AppClock.Stamp() });
        }
    }

    /// <summary>The seconds worked on a document today (the blocks that began today, the open one included).</summary>
    public static int TodaySeconds(Guid documentId, Guid projectId)
    {
        var today = AppClock.Today;
        var stored = KkStore.Load<TimeBlock>(projectId).Where(block => block.DocumentId == documentId && block.Start.ToLocalTime().Date == today).ToDictionary(block => block.Id);
        lock (Gate)
        {
            if (Open.TryGetValue(documentId, out var open) && open.Start.ToLocalTime().Date == today)
            {
                stored[open.Id] = open;
            }
        }

        return stored.Values.Sum(block => block.Seconds);
    }

    /// <summary>Tests begin without open blocks.</summary>
    internal static void ResetForTests()
    {
        lock (Gate)
        {
            Open.Clear();
            Dirty.Clear();
        }
    }

    /// <summary>The open block of a document, or a new one (the first one, or the one before ended with a long pause).</summary>
    private static TimeBlock Current(Guid documentId, DateTimeOffset now)
    {
        if (Open.TryGetValue(documentId, out var block) && now - block.End <= Idle)
        {
            return block;
        }

        if (block is not null)
        {
            Dirty.Add(documentId); // the one before is kept as it ended
            Flush(block);
        }

        var projectId = KkStore.Find<Document>(documentId)?.ProjectId ?? Guid.Empty;
        return new TimeBlock { ProjectId = projectId, DocumentId = documentId, Start = now, End = now, CreateDate = now, UpdateDate = now };
    }

    private static void Flush(TimeBlock block)
    {
        if (block.Seconds <= 0 && block.WordsAdded + block.WordsChanged + block.WordsRemoved == 0)
        {
            return;
        }

        using var gate = DataGate.Enter();
        var stored = KkStore.Find<TimeBlock>(block.Id);
        KkStore.Save(block with { WebSeconds = stored?.WebSeconds ?? 0, UpdateDate = AppClock.Stamp() });
    }
}
