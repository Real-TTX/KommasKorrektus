// LauncherLink 1 – a copy from MatLauncher tools/app-side/LauncherLink.cs (docs/MANAGED-APPS.md); the same in every app, only the namespace differs
using System.Diagnostics;
using System.Text.Json;

namespace KommasKorrektus.Desktop.Core.Business;

/// <summary>
/// Whether MatLauncher keeps this app up to date (MatLauncher docs/MANAGED-APPS.md). The launcher leaves one file per app it installed in
/// %LOCALAPPDATA%\Thix\MatLauncher\managed (macOS: ~/Library/Application Support/Thix/MatLauncher/managed); the app is managed while one of them
/// names its own program (the exe; on macOS the bundle it runs from) and a launcher that exists. Then its own updater stands down
/// (<c>UpdateService.CanUpdate</c>) and Einstellungen › Updates offers <see cref="ShowInLauncher"/>. Without such a file – downloaded directly, the
/// launcher gone, a file of another format – the app updates itself as before. Never throws.
/// </summary>
public static class LauncherLink
{
    /// <summary>The only format this copy takes.</summary>
    public const int Format = 1;

    private static readonly object Gate = new();
    private static (DateTime At, Entry? Value)? _cache;

    /// <summary>The folder of the launcher's files; tests set one of their own.</summary>
    public static string Folder { get; set; } = DefaultFolder();

    /// <summary>The program of this process as the launcher names it (tests: another; null: <see cref="Environment.ProcessPath"/>).</summary>
    public static string? ProcessPathForTests { get; set; }

    /// <summary>%LOCALAPPDATA%\Thix\MatLauncher\managed on Windows, ~/Library/Application Support/Thix/MatLauncher/managed on macOS.</summary>
    public static string DefaultFolder() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
            "Thix", "MatLauncher", "managed");

    /// <summary>MatLauncher installed this app and keeps it up to date: the app does not update itself.</summary>
    public static bool IsManaged => Find() is not null;

    /// <summary>The app's id in the launcher's catalog while it is managed ("thixclip"), else null.</summary>
    public static string? AppId => Find()?.App;

    /// <summary>Opens the app's page in MatLauncher (a running launcher shows it); false when the app is not managed or the launcher did not start.</summary>
    public static bool ShowInLauncher()
    {
        if (Find() is not { } entry)
        {
            return false;
        }

        try
        {
            var start = new ProcessStartInfo(entry.Launcher) { UseShellExecute = false };
            start.ArgumentList.Add("--show-app");
            start.ArgumentList.Add(entry.App);
            using var process = Process.Start(start);
            return process is not null;
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return false;
        }
    }

    /// <summary>Forgets what was read (tests; the launcher's files are read again at most every 30 seconds).</summary>
    public static void Forget()
    {
        lock (Gate)
        {
            _cache = null;
        }
    }

    private sealed record Entry(string App, string Launcher);

    private static Entry? Find()
    {
        lock (Gate)
        {
            if (_cache is { } cache && DateTime.UtcNow - cache.At < TimeSpan.FromSeconds(30))
            {
                return cache.Value;
            }

            var value = Search();
            _cache = (DateTime.UtcNow, value);
            return value;
        }
    }

    private static Entry? Search()
    {
        try
        {
            var self = ProcessPathForTests ?? Environment.ProcessPath;
            if (string.IsNullOrEmpty(self) || !Directory.Exists(Folder))
            {
                return null;
            }

            foreach (var file in Directory.EnumerateFiles(Folder, "*.json"))
            {
                if (Read(file) is { } entry && IsThis(entry.Executable, self) && File.Exists(entry.Launcher))
                {
                    return new Entry(entry.App, entry.Launcher);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
        }

        return null;
    }

    private static (string App, string Launcher, string Executable)? Read(string file)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(file));
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("format", out var format) || format.ValueKind != JsonValueKind.Number || !format.TryGetInt32(out var number) || number != Format
                || !root.TryGetProperty("app", out var app) || app.ValueKind != JsonValueKind.String
                || !root.TryGetProperty("launcher", out var launcher) || launcher.ValueKind != JsonValueKind.String
                || !root.TryGetProperty("executable", out var executable) || executable.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            var id = app.GetString()!;
            return id.Length is > 0 and <= 64 && id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')
                   && launcher.GetString() is { Length: > 0 } launcherPath && executable.GetString() is { Length: > 0 } executablePath
                ? (id, launcherPath, executablePath)
                : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>The file names this process: the same exe (Windows, case ignored), or – macOS – the bundle this process runs from.</summary>
    private static bool IsThis(string executable, string self)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        try
        {
            var named = Path.GetFullPath(executable).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var own = Path.GetFullPath(self);
            return string.Equals(named, own, comparison)
                   || (named.EndsWith(".app", StringComparison.OrdinalIgnoreCase) && own.StartsWith(named + Path.DirectorySeparatorChar, comparison));
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }
}
