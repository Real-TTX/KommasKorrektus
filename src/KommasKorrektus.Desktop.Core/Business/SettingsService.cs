using KommasKorrektus.Core.Writing;
using KommasKorrektus.Desktop.Core.Infrastructure;
using KommasKorrektus.Desktop.Core.Models;

namespace KommasKorrektus.Desktop.Core.Business;

/// <summary>
/// Reading and changing the settings of this computer. Every change is checked here (values, policy) before it is
/// saved; the UI only offers. <see cref="Changed"/> tells the app (theme, editor) what is new.
/// </summary>
public static class SettingsService
{
    public const int MaxAuthorNameLength = 100;

    /// <summary>Raised after every saved change (any thread).</summary>
    public static event EventHandler<AppSettings>? Changed;

    public static AppSettings Get() => SettingsStore.Read();

    /// <summary>The author of the tracked changes and comments of a Word export: the name of the settings, or the user of this computer.</summary>
    public static string AuthorName
    {
        get
        {
            var name = Get().AuthorName.Trim();
            return name.Length > 0 ? name : Environment.UserName is { Length: > 0 } user ? user : "Lektorat";
        }
    }

    /// <summary>Changes general settings (not the cloud connection: <see cref="SyncService"/>).</summary>
    public static AppSettings Update(Func<AppSettings, AppSettings> change)
    {
        AccessPolicy.EnsureConfigurationEditable();
        var current = SettingsStore.Read();
        var next = change(current) with { Cloud = current.Cloud };
        next = next with { WebAddress = NormalizeWebAddress(next.WebAddress), AuthorName = next.AuthorName.Trim() };
        Validate(next);
        return Save(_ => next);
    }

    /// <summary>Things the app remembers by itself (window, panels, the open project and document): no configuration lock.</summary>
    public static AppSettings Remember(Func<AppSettings, AppSettings> change)
    {
        var current = SettingsStore.Read();
        var next = change(current);
        return Save(_ => current with
        {
            WindowWidth = Math.Clamp(next.WindowWidth, 720, 4000),
            WindowHeight = Math.Clamp(next.WindowHeight, 480, 3000),
            SidePanelWidth = Math.Clamp(next.SidePanelWidth, 240, 700),
            IsSidePanelShown = next.IsSidePanelShown,
            IsSidebarCollapsed = next.IsSidebarCollapsed,
            LastProjectId = next.LastProjectId,
            LastDocumentByProject = next.LastDocumentByProject,
            SampleOffered = next.SampleOffered,
            ChangeMarking = Enum.IsDefined(next.ChangeMarking) ? next.ChangeMarking : current.ChangeMarking,
        });
    }

    /// <summary>Remembers the document that is open in a project (opened again with the project).</summary>
    public static void RememberDocument(Guid projectId, Guid documentId) => Remember(settings =>
    {
        var documents = new Dictionary<Guid, Guid>(settings.LastDocumentByProject) { [projectId] = documentId };
        return settings with { LastProjectId = projectId, LastDocumentByProject = documents };
    });

    /// <summary>
    /// The address of the web app as it is stored: http(s) ("https://" when it is missing), no trailing slash, no query; "" stays "" (not used).
    /// A BusinessException at <see cref="AppSettings.WebAddress"/> when it is no web address.
    /// </summary>
    public static string NormalizeWebAddress(string? address)
    {
        var text = (address ?? "").Trim();
        if (text.Length == 0)
        {
            return "";
        }

        if (!text.Contains("://", StringComparison.Ordinal))
        {
            text = "https://" + text;
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) || uri.Host.Length == 0)
        {
            throw new BusinessException("Das ist keine gültige Adresse (z. B. https://lektorat.example.com).", nameof(AppSettings.WebAddress));
        }

        return uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
    }

    /// <summary>The cloud part (only <see cref="SyncService"/>).</summary>
    internal static AppSettings UpdateCloud(Func<CloudSettings, CloudSettings> change) =>
        Save(settings => settings with { Cloud = change(settings.Cloud) });

    private static AppSettings Save(Func<AppSettings, AppSettings> change)
    {
        var saved = SettingsStore.Update(change);
        Changed?.Invoke(null, saved);
        return saved;
    }

    private static void Validate(AppSettings settings)
    {
        if (!Enum.IsDefined(settings.Theme) || !Enum.IsDefined(settings.EditorFont) || !Enum.IsDefined(settings.ChangeMarking))
        {
            throw new BusinessException("Diese Auswahl gibt es nicht.");
        }

        if (!AppSettings.FontSizeChoices.Contains(settings.EditorFontSize))
        {
            throw new BusinessException("Diese Schriftgröße gibt es nicht.", nameof(AppSettings.EditorFontSize));
        }

        if (!AppSettings.LineSpacingChoices.Contains(settings.LineSpacing))
        {
            throw new BusinessException("Diesen Zeilenabstand gibt es nicht.", nameof(AppSettings.LineSpacing));
        }

        if (!AppSettings.TextWidthChoices.Contains(settings.TextWidth))
        {
            throw new BusinessException("Diese Textbreite gibt es nicht.", nameof(AppSettings.TextWidth));
        }

        if (!AppSettings.AutosaveChoices.Contains(settings.AutosaveSeconds))
        {
            throw new BusinessException("Diese Wartezeit gibt es nicht.", nameof(AppSettings.AutosaveSeconds));
        }

        if (settings.AuthorName.Length > MaxAuthorNameLength)
        {
            throw new BusinessException($"Der Name ist zu lang (höchstens {MaxAuthorNameLength} Zeichen).", nameof(AppSettings.AuthorName));
        }

        var known = ProofCheck.Rules.Select(rule => rule.Id).ToHashSet(StringComparer.Ordinal);
        if (settings.DisabledCheckRules.Any(id => !known.Contains(id)))
        {
            throw new BusinessException("Diese Regel gibt es nicht.", nameof(AppSettings.DisabledCheckRules));
        }
    }
}
