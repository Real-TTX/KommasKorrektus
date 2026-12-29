using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using KommasKorrektus.Desktop.Core.Infrastructure;
using KommasKorrektus.Desktop.Core.Models;

namespace KommasKorrektus.Desktop.Core.Business;

/// <summary>
/// macOS: KommasKorrektus is an app bundle (KommasKorrektus.app, usually in /Applications). There is no setup - the user drags
/// the app from the disk image into "Programme" and removes it by moving it to the bin.
/// An update replaces the whole bundle: the downloaded zip is unpacked with ditto, and a short shell script waits until
/// KommasKorrektus has ended, swaps the bundles (the old one comes back if that fails) and opens KommasKorrektus in the tray again.
/// </summary>
public static class MacAppBundle
{
    /// <summary>The bundle this process runs from (…/KommasKorrektus.app/Contents/MacOS/KommasKorrektus), or null.</summary>
    public static string? Current => BundleOf(Environment.ProcessPath);

    internal static string? BundleOf(string? executablePath)
    {
        var macOsFolder = Path.GetDirectoryName(executablePath ?? "");
        var contents = Path.GetDirectoryName(macOsFolder ?? "");
        var bundle = Path.GetDirectoryName(contents ?? "");
        return bundle is not null && bundle.EndsWith(".app", StringComparison.OrdinalIgnoreCase) &&
               string.Equals(Path.GetFileName(macOsFolder), "MacOS", StringComparison.Ordinal) &&
               string.Equals(Path.GetFileName(contents), "Contents", StringComparison.Ordinal)
            ? bundle
            : null;
    }

    /// <summary>
    /// Whether this person may replace the bundle: its folder and the bundle itself are writable. Not so for an app an administrator installed for a standard
    /// user, one started from the disk image, and one macOS runs from a read-only copy (a download that was never moved).
    /// </summary>
    internal static bool CanReplace(string? bundle, Func<string, bool> isWritable) =>
        bundle is not null && Path.GetDirectoryName(bundle) is { Length: > 0 } folder && isWritable(folder) && isWritable(bundle);

    /// <summary>What the system answers for this person: rights, access lists and read-only volumes. Nothing is written to find out.</summary>
    [SupportedOSPlatform("macos")]
    internal static bool IsWritable(string path) => Access(path, WriteAccess) == 0;

    [SupportedOSPlatform("macos")]
    internal static void StartReplacement(string zipFile)
    {
        var bundle = Current ?? throw new BusinessException("Nur die installierte KommasKorrektus.app kann sich aktualisieren.");
        var unpacked = Path.Combine(AppPaths.UpdateDirectory, "unpacked");
        if (Directory.Exists(unpacked))
        {
            Directory.Delete(unpacked, recursive: true);
        }

        Run("/usr/bin/ditto", "-x", "-k", zipFile, unpacked);
        var newBundle = Directory.GetDirectories(unpacked, "*.app").FirstOrDefault()
                        ?? throw new BusinessException("Das Update enthält keine KommasKorrektus.app.");

        var script = Path.Combine(AppPaths.UpdateDirectory, "replace-app.sh");
        File.WriteAllText(script, ReplacementScript(Environment.ProcessId, bundle, newBundle, Path.Combine(AppPaths.LogDirectory, "update.log")));
        Log.Info($"Replacing {bundle} after the exit of process {Environment.ProcessId}");
        StartDetached(script);
    }

    /// <summary>The script that swaps the bundles. Paths are passed as single-quoted shell words.</summary>
    internal static string ReplacementScript(int processId, string bundle, string newBundle, string logFile) => $"""
        #!/bin/sh
        # Written by KommasKorrektus: replaces the app bundle once KommasKorrektus has ended.
        BUNDLE={Quote(bundle)}
        NEW={Quote(newBundle)}
        LOG={Quote(logFile)}
        while kill -0 {processId} 2>/dev/null; do sleep 0.5; done
        rm -rf "$BUNDLE.old"
        if mv "$BUNDLE" "$BUNDLE.old" && mv "$NEW" "$BUNDLE"; then
          rm -rf "$BUNDLE.old"
          echo "$(date) update installed" >> "$LOG"
        else
          [ -d "$BUNDLE" ] || mv "$BUNDLE.old" "$BUNDLE"
          echo "$(date) update failed, previous version kept" >> "$LOG"
        fi
        xattr -dr com.apple.quarantine "$BUNDLE" 2>/dev/null
        open "$BUNDLE" --args --tray

        """;

    /// <summary>
    /// Starts the script so that it outlives KommasKorrektus. macOS ends what a program leaves behind: started at sign-in, KommasKorrektus is the job of a LaunchAgent, and
    /// launchd kills the rest of its process group (the update was never installed and KommasKorrektus stayed away until the next sign-in); after a program
    /// of the Dock the login window sends SIGTERM about a second later. So the script gets a process group of its own ("set -m"; bash by name: dash and zsh
    /// cannot do that without a terminal) and ignores SIGTERM. When the shell has ended, the script is on its own.
    /// </summary>
    internal static void StartDetached(string script)
    {
        using var shell = Process.Start(new ProcessStartInfo("/bin/bash")
        {
            ArgumentList = { "-c", "trap '' TERM; set -m; /bin/sh \"$1\" </dev/null >/dev/null 2>&1 &", "bash", script },
            UseShellExecute = false,
        })!;
        shell.WaitForExit();
    }

    private const int WriteAccess = 2; // W_OK

    [DllImport("libc", EntryPoint = "access")]
    private static extern int Access([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int mode);

    internal static string Quote(string value) => "'" + value.Replace("'", "'\\''") + "'";

    private static void Run(string program, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo(program) { UseShellExecute = false, RedirectStandardError = true };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)!;
        var errors = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new BusinessException($"Das Update konnte nicht entpackt werden: {errors.Trim()}");
        }
    }
}
