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
    /// file only this user can read (0600), like ssh keeps its keys. Never into the settings, never into a log. Waits for nobody: a closed keyring asks for its password
    /// and one that has to be made for a new one, but the app has its secret at once, in that file until the keyring takes it.
    /// </summary>
    [SupportedOSPlatform("linux")]
    public static void SaveSecret(string service, string account, string secret)
    {
        if (IsKept(service, account, out _) || Keyring(LibSecret.IsOpen) != true || Keyring(() => LibSecret.Store(service, account, secret)) != true)
        {
            Change(service, account, secret);
        }
    }

    /// <summary>
    /// The secret, or null. The keyring is closed when the computer signs in without a password: the desktop then asks for the one of the keyring, once in a run of
    /// the app. Null after that means "not opened" as long as <see cref="IsKeyringLocked"/>, not "not there": nobody is signed out then, and no key is made anew.
    /// A thread of its own waits here as long as the person needs: not while it holds a lock the window wants, too.
    /// </summary>
    [SupportedOSPlatform("linux")]
    public static string? ReadSecret(string service, string account)
    {
        if (IsKept(service, account, out var secret))
        {
            return string.IsNullOrEmpty(secret) ? null : secret;
        }

        var isOpen = IsOpenFor(service, account);
        if (IsKept(service, account, out secret)) // it may have been changed while the person was asked
        {
            return string.IsNullOrEmpty(secret) ? null : secret;
        }

        bool Look()
        {
            secret = LibSecret.Lookup(service, account);
            return true;
        }

        var answer = isOpen ? Keyring(Look) : null;
        if (answer == true || (answer == false && Environment.TickCount64 - StartOfTheApp > 60_000))
        {
            Unread.TryRemove(SecretFile(service, account), out _);
        }
        else // closed, no answer, or no keyring yet: some come a little later than the app when the computer signs in
        {
            Unread[SecretFile(service, account)] = Environment.TickCount64 + 10_000;
        }

        return string.IsNullOrEmpty(secret) ? null : secret;
    }

    private static readonly long StartOfTheApp = Environment.TickCount64;

    /// <summary>
    /// Secrets that could not be read a moment ago, by their file, and until when that counts. When the app then looks why it got none (<see cref="IsKeyringLocked"/>), the
    /// keyring may be open again, but nobody has said that the secret is not there.
    /// </summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> Unread = new();

    /// <summary>Waits for nobody either: a closed keyring asks for its password, and the secret is gone for this app at once.</summary>
    [SupportedOSPlatform("linux")]
    public static void DeleteSecret(string service, string account)
    {
        if (IsKept(service, account, out _) || Keyring(() => LibSecret.IsLockedAway(service, account)) != false)
        {
            Change(service, account, null);
        }
        else
        {
            Keyring(() => LibSecret.Clear(service, account));
        }
    }

    /// <summary>What this run of the app changed and the keyring does not know yet, because somebody has to open or make it first: by the file of the secret, null for a deleted one.</summary>
    private static readonly Dictionary<string, string?> Changes = [];

    /// <summary>What the secret is does not stand in the keyring: it waits for that, or there is none and it lies in its file.</summary>
    private static bool IsKept(string service, string account, out string? secret)
    {
        var file = SecretFile(service, account);
        lock (Changes)
        {
            if (Changes.TryGetValue(file, out secret))
            {
                return true;
            }

            secret = File.Exists(file) ? File.ReadAllText(file) : null;
            return secret is not null;
        }
    }

    /// <summary>For a keyring that is closed, has to be made or is not there. The file holds the secret until it is in the keyring, also when the app ends before.</summary>
    [SupportedOSPlatform("linux")]
    private static void Change(string service, string account, string? secret)
    {
        var file = SecretFile(service, account);
        lock (Changes)
        {
            WriteSecretFile(file, secret);
            var isOnItsWay = Changes.ContainsKey(file);
            Changes[file] = secret;
            if (!isOnItsWay)
            {
                Task.Factory.StartNew(() => BringIntoKeyring(service, account, file), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            }
        }
    }

    [SupportedOSPlatform("linux")]
    private static void BringIntoKeyring(string service, string account, string file)
    {
        while (true)
        {
            var isOpen = OpenKeyring();
            string? secret;
            lock (Changes)
            {
                secret = Changes[file];
            }

            var isThere = isOpen && Ask(() => secret is null ? LibSecret.Clear(service, account) : LibSecret.Store(service, account, secret)) == true;
            lock (Changes)
            {
                if (isOpen && Changes[file] != secret) // changed once more meanwhile
                {
                    continue;
                }

                if (isThere)
                {
                    WriteSecretFile(file, null);
                }

                Changes.Remove(file);
                return;
            }
        }
    }

    [SupportedOSPlatform("linux")]
    private static void WriteSecretFile(string file, string? secret)
    {
        if (File.Exists(file)) // usually not even its folder is there, and then File.Delete throws
        {
            File.Delete(file);
        }

        if (secret is null)
        {
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(file)!, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        using var stream = new FileStream(file, new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
        });
        using var writer = new StreamWriter(stream);
        writer.Write(secret);
    }

    private static string SecretFile(string service, string account)
    {
        var name = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(service + "\n" + account)));
        return Path.Combine(DataFolder, "Thix", "secrets", name);
    }

    private static string DataFolder => Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } folder ? folder : Path.Combine(Home, ".local", "share");

    private static readonly object QuestionGate = new();
    private static Task<bool?>? _question;
    private static bool _windowHasWaited;
    private static long _silentUntil;

    /// <summary>The keyring is closed or gives no answer, or was so when a secret was read a moment ago. False when it is open, and when there is none.</summary>
    [SupportedOSPlatform("linux")]
    public static bool IsKeyringLocked() => IsClosed() || IsUnread;

    [SupportedOSPlatform("linux")]
    private static bool IsClosed() => Keyring(LibSecret.IsLocked) ?? true;

    private static bool IsUnread => Unread.Values.Any(until => until > Environment.TickCount64);

    /// <summary>The secret is there, but in a closed keyring. Never asks: for a page, and for a form, where an empty field does not mean "forget it" then.</summary>
    [SupportedOSPlatform("linux")]
    public static bool IsSecretLocked(string service, string account) => !IsKept(service, account, out _) && Keyring(() => LibSecret.IsLockedAway(service, account)) != false;

    /// <summary>
    /// Before the thread of the window reads a secret: a closed keyring asks for its password, and the window goes on meanwhile. <see cref="ReadSecret"/> does not wait
    /// after that. Has ended already when the secret can be read, so nothing changes its order there. All who wait share one question: a list that is read again every
    /// few seconds costs no thread.
    /// </summary>
    [SupportedOSPlatform("linux")]
    public static Task UnlockAsync(string service, string account) => IsSecretLocked(service, account) ? AskForKeyring() : Task.CompletedTask;

    /// <summary>Asks for the password of the keyring only when it is needed for this secret. False: it stays closed, or gives no answer.</summary>
    [SupportedOSPlatform("linux")]
    private static bool IsOpenFor(string service, string account) => Keyring(() => LibSecret.IsLockedAway(service, account)) switch
    {
        true => OpenKeyring(),
        false => true,
        null => false,
    };

    /// <summary>
    /// For work that goes on by itself, a sync that got no secret: false when the keyring has none for it, else it waits until the keyring is open, or until <paramref name="stop"/>,
    /// and returns true: read it again. The desktop asks for the password (once in a run of the app); when the person does not give it, the keyring is opened for another
    /// program some day.
    /// </summary>
    [SupportedOSPlatform("linux")]
    public static async Task<bool> WaitForKeyringAsync(CancellationToken stop, Action? onLocked = null)
    {
        var isClosed = IsClosed();
        if (!isClosed && !IsUnread)
        {
            return false;
        }

        if (!stop.IsCancellationRequested)
        {
            onLocked?.Invoke();
        }

        if (!isClosed) // opened just now, or not there yet
        {
            await Task.WhenAny(Task.Delay(TimeSpan.FromSeconds(2), stop)).ConfigureAwait(false);
        }

        while (!stop.IsCancellationRequested && IsClosed())
        {
            var pause = Task.Delay(TimeSpan.FromSeconds(5), stop);
            await Task.WhenAny(AskForKeyring(), pause).ConfigureAwait(false);
            if (!pause.IsCompleted && IsClosed()) // a "no", or no answer
            {
                await Task.WhenAny(pause).ConfigureAwait(false);
            }
        }

        return true;
    }

    /// <summary>False: the keyring stays closed. A thread of its own waits for the person as long as it takes, the one of the window a minute, and only once.</summary>
    [SupportedOSPlatform("linux")]
    private static bool OpenKeyring()
    {
        if (!IsClosed())
        {
            return true;
        }

        var question = AskForKeyring();
        if (!IsWindow)
        {
            question.Wait();
        }
        else if (!_windowHasWaited)
        {
            _windowHasWaited = !question.Wait(TimeSpan.FromSeconds(60));
        }

        return question.IsCompleted && !IsClosed();
    }

    /// <summary>This is the thread of the window. It is 1, also before there is one.</summary>
    private static bool IsWindow => SynchronizationContext.Current is not null || Environment.CurrentManagedThreadId == 1;

    /// <summary>The question of the desktop for the password of the keyring: one for all who wait, and none after a "no" (false).</summary>
    private static Task<bool?> AskForKeyring()
    {
        lock (QuestionGate)
        {
            if (_question is null or { IsCompleted: true, Result: not false }) // opened, and closed again since then; or it gave no answer
            {
                _question = AnswerAsync(Task.Factory.StartNew(() => Ask(LibSecret.Unlock), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default));
            }

            return _question;
        }
    }

    /// <summary>The answer of the person; none (null) when the keyring that asks is gone, because libsecret waits for it for ever then.</summary>
    private static async Task<bool?> AnswerAsync(Task<bool?> question)
    {
        while (await Task.WhenAny(question, Task.Delay(TimeSpan.FromSeconds(2))).ConfigureAwait(false) != question)
        {
            if (LibSecret.IsQuestionGone())
            {
                return null;
            }
        }

        return await question.ConfigureAwait(false);
    }

    /// <summary>
    /// What a call that asks nobody says, false also when there is no keyring here. Null when there is one that gives no answer – a slow computer that has just signed in –, or
    /// there was one and it is gone for now. That is never "not there". The thread of the window waits ten seconds for an answer, and after that a minute for none.
    /// </summary>
    private static bool? Keyring(Func<bool> call)
    {
        var isWindow = IsWindow;
        if (isWindow && Environment.TickCount64 < Interlocked.Read(ref _silentUntil))
        {
            return null;
        }

        var start = Environment.TickCount64;
        var work = Task.Run(() => Ask(call));
        var answer = work.Wait(TimeSpan.FromSeconds(isWindow ? 10 : 60)) ? work.Result : null;
        var isSilent = answer is null && Environment.TickCount64 - start > 5_000; // an error comes at once
        Interlocked.Exchange(ref _silentUntil, isSilent ? Environment.TickCount64 + 60_000 : 0);
        return answer;
    }

    /// <summary>The same as long as it takes: for a question to the person.</summary>
    private static bool? Ask(Func<bool> call)
    {
        try
        {
            return LibSecret.IsHere() && call();
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
        catch (TimeoutException)
        {
            return null;
        }
    }

    /// <summary>
    /// The few calls of libsecret-1 (the variants with a hash table: the usual ones have variable arguments, which .NET cannot call). A <see cref="TimeoutException"/>: the
    /// keyring gave no answer, or an error.
    /// </summary>
    private static class LibSecret
    {
        private const string Secret = "libsecret-1.so.0";
        private const string Glib = "libglib-2.0.so.0";
        private const string GObject = "libgobject-2.0.so.0";
        private const string Gio = "libgio-2.0.so.0";

        /// <summary>The name of the keyring on the bus of the session, and the names of KDE's wallet, the newest first: each of them brings the keyring, too.</summary>
        private const string Name = "org.freedesktop.secrets";
        private static readonly string[] Wallets = ["org.kde.secretservicecompat", "org.kde.kwalletd6", "org.kde.kwalletd5"];
        private static bool _isWalletWithoutKeyring;

        private static readonly object OwnerGate = new();
        private static string? _owner;
        private static volatile string? _asking;

        /// <summary>
        /// Whether the desktop has a keyring. One that was there and is gone gives no answer: it is being restarted, or the person has closed it (KeePassXC). And libsecret goes
        /// on asking the program it has found first: when another one has taken its place, it has to look for it again, or no secret is found until the app ends.
        /// </summary>
        public static bool IsHere()
        {
            NativeLibrary.Load(Secret);
            var bus = g_bus_get_sync(2, 0, out var error); // 2: the one of the session
            Free(error);
            if (bus == 0)
            {
                return false;
            }

            try
            {
                var owner = Find(bus);
                lock (OwnerGate)
                {
                    if (owner is null)
                    {
                        return _owner is null ? false : throw new TimeoutException(Name);
                    }

                    if (_owner is not null && _owner != owner)
                    {
                        secret_service_disconnect();
                    }

                    _owner = owner;
                    return true;
                }
            }
            finally
            {
                g_object_unref(bus);
            }
        }

        /// <summary>
        /// Who the keyring is, null for nobody: the bus starts it when it does not run yet. On KDE it cannot: a program of KDE that needs a secret starts the wallet, and when the
        /// computer has signed in by itself nobody has done so. So the wallet of a person who has one is started here.
        /// </summary>
        private static string? Find(nint bus)
        {
            if (Owner(bus) is { } running)
            {
                return running;
            }

            if (Start(bus, Name))
            {
                return Owner(bus);
            }

            var wallets = Path.Combine(DataFolder, "kwalletd");
            if (_isWalletWithoutKeyring || !Directory.Exists(wallets) || !Directory.EnumerateFiles(wallets, "*.kwl").Any() || !Wallets.Any(wallet => Start(bus, wallet)))
            {
                return null;
            }

            for (var attempt = 0; attempt < 40; attempt++, Thread.Sleep(50))
            {
                if (Owner(bus) is { } started)
                {
                    return started;
                }
            }

            _isWalletWithoutKeyring = true; // the person has switched it off
            return null;
        }

        private static string? Owner(nint bus) => Call(bus, "GetNameOwner", $"('{Name}',)");

        /// <summary>The keyring that asks the person is no longer the one that is here.</summary>
        public static bool IsQuestionGone()
        {
            if (_asking is not { } owner) // it does not ask yet
            {
                return false;
            }

            var bus = g_bus_get_sync(2, 0, out var error);
            Free(error);
            try
            {
                if (bus != 0 && Owner(bus) == owner)
                {
                    return false;
                }
            }
            catch (TimeoutException)
            {
                // the session has ended
            }
            finally
            {
                if (bus != 0)
                {
                    g_object_unref(bus);
                }
            }

            _asking = null;
            return true;
        }

        /// <summary>False: the bus knows no program that has this name.</summary>
        private static bool Start(nint bus, string name) => Call(bus, "StartServiceByName", $"('{name}', uint32 0)") is not null;

        /// <summary>What the bus answers, null when it knows nobody of the name.</summary>
        private static string? Call(nint bus, string method, string text)
        {
            const string Bus = "org.freedesktop.DBus";
            var parameters = g_variant_parse(0, text, 0, 0, 0);
            var reply = g_dbus_connection_call_sync(bus, Bus, "/org/freedesktop/DBus", Bus, method, parameters, 0, 0, -1, 0, out var error);
            g_variant_unref(parameters);
            if (reply != 0)
            {
                var print = g_variant_print(reply, 0);
                var answer = Marshal.PtrToStringUTF8(print);
                g_free(print);
                g_variant_unref(reply);
                return answer;
            }

            var isNobody = g_error_matches(error, g_dbus_error_quark(), 2) != 0 || g_error_matches(error, g_dbus_error_quark(), 3) != 0; // SERVICE_UNKNOWN, NAME_HAS_NO_OWNER
            g_error_free(error);
            return isNobody ? null : throw new TimeoutException(text);
        }

        public static bool IsLocked() => WithDefault(collection => secret_collection_get_locked(collection) != 0);

        /// <summary>A new secret goes in without a question. False also when there is no keyring yet.</summary>
        public static bool IsOpen() => WithDefault(collection => secret_collection_get_locked(collection) == 0);

        /// <summary>The secret is there, but in a closed keyring. Never asks.</summary>
        public static bool IsLockedAway(string service, string account) => FindLocked(service, account)
            ?? WithDefault(collection => secret_collection_get_locked(collection) != 0 && Count(collection) == 0); // some say nothing about a closed keyring: KeePassXC

        /// <summary>Whether the keyring with the secret is closed, null when no keyring knows the secret. Never asks.</summary>
        private static bool? FindLocked(string service, string account) => With<bool?>(service, account, (schema, attributes) =>
        {
            var found = secret_service_search_sync(0, schema, attributes, 0, 0, out var error);
            Check(error);
            if (found == 0)
            {
                return null;
            }

            var item = Marshal.ReadIntPtr(found); // one at most
            var isLocked = secret_item_get_locked(item) != 0;
            g_object_unref(item);
            g_list_free(found);
            return isLocked;
        });

        private static nuint Count(nint collection)
        {
            var items = g_dbus_proxy_get_cached_property(collection, "Items");
            if (items == 0)
            {
                return 0;
            }

            var count = g_variant_n_children(items);
            g_variant_unref(items);
            return count;
        }

        /// <summary>Asks the person and waits for the answer. False: the keyring is still closed (looked up, because KWallet answers a "no" like a "yes").</summary>
        public static bool Unlock() => WithDefault(collection =>
        {
            _asking = _owner;
            var list = g_list_prepend(0, collection);
            secret_service_unlock_sync(0, list, 0, 0, out var error);
            _asking = null;
            g_list_free(list);
            Check(error);
            return true;
        }) && !IsLocked();

        /// <summary>The keyring new secrets go to; false when there is none.</summary>
        private static bool WithDefault(Func<nint, bool> call)
        {
            var secrets = secret_service_get_sync(0, 0, out var error);
            Check(error);
            var collection = secret_collection_for_alias_sync(secrets, "default", 0, 0, out error);
            try
            {
                Check(error);
                return collection != 0 && call(collection);
            }
            finally
            {
                if (collection != 0)
                {
                    g_object_unref(collection);
                }

                g_object_unref(secrets);
            }
        }

        /// <summary>
        /// Secrets go to and from the keyring under a key both agree on when an app first needs one. With KWallet one in a hundred of these agreements fails (libsecret leaves
        /// out a zero at the front, KWallet counts it), and that app would find none of its secrets until it ends: so it agrees on a new key.
        /// </summary>
        private const int Agreements = 5;

        public static bool Store(string service, string account, string secret)
        {
            for (var agreement = 1; ; agreement++)
            {
                var isStored = With(service, account, (schema, attributes) =>
                {
                    var stored = secret_password_storev_sync(schema, attributes, null, service, secret, 0, out var error);
                    Free(error);
                    return stored != 0 && error == 0;
                });
                if (isStored && Read(service, account) == secret)
                {
                    return true;
                }

                if (agreement == Agreements || !IsOpen()) // nobody is asked twice to open or to make a keyring
                {
                    return false;
                }

                secret_service_disconnect();
            }
        }

        /// <summary>Null only when no keyring knows the secret.</summary>
        public static string? Lookup(string service, string account)
        {
            var text = Read(service, account);
            return text is not null || FindLocked(service, account) is null ? text : throw new TimeoutException(service);
        }

        private static string? Read(string service, string account)
        {
            for (var agreement = 1; ; agreement++)
            {
                var text = With(service, account, (schema, attributes) =>
                {
                    var found = secret_password_lookupv_sync(schema, attributes, 0, out var error);
                    Free(error);
                    var text = found == 0 ? null : Marshal.PtrToStringUTF8(found);
                    secret_password_free(found);
                    return text;
                });
                var isRead = text is not null && !text.Contains('\uFFFD'); // no UTF-8: read with the wrong key
                if (isRead || agreement == Agreements || FindLocked(service, account) is not false)
                {
                    return text;
                }

                secret_service_disconnect();
            }
        }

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

        /// <summary>An error is no answer: what the keyring was asked may be so or not.</summary>
        private static void Check(nint error)
        {
            Free(error);
            if (error != 0)
            {
                throw new TimeoutException("the keyring");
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
                Marshal.WriteInt32(schema, 8, 2); // DONT_MATCH_NAME: a closed keyring finds its secrets by service and account, but not by the name of the schema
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

        [DllImport(Glib)]
        private static extern int g_error_matches(nint error, uint domain, int code);

        [DllImport(Glib)]
        private static extern nint g_variant_parse(nint type, [MarshalAs(UnmanagedType.LPUTF8Str)] string text, nint limit, nint end, nint error);

        [DllImport(Glib)]
        private static extern nint g_variant_print(nint value, int annotate);

        [DllImport(Glib)]
        private static extern void g_free(nint memory);

        [DllImport(Glib)]
        private static extern nint g_list_prepend(nint list, nint item);

        [DllImport(Glib)]
        private static extern void g_list_free(nint list);

        [DllImport(Glib)]
        private static extern nuint g_variant_n_children(nint value);

        [DllImport(Glib)]
        private static extern void g_variant_unref(nint value);

        [DllImport(GObject)]
        private static extern void g_object_unref(nint item);

        [DllImport(Gio)]
        private static extern nint g_dbus_proxy_get_cached_property(nint proxy, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);

        [DllImport(Gio)]
        private static extern nint g_bus_get_sync(int type, nint cancellable, out nint error);

        [DllImport(Gio)]
        private static extern uint g_dbus_error_quark();

        [DllImport(Gio)]
        private static extern nint g_dbus_connection_call_sync(nint bus, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string path,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string type, [MarshalAs(UnmanagedType.LPUTF8Str)] string method, nint parameters, nint replyType, int flags, int timeout, nint cancellable,
            out nint error);

        [DllImport(Secret)]
        private static extern nint secret_service_get_sync(int flags, nint cancellable, out nint error);

        [DllImport(Secret)]
        private static extern void secret_service_disconnect();

        [DllImport(Secret)]
        private static extern nint secret_collection_for_alias_sync(nint service, [MarshalAs(UnmanagedType.LPUTF8Str)] string alias, int flags, nint cancellable, out nint error);

        [DllImport(Secret)]
        private static extern int secret_collection_get_locked(nint collection);

        [DllImport(Secret)]
        private static extern nint secret_service_search_sync(nint service, nint schema, nint attributes, int flags, nint cancellable, out nint error);

        [DllImport(Secret)]
        private static extern int secret_item_get_locked(nint item);

        [DllImport(Secret)]
        private static extern int secret_service_unlock_sync(nint service, nint collections, nint cancellable, nint opened, out nint error);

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
