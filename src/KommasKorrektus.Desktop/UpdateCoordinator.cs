using Avalonia.Threading;
using KommasKorrektus.Desktop.Core.Business;
using KommasKorrektus.Desktop.Core.Infrastructure;

namespace KommasKorrektus.Desktop;

/// <summary>
/// When to look for updates and what to do with one: check shortly after start and every 6 hours (when enabled),
/// install on its own with "full auto update", otherwise only point to it (tray, settings). A full auto update never restarts KommasKorrektus
/// under the hands of an author: while the window is open and was used in the last minutes, it waits and tries again later.
/// </summary>
internal static class UpdateCoordinator
{
    private static readonly DispatcherTimer Timer = new() { Interval = UpdateService.CheckInterval };

    /// <summary>How long the window has to be left alone before a full auto update installs while it is open.</summary>
    private static readonly TimeSpan QuietTime = TimeSpan.FromMinutes(10);

    /// <summary>Raised on the UI thread with the newest result.</summary>
    public static event EventHandler<UpdateCheckResult>? Checked;

    public static void Start()
    {
        if (!UpdateService.CanUpdate)
        {
            return;
        }

        Timer.Tick += async (_, _) => await CheckInBackgroundAsync();
        Timer.Start();

        // The first check waits a bit: the sign-in has more important things to do.
        DispatcherTimer.RunOnce(() => _ = CheckInBackgroundAsync(), TimeSpan.FromSeconds(45));
    }

    public static async Task<UpdateCheckResult> CheckAsync()
    {
        var result = await UpdateService.CheckAsync();
        Checked?.Invoke(null, result);
        return result;
    }

    /// <summary>
    /// Downloads and starts the installation, then ends KommasKorrektus; the update starts it again - with its window when the update was asked
    /// for there (<paramref name="showWindow"/>) or the window was open, else quietly in the tray (with "Anwendung ins Tray minimieren" off
    /// always with its window: App).
    /// </summary>
    public static async Task InstallAsync(UpdateManifest manifest, IProgress<double>? progress = null, bool showWindow = false)
    {
        await UpdateService.DownloadAndStartInstallerAsync(manifest, progress, showWindowAfter: showWindow || App.Instance.IsMainWindowShown);
        App.Instance.ExitApplication();
    }

    private static async Task CheckInBackgroundAsync()
    {
        // The new version could not start while the display of a Mac sleeps: the update waits for it, and this one works through the night.
        if (MatDesktop.MatDisplay.PostponeUntilOn(CheckInBackgroundAsync))
        {
            return;
        }

        var settings = SettingsService.Get();
        if (!settings.CheckForUpdates)
        {
            return;
        }

        try
        {
            var result = await CheckAsync();
            if (result is { IsUpdateAvailable: true, Manifest: { } manifest } && settings.InstallUpdatesAutomatically && UpdateService.MayInstallAutomatically(manifest))
            {
                if (App.Instance.IsMainWindowShown && App.Instance.MainWindow is { } window && DateTime.UtcNow - window.LastActivity < QuietTime)
                {
                    // somebody is writing: the update waits until the window has been quiet for a while (or is hidden)
                    Log.Info($"Full auto update: {manifest.Version} waits while the window is in use");
                    DispatcherTimer.RunOnce(() => _ = CheckInBackgroundAsync(), QuietTime);
                    return;
                }

                Log.Info($"Full auto update: installing {manifest.Version}");
                await InstallAsync(manifest);
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or Core.Models.BusinessException)
        {
            Log.Warning($"Automatic update failed: {exception.Message}");
        }
    }
}
