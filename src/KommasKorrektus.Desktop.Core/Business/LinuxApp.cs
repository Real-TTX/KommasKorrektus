// LinuxApp 1 – a copy from MatLauncher tools/linux/LinuxApp.cs (docs/LINUX.md); the same in every app, only the namespace differs
using System.Diagnostics;
using System.Formats.Tar;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;

namespace KommasKorrektus.Desktop.Core.Business;

/// <summary>
/// Linux: the app lives in ~/.local/opt/&lt;program&gt;, put there without root by the install.sh of its own package (tar.gz) – by hand, by
/// MatLauncher and by the app's own update alike. linux-app.json beside the program says which app and version it is.
/// Here: the update of the running app, its autostart entry and its secrets (the keyring of the desktop, libsecret).
/// </summary>
internal static class LinuxApp
{
    /// <summary>The file beside the program that install.sh and MatLauncher know the app by.</summary>
    public const string InfoFile = "linux-app.json";

    /// <summary>The folder this process runs from when it is an installed package, else null (a development run).</summary>
    public static string? Current =>
        OperatingSystem.IsLinux() && Path.GetDirectoryName(Environment.ProcessPath) is { Length: > 0 } folder && File.Exists(Path.Combine(folder, InfoFile))
            ? folder
            : null;

    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    // ---------------------------------------------------------------- autostart

    /// <summary>~/.config/autostart/&lt;name&gt;.desktop: every desktop starts it at sign-in.</summary>
    public static string AutostartFile(string name)
    {
        var config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        return Path.Combine(string.IsNullOrEmpty(config) ? Path.Combine(Home, ".config") : config, "autostart", name + ".desktop");
    }

