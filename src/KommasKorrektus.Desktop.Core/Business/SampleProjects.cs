using KommasKorrektus.Desktop.Core.Infrastructure;
using KommasKorrektus.Desktop.Core.Models;

namespace KommasKorrektus.Desktop.Core.Business;

/// <summary>
/// The sample project of the very first start (and of the snapshots and tests): a manuscript chapter as an author delivered it, with the slips a proofreader
/// finds (straight quotation marks, three dots, a hyphen for a dash, double spaces, a word twice, a name spelled two ways), a first pass that is closed and a
/// second one in work, remarks and a style sheet. Made through the business layer like anything a person makes; it can be deleted like any project.
/// </summary>
public static class SampleProjects
{
    /// <summary>The id of the sample project (fixed, so the first start finds it again).</summary>
    public static readonly Guid ProjectId = Guid.Parse("6f3d2a10-5b7c-4e21-9a84-c0ffee000001");

    public const string Title = "Beispiel: Der Leuchtturm von Kerrin";

    private static readonly string[] Original =
    [
        "Kapitel 1 – Die Ankunft",
        "Als Jannes Ohlsen an einem grauen Morgen im Hafen von Kerrin an Land ging, wusste er noch nicht, das dieser Tag sein Leben verändern würde.  Der Wind trieb den Regen waagerecht über die Mole, und die Fischer zogen ihre Mützen tief ins Gesicht.",
        "\"Sie sind der neue Wärter?\" fragte der Hafenmeister und musterte ihn von oben bis unten. \"Der letzte hat es keine drei Monate ausgehalten...\"",
        "Jannes nickte nur. Er hatte nicht vor, sich von einem alten Mann mit Pfeife einschüchtern zu lassen - schon gar nicht am ersten Tag.",
        "Der Weg zum Leuchtturm führte über die Klippen. Oben angekommen, sah er die die Insel zum ersten Mal ganz: die Dünen, das Dorf, die kleine Kirche und weit draußen die Sandbank, auf der schon so manches Schiff zerbrochen war.",
        "Im Turm roch es nach Öl und kaltem Rauch. Auf dem Tisch lag ein Logbuch, die letzte Eintragung war vom 12. März: \"Licht in der Nacht. Kein Schiff. Kehrin schläft.\"",
    ];

    private static readonly string[] FirstPass =
    [
        "Kapitel 1 – Die Ankunft",
        "Als Jannes Ohlsen an einem grauen Morgen im Hafen von Kerrin an Land ging, wusste er noch nicht, dass dieser Tag sein Leben verändern würde. Der Wind trieb den Regen waagerecht über die Mole, und die Fischer zogen ihre Mützen tief ins Gesicht.",
        "„Sie sind der neue Wärter?“, fragte der Hafenmeister und musterte ihn von oben bis unten. „Der letzte hat es keine drei Monate ausgehalten …“",
        "Jannes nickte nur. Er hatte nicht vor, sich von einem alten Mann mit Pfeife einschüchtern zu lassen – schon gar nicht am ersten Tag.",
        "Der Weg zum Leuchtturm führte über die Klippen. Oben angekommen, sah er die Insel zum ersten Mal ganz: die Dünen, das Dorf, die kleine Kirche und weit draußen die Sandbank, auf der schon so manches Schiff zerbrochen war.",
        "Im Turm roch es nach Öl und kaltem Rauch. Auf dem Tisch lag ein Logbuch, die letzte Eintragung war vom 12. März: \"Licht in der Nacht. Kein Schiff. Kehrin schläft.\"",
    ];

