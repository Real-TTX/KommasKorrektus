using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using KommasKorrektus.Desktop.Core.Business;

namespace KommasKorrektus.Desktop;

/// <summary>
/// "Anwendung ins Tray minimieren" (<see cref="Core.Models.AppSettings.MinimizeToTray"/>, installer.json, Einstellungen › Allgemein). On:
/// the icon in the tray (macOS: the menu bar), closing the window only hides it, a start in the background (autostart, "--tray") stays in
/// the tray, and on macOS the Dock shows KommasKorrektus only while its window is open. Off (the default): no tray icon, closing the window ends
/// KommasKorrektus, every start shows the window, and on macOS it is an ordinary app in the Dock.
/// </summary>
internal static class TrayBehavior
{
    /// <summary>The words of the option – the same in Einstellungen, the setup and ThixLauncher's install dialog.</summary>
    public const string Title = "Anwendung ins Tray minimieren";

    /// <summary>The setting as it is stored.</summary>
    public static bool MinimizeToTray => SettingsService.Get().MinimizeToTray;

    /// <summary>What the option does on this system.</summary>
    public static string Description => OperatingSystem.IsMacOS()
        ? "Beim Schließen läuft KommasKorrektus in der Menüleiste weiter, ohne Symbol im Dock – aus: Schließen beendet KommasKorrektus"
        : "Beim Schließen läuft KommasKorrektus im Infobereich der Taskleiste weiter – aus: kein Symbol dort, Schließen beendet KommasKorrektus";

    /// <summary>Shows or hides the tray icon as the setting says (at start and after every change in Einstellungen).</summary>
    public static void ApplyTrayIcon()
    {
        var visible = MinimizeToTray;
        if (Application.Current is { } application && Avalonia.Controls.TrayIcon.GetIcons(application) is { } icons)
        {
            foreach (var icon in icons)
            {
                icon.IsVisible = visible;
            }
        }
    }

    /// <summary>macOS: in the Dock while the window is shown – or always, when KommasKorrektus does not live in the menu bar.</summary>
    public static void ApplyDock(bool windowShown)
    {
        // only in the running app: the headless tests and the snapshots have no Dock
        if (OperatingSystem.IsMacOS() && Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime)
        {
            MacDock.Show(windowShown || !MinimizeToTray);
        }
    }

    /// <summary>The Dock icon of this process (NSApplication's activation policy: regular with a Dock icon, accessory without).</summary>
    [SupportedOSPlatform("macos")]
    private static class MacDock
    {
        private const string ObjC = "/usr/lib/libobjc.A.dylib";
        private const long Regular = 0;
        private const long Accessory = 1;

        public static void Show(bool inDock)
        {
            try
            {
                var application = Send(GetClass("NSApplication"), Selector("sharedApplication"));
                if (application == IntPtr.Zero)
                {
                    return;
                }

                SendLong(application, Selector("setActivationPolicy:"), inDock ? Regular : Accessory);
                if (inDock)
                {
                    SendBool(application, Selector("activateIgnoringOtherApps:"), true);
                }
            }
            catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
            {
                Core.Infrastructure.Log.Warning($"The Dock icon could not be changed: {exception.Message}");
            }
        }

        [DllImport(ObjC, EntryPoint = "objc_getClass")]
        private static extern IntPtr GetClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

        [DllImport(ObjC, EntryPoint = "sel_registerName")]
        private static extern IntPtr Selector([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

        [DllImport(ObjC, EntryPoint = "objc_msgSend")]
        private static extern IntPtr Send(IntPtr receiver, IntPtr selector);

        [DllImport(ObjC, EntryPoint = "objc_msgSend")]
        [return: MarshalAs(UnmanagedType.I1)]
        private static extern bool SendLong(IntPtr receiver, IntPtr selector, long value);

        [DllImport(ObjC, EntryPoint = "objc_msgSend")]
        private static extern void SendBool(IntPtr receiver, IntPtr selector, [MarshalAs(UnmanagedType.I1)] bool value);
    }
}