    public static void WriteAutostart(string name, string executable, string arguments)
    {
        var file = AutostartFile(name);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, AutostartEntry(name, executable, arguments));
    }

    public static void RemoveAutostart(string name)
    {
        var file = AutostartFile(name);
        if (File.Exists(file))
        {
            File.Delete(file);
        }
    }

    internal static string AutostartEntry(string name, string executable, string arguments) =>
        "[Desktop Entry]\nType=Application\n" +
        $"Name={name}\nExec={QuoteExec(executable)} {arguments}\nIcon={Path.GetFileName(executable).ToLowerInvariant()}\n" +
        "Terminal=false\nX-GNOME-Autostart-enabled=true\n";

    /// <summary>A path as the Exec key wants it: in quotes, with its special characters escaped and % doubled.</summary>
    internal static string QuoteExec(string path) =>
        "\"" + path.Replace("\\", "\\\\\\\\").Replace("\"", "\\\\\"").Replace("`", "\\\\`").Replace("$", "\\\\$").Replace("%", "%%") + "\"";

    // ---------------------------------------------------------------- update

    /// <summary>
    /// Unpacks the checked package and leaves a script behind that waits for the end of this process, runs the package's install.sh (which
    /// keeps the old version when it fails) and starts the app again with <paramref name="arguments"/> (null: it stays ended). The caller ends the app right afterwards.
    /// </summary>
    [SupportedOSPlatform("linux")]
    public static void StartReplacement(string packageFile, string workFolder, string logFile, string? arguments)
    {
        var folder = Current ?? throw new InvalidOperationException(Text("Nur die installierte App kann sich aktualisieren.", "Only the installed app can update itself."));
        var package = Unpack(packageFile, Path.Combine(workFolder, "unpacked"));
        if (ReadInfo(package)?.Id is not { } id || id != ReadInfo(folder)?.Id)
        {
            throw new InvalidOperationException(Text("Das Paket enthält eine andere App.", "The package holds another app."));
        }

        Directory.CreateDirectory(Path.GetDirectoryName(logFile)!);
        var script = Path.Combine(workFolder, "replace-app.sh");
        File.WriteAllText(script, ReplacementScript(Environment.ProcessId, package, Environment.ProcessPath!, logFile, arguments));
        using var shell = Process.Start(new ProcessStartInfo("setsid") { ArgumentList = { "-f", "/bin/sh", script }, UseShellExecute = false })!;
        shell.WaitForExit();
        if (shell.ExitCode != 0)
        {
            throw new InvalidOperationException(Text("Das Update konnte nicht gestartet werden.", "The update could not be started."));
        }
    }

    internal static string ReplacementScript(int processId, string package, string executable, string logFile, string? arguments) =>
        $"""
        #!/bin/sh
        # Written by the app: installs the unpacked update once the app has ended, then starts it again.
        exec </dev/null >>{Quote(logFile)} 2>&1
        while kill -0 {processId} 2>/dev/null; do sleep 0.5; done
        if /bin/sh {Quote(package + "/install.sh")}; then
          echo "$(date) update installed"
        else
          echo "$(date) update failed, previous version kept"
        fi
        {(arguments is null ? "exit 0" : $"exec {Quote(executable)} {arguments}")}

        """.Replace("\r\n", "\n");

    /// <summary>Unpacks a package (one folder in a tar.gz; .NET refuses entries that leave the target) and returns that folder.</summary>
    public static string Unpack(string packageFile, string work)
    {
        if (Directory.Exists(work))
        {
            Directory.Delete(work, recursive: true);
        }

        Directory.CreateDirectory(work);
        using (var file = File.OpenRead(packageFile))
        using (var gzip = new GZipStream(file, CompressionMode.Decompress))
        {
            TarFile.ExtractToDirectory(gzip, work, overwriteFiles: false);
        }

        var folders = Directory.GetDirectories(work);
        return folders.Length == 1 && File.Exists(Path.Combine(folders[0], InfoFile)) && File.Exists(Path.Combine(folders[0], "install.sh"))
            ? folders[0]
            : throw new InvalidDataException(Text("Das Paket ist kein Linux-Paket dieser App.", "The package is no Linux package of this app."));
    }

    /// <summary>What linux-app.json in <paramref name="folder"/> says, or null.</summary>
    public static (string Id, string Version, string Executable)? ReadInfo(string folder)
    {
        try
        {
            var file = Path.Combine(folder, InfoFile);
            if (!File.Exists(file))
            {
                return null;
            }

            using var document = JsonDocument.Parse(File.ReadAllText(file));
            var root = document.RootElement;
            return root.GetProperty("id").GetString() is { Length: > 0 } id && root.GetProperty("executable").GetString() is { Length: > 0 } executable
                ? (id, root.GetProperty("version").GetString() ?? "", executable)
                : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return null;
        }
    }

    private static string Quote(string value) => "'" + value.Replace("'", "'\\''") + "'";

    private static string Text(string german, string english) => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "de" ? german : english;

    // ---------------------------------------------------------------- trash

    /// <summary>
    /// Moves a file or folder to the trash of the desktop (freedesktop.org: ~/.local/share/Trash, for other disks "gio trash"). False: there is
    /// no trash for it, it is still where it was.
    /// </summary>
    [SupportedOSPlatform("linux")]
    public static bool MoveToTrash(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var isFolder = Directory.Exists(full);
        if (!isFolder && !File.Exists(full))
        {
            return false;
        }

        var data = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        var trash = Path.Combine(string.IsNullOrEmpty(data) ? Path.Combine(Home, ".local", "share") : data, "Trash");
        try
        {
            const UnixFileMode own = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            Directory.CreateDirectory(Path.Combine(trash, "files"), own);
            Directory.CreateDirectory(Path.Combine(trash, "info"), own);
            for (var number = 1; ; number++)
            {
                var name = number == 1 ? Path.GetFileName(full) : $"{Path.GetFileNameWithoutExtension(full)}.{number}{Path.GetExtension(full)}";
                var info = Path.Combine(trash, "info", name + ".trashinfo");
                var target = Path.Combine(trash, "files", name);
                if (File.Exists(info) || File.Exists(target) || Directory.Exists(target))
                {
                    continue;
                }

                using (var writer = new StreamWriter(new FileStream(info, FileMode.CreateNew)))
                {
                    writer.Write($"[Trash Info]\nPath={string.Join('/', full.Split('/').Select(Uri.EscapeDataString))}\nDeletionDate={DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)}\n");
                }

                // rename(2) only: a File.Move to another disk would copy, that is for gio
                if (rename(full, target) == 0)
                {
                    return true;
                }

                File.Delete(info);
                break;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // the trash of the home folder cannot be used: gio may know another one
        }

        try
        {
            using var gio = Process.Start(new ProcessStartInfo("gio") { ArgumentList = { "trash", "--", full }, UseShellExecute = false, RedirectStandardError = true })!;
            gio.StandardError.ReadToEnd();
            gio.WaitForExit();
            return gio.ExitCode == 0 && !File.Exists(full) && !Directory.Exists(full);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int rename([MarshalAs(UnmanagedType.LPUTF8Str)] string from, [MarshalAs(UnmanagedType.LPUTF8Str)] string to);

    // ---------------------------------------------------------------- terminal

    /// <summary>
    /// Starts a command in a terminal window of the desktop (no command: the shell). The Debian alternative first, then the usual programs;
    /// they differ in how the command follows.
    /// </summary>
    [SupportedOSPlatform("linux")]
    public static void StartTerminal(string? folder, params string[] command)
    {
        foreach (var (program, separator) in new[] { ("x-terminal-emulator", "-e"), ("gnome-terminal", "--"), ("ptyxis", "--"), ("kgx", "-e"), ("konsole", "-e"), ("xfce4-terminal", "-x"), ("kitty", ""), ("alacritty", "-e"), ("foot", ""), ("xterm", "-e") })
        {
            var start = new ProcessStartInfo(program) { UseShellExecute = false, WorkingDirectory = folder ?? Home };
            if (command.Length > 0 && separator.Length > 0)
            {
                start.ArgumentList.Add(separator);
            }

            foreach (var argument in command)
            {
                start.ArgumentList.Add(argument);
            }

            try
            {
                Process.Start(start)?.Dispose();
                return;
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // not installed: the next one
            }
        }

        throw new InvalidOperationException(Text("Kein Terminal gefunden.", "No terminal was found."));
    }

    // ---------------------------------------------------------------- secrets

    /// <summary>
    /// Keeps a secret in the keyring of the desktop (GNOME Keyring, KWallet, KeePassXC: libsecret). On a computer without one it goes into a
    /// file only this user can read (0600), like ssh keeps its keys. Never into the settings, never into a log.
    /// </summary>
    [SupportedOSPlatform("linux")]
    public static void SaveSecret(string service, string account, string secret)
    {
        var file = SecretFile(service, account);
        if (Keyring(() => LibSecret.Store(service, account, secret)))
        {
            if (File.Exists(file)) // from a time without a keyring; usually not even the folder is there, and then File.Delete throws
            {
                File.Delete(file);
            }

            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(file)!, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.Delete(file);
        using var stream = new FileStream(file, new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
        });
        using var writer = new StreamWriter(stream);
        writer.Write(secret);
    }

    [SupportedOSPlatform("linux")]
    public static string? ReadSecret(string service, string account)
    {
        var file = SecretFile(service, account);
        if (File.Exists(file))
        {
            return File.ReadAllText(file);
        }

        string? secret = null;
        Keyring(() => (secret = LibSecret.Lookup(service, account)) is not null);
        return string.IsNullOrEmpty(secret) ? null : secret;
    }

    [SupportedOSPlatform("linux")]
    public static void DeleteSecret(string service, string account)
    {
        var file = SecretFile(service, account);
        if (File.Exists(file))
        {
            File.Delete(file);
        }

        Keyring(() => LibSecret.Clear(service, account));
    }

    private static string SecretFile(string service, string account)
    {
        var data = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        var name = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(service + "\n" + account)));
        return Path.Combine(string.IsNullOrEmpty(data) ? Path.Combine(Home, ".local", "share") : data, "Thix", "secrets", name);
    }

    /// <summary>A locked keyring asks for its password: the call waits for the person, but not for ever. False: no keyring here.</summary>
    private static bool Keyring(Func<bool> call)
    {
        var work = Task.Run(() =>
        {
            try
            {
                return call();
            }
            catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
            {
                return false;
            }
        });
        return work.Wait(TimeSpan.FromSeconds(60)) && work.Result;
    }

    /// <summary>The few calls of libsecret-1 (the variants with a hash table: the usual ones have variable arguments, which .NET cannot call).</summary>
    private static class LibSecret
    {
        private const string Secret = "libsecret-1.so.0";
        private const string Glib = "libglib-2.0.so.0";

        public static bool Store(string service, string account, string secret) => With(service, account, (schema, attributes) =>
        {
            var stored = secret_password_storev_sync(schema, attributes, null, service, secret, 0, out var error);
            Free(error);
            return stored != 0 && error == 0;
        });

        public static string? Lookup(string service, string account) => With(service, account, (schema, attributes) =>
        {
            var found = secret_password_lookupv_sync(schema, attributes, 0, out var error);
            Free(error);
            if (found == 0)
            {
                return null;
            }

            var text = Marshal.PtrToStringUTF8(found);
            secret_password_free(found);
            return text;
        });

        public static bool Clear(string service, string account) => With(service, account, (schema, attributes) =>
        {
            var cleared = secret_password_clearv_sync(schema, attributes, 0, out var error);
            Free(error);
            return cleared != 0;
        });

        private static void Free(nint error)
        {
            if (error != 0)
            {
                g_error_free(error);
            }
        }

        private static T With<T>(string service, string account, Func<nint, nint, T> call)
        {
            var strings = new[] { "info.schmoldt.thix", "service", "account", service, account }.Select(Marshal.StringToCoTaskMemUTF8).ToArray();
            // SecretSchema (64 bit): name, flags, 32 attributes of { name, type (0 = string) }, reserved fields
            var schema = Marshal.AllocCoTaskMem(1024);
            var glib = NativeLibrary.Load(Glib);
            nint table = 0;
            try
            {
                Marshal.Copy(new byte[1024], 0, schema, 1024);
                Marshal.WriteIntPtr(schema, 0, strings[0]);
                Marshal.WriteIntPtr(schema, 16, strings[1]);
                Marshal.WriteIntPtr(schema, 32, strings[2]);
                table = g_hash_table_new(NativeLibrary.GetExport(glib, "g_str_hash"), NativeLibrary.GetExport(glib, "g_str_equal"));
                g_hash_table_insert(table, strings[1], strings[3]);
                g_hash_table_insert(table, strings[2], strings[4]);
                return call(schema, table);
            }
            finally
            {
                if (table != 0)
                {
                    g_hash_table_unref(table);
                }

                Marshal.FreeCoTaskMem(schema);
                foreach (var text in strings)
                {
                    Marshal.FreeCoTaskMem(text);
                }
            }
        }

        [DllImport(Glib)]
        private static extern nint g_hash_table_new(nint hash, nint equal);

        [DllImport(Glib)]
        private static extern int g_hash_table_insert(nint table, nint key, nint value);

        [DllImport(Glib)]
        private static extern void g_hash_table_unref(nint table);

        [DllImport(Glib)]
        private static extern void g_error_free(nint error);

        [DllImport(Secret)]
        private static extern int secret_password_storev_sync(nint schema, nint attributes, [MarshalAs(UnmanagedType.LPUTF8Str)] string? collection,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string label, [MarshalAs(UnmanagedType.LPUTF8Str)] string password, nint cancellable, out nint error);

        [DllImport(Secret)]
        private static extern nint secret_password_lookupv_sync(nint schema, nint attributes, nint cancellable, out nint error);

        [DllImport(Secret)]
        private static extern int secret_password_clearv_sync(nint schema, nint attributes, nint cancellable, out nint error);

        [DllImport(Secret)]
        private static extern void secret_password_free(nint password);
    }
}
