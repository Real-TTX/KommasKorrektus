using System.Globalization;
using KommasKorrektus.Core.Writing;
using KommasKorrektus.Desktop.Core.Models;

namespace KommasKorrektus.Desktop;

/// <summary>The German words the pages show for the values of the models, and the numbers as a German reads them (one place, so every page says the same).</summary>
internal static class Texts
{
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    public static readonly IReadOnlyList<ProjectStatus> Statuses = Enum.GetValues<ProjectStatus>();

    public static string StatusOf(ProjectStatus status) => status switch
    {
        ProjectStatus.Open => "Offen",
        ProjectStatus.InProgress => "In Arbeit",
        ProjectStatus.Review => "Beim Kunden",
        ProjectStatus.Done => "Fertig",
        _ => "Archiviert",
    };

    public static readonly IReadOnlyList<StyleCategory> Categories = Enum.GetValues<StyleCategory>();

    public static string CategoryOf(StyleCategory category) => category switch
    {
        StyleCategory.Character => "Figur",
        StyleCategory.Place => "Ort",
        StyleCategory.Spelling => "Schreibweise",
        StyleCategory.Term => "Begriff",
        StyleCategory.Rule => "Regel",
        _ => "Sonstiges",
    };

    public static string KindOf(DocumentKind kind) => kind switch
    {
        DocumentKind.Docx => "Word",
        DocumentKind.Pdf => "PDF",
        _ => "Text",
    };

    public static string IconOf(DocumentKind kind) => kind switch
    {
        DocumentKind.Docx => "file-text",
        DocumentKind.Pdf => "file",
        _ => "type",
    };

    public static string OriginOf(VersionOrigin origin) => origin switch
    {
        VersionOrigin.Import => "Original",
        VersionOrigin.Manual => "Durchgang",
        VersionOrigin.Working => "In Arbeit",
        VersionOrigin.Restore => "Wiederhergestellt",
        _ => "Datei vom Kunden",
    };

    /// <summary>"Version 3 · Durchgang 2" or "Version 4 · in Arbeit".</summary>
    public static string VersionName(DocumentVersion version) =>
        version.Label.Length > 0 ? $"Version {version.Number} · {version.Label}" : $"Version {version.Number} · {OriginOf(version.Origin)}";

    /// <summary>"1.234" (German thousands).</summary>
    public static string Number(int count) => count.ToString("N0", German);

    /// <summary>"1 Wort", "12.345 Wörter".</summary>
    public static string Words(int count) => count == 1 ? "1 Wort" : $"{Number(count)} Wörter";

    /// <summary>"3,4 Normseiten" (characters with spaces / the characters of a standard page of the project).</summary>
    public static string NormPages(int characters, int perPage)
    {
        var pages = TextMetrics.NormPages(characters, perPage <= 0 ? TextMetrics.DefaultNormPageCharacters : perPage);
        return $"{pages.ToString(pages < 10 ? "0.0" : "0", German)} {(pages == 1 ? "Normseite" : "Normseiten")}";
    }

    /// <summary>"+12 / ~4 / −3 Wörter": what a version changed.</summary>
    public static string Delta(int added, int changed, int removed) =>
        added + changed + removed == 0 ? "unverändert" : $"+{Number(added)} neu · {Number(changed)} geändert · −{Number(removed)} entfernt";

    public static string Date(DateOnly date) => date.ToString("dd.MM.yyyy", German);

    /// <summary>A text for a list or a tool tip: one line, at most <paramref name="length"/> characters.</summary>
    public static string Short(string text, int length = 80)
    {
        var line = text.Replace((char)0x2028, ' ').Replace((char)0x2029, ' ').Replace('\n', ' ').Trim();
        return line.Length <= length ? line : line[..(length - 1)].TrimEnd() + "…";
    }
}