    private static readonly string[] SecondPass =
    [
        "Kapitel 1 – Die Ankunft",
        "Als Jannes Ohlsen an einem grauen Morgen im Hafen von Kerrin an Land ging, ahnte er nicht, dass dieser Tag sein Leben verändern würde. Der Wind trieb den Regen waagerecht über die Mole, und die Fischer zogen ihre Mützen tief ins Gesicht.",
        "„Sie sind der neue Wärter?“, fragte der Hafenmeister und musterte ihn von oben bis unten. „Der letzte hat es keine drei Monate ausgehalten …“",
        "Jannes nickte nur. Er hatte nicht vor, sich von einem alten Mann mit Pfeife einschüchtern zu lassen – schon gar nicht am ersten Tag.",
        "Der Weg zum Leuchtturm führte über die Klippen. Oben angekommen, sah er die Insel zum ersten Mal ganz: die Dünen, das Dorf, die kleine Kirche und weit draußen die Sandbank, an der schon so manches Schiff zerschellt war.",
        "Im Turm roch es nach Öl und kaltem Rauch. Auf dem Tisch lag ein Logbuch, die letzte Eintragung war vom 12. März: \"Licht in der Nacht. Kein Schiff. Kehrin schläft.\"",
        "Jannes legte seine Tasche ab und stieg die Wendeltreppe hinauf zur Laterne.",
    ];

    /// <summary>Makes the sample project (once: nothing happens when it is there). Returns its id.</summary>
    public static Guid Create()
    {
        if (ProjectService.Get(ProjectId) is not null)
        {
            return ProjectId;
        }

        var now = AppClock.Stamp();
        KkStore.Save(new Project
        {
            Id = ProjectId,
            ProjectId = ProjectId,
            Title = Title,
            Customer = "Anna Berger (Autorin)",
            Status = ProjectStatus.InProgress,
            Deadline = DateOnly.FromDateTime(AppClock.Today.AddDays(21)),
            Description = "Korrektorat und leichtes Lektorat eines Inselromans, 24 Kapitel. Vereinbart: Rechtschreibung, Zeichensetzung, Typografie; Stilfragen als Anmerkung.",
            Notes = "Die Autorin möchte die Änderungen als Word mit Änderungsverfolgung. Namen laut Stilblatt.",
            CreateDate = now,
            UpdateDate = now,
        });
        ProjectService.SaveStyleEntry(ProjectId, new StyleEntry { Category = StyleCategory.Place, Term = "Kerrin", Decision = "Die Insel; nie „Kehrin“." });
        ProjectService.SaveStyleEntry(ProjectId, new StyleEntry { Category = StyleCategory.Character, Term = "Jannes", Decision = "Jannes Ohlsen, der neue Leuchtturmwärter." });
        ProjectService.SaveStyleEntry(ProjectId, new StyleEntry { Category = StyleCategory.Spelling, Term = "Leuchtturmwärter", Decision = "Zusammen, ohne Bindestrich." });
        ProjectService.SaveStyleEntry(ProjectId, new StyleEntry { Category = StyleCategory.Rule, Term = "Gedankenstrich", Decision = "Halbgeviertstrich mit Leerzeichen ( – )." });

        var document = DocumentService.Create(ProjectId, "Kapitel 1 – Die Ankunft", string.Join("\n", Original));
        DocumentService.Update(document.Id, new DocumentInput(document.Title, "Erstes Kapitel, Probelektorat."));
        var first = DocumentService.SaveText(document.Id, 1, Original, FirstPass);
        DocumentService.ClosePass(document.Id, "Erster Durchgang", "Rechtschreibung und Typografie.");
        DocumentService.SaveText(document.Id, first.Version.Number, FirstPass, SecondPass);
        RemarkService.Add(document.Id, 3, 1, "ahnte er nicht", "„wusste er noch nicht“ klang mir zu erklärend – passt „ahnte“ für dich?");
        RemarkService.Add(document.Id, 3, 5, "Kehrin", "Absichtlich falsch geschrieben (Logbuch des Vorgängers)? Sonst bitte „Kerrin“ wie im Stilblatt.");

        DocumentService.Create(ProjectId, "Klappentext",
            "Ein Leuchtturm, eine Insel, ein Mann, der vor etwas davonläuft. Als Jannes Ohlsen die Stelle auf Kerrin annimmt, ahnt er nicht, dass das Licht dort seit Jahren mehr verbirgt als es zeigt...");
        Log.Info("Sample project created");
        return ProjectId;
    }
}
