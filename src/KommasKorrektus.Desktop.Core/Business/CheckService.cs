using KommasKorrektus.Core.Writing;
using KommasKorrektus.Desktop.Core.Models;

namespace KommasKorrektus.Desktop.Core.Business;

/// <summary>
/// The check of a text (<see cref="ProofCheck"/>, the same rules as the web app's editor) with what belongs to the project: the names of its style sheet, and the
/// rules that are switched on in the settings.
/// </summary>
public static class CheckService
{
    /// <summary>The findings in <paragraph name="paragraphs"/> for a document of <paramref name="projectId"/>.</summary>
    public static IReadOnlyList<ProofFinding> Check(Guid projectId, IReadOnlyList<string> paragraphs)
    {
        var project = AccessGuard.EnsureReadable(projectId);
        var terms = project.StyleSheet.Where(entry => entry.Term.Length > 0).Select(entry => new ProofTerm(entry.Term, entry.IsName)).ToList();
        return ProofCheck.Check(paragraphs, terms, EnabledRules());
    }

    /// <summary>The rules that are switched on (all but those switched off in the settings).</summary>
    public static IReadOnlySet<string> EnabledRules()
    {
        var disabled = SettingsService.Get().DisabledCheckRules.ToHashSet(StringComparer.Ordinal);
        return ProofCheck.Rules.Select(rule => rule.Id).Where(id => !disabled.Contains(id)).ToHashSet(StringComparer.Ordinal);
    }
}

/// <summary>
/// The web app (KommasKorrektus on the server): customers, working time, offers and invoices, share links and the client portal live there. The desktop app
/// only knows its address and opens its pages in the browser.
/// </summary>
public static class WebLinks
{
    /// <summary>The pages of the web app the desktop app offers (path, name, icon of the sprite).</summary>
    public static readonly IReadOnlyList<(string Path, string Name, string Icon)> Pages =
    [
        ("/", "Start", "home"),
        ("/Projects", "Projekte", "book"),
        ("/Customers", "Kunden", "users"),
        ("/Time", "Arbeitszeit", "clock"),
        ("/Offers", "Angebote", "file-text"),
        ("/Invoices", "Rechnungen", "dollar"),
    ];

    public static bool IsConfigured => SettingsService.Get().WebAddress.Length > 0;

    /// <summary>The address of a page of the web app, or null when no address is set.</summary>
    public static string? Of(string path)
    {
        var address = SettingsService.Get().WebAddress;
        return address.Length == 0 ? null : address + (path.StartsWith('/') ? path : "/" + path);
    }
}
