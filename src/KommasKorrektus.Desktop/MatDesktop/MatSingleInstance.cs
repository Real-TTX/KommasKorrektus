// MatDesktop 0.4.4 – a copy from MatDesign, do not edit here
// Plain C#, only System: a WinForms tray can take it too.
using System.IO.Pipes;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace MatDesktop;

/// <summary>
/// One instance per user session (DESK-05): the first start takes a named mutex and listens on a named pipe; a second start writes its arguments to the pipe and ends, and the first one
/// shows its window (<see cref="SecondStart"/>). The names carry the product and the user (<c>Example.ShowWindow.anna</c>). .NET makes the same calls work on macOS and Linux: there a named
/// mutex is a lock file and a named pipe is a Unix domain socket. A socket path may have 103 bytes on macOS and 107 on Linux, and the temporary folder of macOS alone is about 50: there the
/// pipe is a short absolute path (<see cref="SocketPath"/>) in a folder only the user may enter. Ported from the desktop program that had it first.
/// <para>
/// On Linux the named mutex does not do: .NET keeps one per session of the kernel (setsid), and a desktop starts its autostart entries, its menu entries and what somebody types in a terminal in
/// different ones (on macOS all of them are in one). There a lock on a file beside the socket says who is first; the system lets go of it when the process ends, however it ends. A user session is
/// a desktop there: somebody signed in at two of them (at the machine and over the network) has the program once on each, told apart by <c>DISPLAY</c>.
/// </para>
/// </summary>
public sealed class MatSingleInstance : IDisposable
{
    private const UnixFileMode UserOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private readonly string _mutexName;
    private readonly string? _lockPath;
    private readonly CancellationTokenSource _stop = new();
    private Mutex? _mutex;
    private FileStream? _lock;
    private Thread? _listener;

    /// <summary>The names for <paramref name="product"/> and the user who runs it; <paramref name="scope"/> (a data folder of a development run) keeps two copies apart.</summary>
    public MatSingleInstance(string product, string? scope = null)
        : this(product, scope, OperatingSystem.IsWindows() ? null : SessionFolder(), OperatingSystem.IsLinux() ? Screen(Environment.GetEnvironmentVariable("DISPLAY")) : null)
    {
    }

    /// <summary>Tests: <paramref name="tempFolder"/> instead of the folder of the session (null: a named pipe of Windows), <paramref name="screen"/> instead of the desktop.</summary>
    internal MatSingleInstance(string product, string? scope, string? tempFolder, string? screen = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(product);
        var suffix = string.IsNullOrEmpty(scope) ? string.Empty : "." + Hash(scope.ToUpperInvariant(), 16);
        var user = Safe(Environment.UserName);
        _mutexName = $"{Safe(product)}.SingleInstance{suffix}.{user}";
        var pipeName = $"{Safe(product)}.ShowWindow{suffix}{screen}.{user}";
        PipeName = tempFolder is null ? pipeName : SocketPath(product, pipeName, user, tempFolder);
        _lockPath = OperatingSystem.IsLinux() && Path.IsPathRooted(PipeName) ? PipeName + ".lock" : null;
    }

    /// <summary>A second start: its arguments (raised on a thread of the listener; post to the UI thread to show the window).</summary>
    public event EventHandler<string[]>? SecondStart;

    /// <summary>The name of the pipe; on macOS and Linux the absolute path of the socket.</summary>
    public string PipeName { get; }

    /// <summary>True when this process is the first instance.</summary>
    public bool IsFirst { get; private set; }

    /// <summary>Why the first instance hears no second start (the socket could not be made); null while it listens.</summary>
    public Exception? ListenFailure { get; private set; }

    /// <summary>The most bytes of a socket path: sun_path has 104 on macOS and the BSDs, 108 on Linux, the closing zero included.</summary>
    public static int SocketPathLimit => OperatingSystem.IsLinux() || OperatingSystem.IsAndroid() ? 107 : 103;

    /// <summary>
    /// The socket of <paramref name="pipeName"/> on macOS and Linux: <c>&lt;temp&gt;/mat-&lt;user hash&gt;/&lt;product&gt;-&lt;hash&gt;</c>, the folder made with the rights of the user
    /// alone (0700) and taken only when it is the user's (the rights can be set) and no link; when the path in <paramref name="tempFolder"/> (on Linux the folder of the session) is longer than
    /// <see cref="SocketPathLimit"/> or its folder cannot be had, the same under <c>/tmp</c>. Neither: the plain name (.NET puts it in the temporary folder, and the listener gives up).
    /// </summary>
    public static string SocketPath(string product, string pipeName, string user, string tempFolder)
    {
        var name = $"{Safe(product)[..Math.Min(Safe(product).Length, 24)]}-{Hash(pipeName, 12)}";
        var folderName = "mat-" + Hash(user, 8);
        foreach (var root in new[] { tempFolder, "/tmp" })
        {
            if (string.IsNullOrEmpty(root))
            {
                continue;
            }

            var folder = Path.Combine(root, folderName);
            var path = folder + "/" + name;
            if (Encoding.UTF8.GetByteCount(path) <= SocketPathLimit && TryPrivateFolder(folder))
            {
                return path;
            }
        }

        return pipeName;
    }

    /// <summary>The desktop <paramref name="display"/> (<c>DISPLAY</c>) names: <c>:0.0</c> is <c>:0</c>; null when it names none.</summary>
    internal static string? Screen(string? display)
    {
        if (string.IsNullOrEmpty(display))
        {
            return null;
        }

        var dot = display.LastIndexOf('.');
        return dot > display.LastIndexOf(':') ? display[..dot] : display;
    }

    /// <summary>
    /// Takes the instance: true when this is the first start (it listens for second starts from now on); false when another instance runs, which then got <paramref name="args"/> and
    /// shows itself; this process should end.
    /// </summary>
    public bool TryClaim(string[] args, TimeSpan? timeout = null)
    {
        IsFirst = _lockPath is null ? TakeMutex() : TakeLock(_lockPath);
        if (!IsFirst)
        {
            Knock(args, timeout ?? TimeSpan.FromSeconds(2));
            return false;
        }

        _listener = new Thread(Listen) { IsBackground = true, Name = "MatSingleInstance listener" };
        _listener.Start();
        return true;
    }

    /// <summary>Hands <paramref name="args"/> to the instance that runs; false when it could not be reached.</summary>
    public bool Knock(string[] args, TimeSpan timeout)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect((int)timeout.TotalMilliseconds);
            var data = Encoding.UTF8.GetBytes(string.Join('\0', args ?? []));
            client.Write(BitConverter.GetBytes(data.Length));
            client.Write(data);
            client.Flush();
            return true;
        }
        catch (Exception exception) when (exception is IOException or TimeoutException or UnauthorizedAccessException or ArgumentException or SocketException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _stop.Cancel();
        if (_mutex is not null)
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            catch (ApplicationException)
            {
                // released by another thread than the one that took it: the handle goes with Dispose
            }

            _mutex.Dispose();
            _mutex = null;
        }

        // the file stays: whoever starts at this moment may have it open already
        _lock?.Dispose();
        _lock = null;

        // the source stays: the listener may still look at its token while it ends
    }

    private bool TakeMutex()
    {
        _mutex = new Mutex(initiallyOwned: true, _mutexName, out var isFirst);
        if (!isFirst)
        {
            _mutex.Dispose();
            _mutex = null;
        }

        return isFirst;
    }

    private bool TakeLock(string path)
    {
        try
        {
            _lock = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return true;
        }
        catch (IOException)
        {
            // another instance holds it; when the file could not even be made (a full disk), the program runs without one rather than not at all
            return !File.Exists(path);
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
    }

    // Linux: the folder of the signed-in user (/run/user/<id>) is the same for everything the desktop starts and nothing tidies it up; TMPDIR may differ between a terminal and the menu, and old files in /tmp go
    private static string SessionFolder() =>
        OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is { Length: > 0 } session && Directory.Exists(session) ? session : Path.GetTempPath();

    private void Listen()
    {
        var token = _stop.Token;
        while (!token.IsCancellationRequested)
        {
            NamedPipeServerStream server;
            try
            {
                server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            }
            catch (Exception exception) when (exception is ArgumentException or SocketException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                // no socket (a path too long, a folder that is not ours): the program runs on, a second start only finds no one to knock at; never end the process for it
                ListenFailure = exception;
                return;
            }
            catch (IOException)
            {
                if (token.WaitHandle.WaitOne(500))
                {
                    return;
                }

                continue;
            }

            try
            {
                using (server)
                {
                    server.WaitForConnectionAsync(token).GetAwaiter().GetResult();
                    var length = new byte[4];
                    server.ReadExactly(length);
                    var data = new byte[Math.Clamp(BitConverter.ToInt32(length), 0, 1 << 20)];
                    server.ReadExactly(data);
                    var text = Encoding.UTF8.GetString(data);
                    SecondStart?.Invoke(this, text.Length == 0 ? [] : text.Split('\0'));
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException or EndOfStreamException)
            {
                if (token.WaitHandle.WaitOne(500))
                {
                    return;
                }
            }
        }
    }

    // 0700 and the user's: chmod works only for the owner, and a link is never followed (someone else's folder in a shared /tmp)
    private static bool TryPrivateFolder(string folder)
    {
        if (OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            var info = new DirectoryInfo(folder);
            if (info.Exists && info.LinkTarget is not null)
            {
                return false;
            }

            if (!info.Exists)
            {
                Directory.CreateDirectory(folder, UserOnly);
                info.Refresh();
                if (info.LinkTarget is not null)
                {
                    return false;
                }
            }

            File.SetUnixFileMode(folder, UserOnly);
            return File.GetUnixFileMode(folder) == UserOnly;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    private static string Hash(string text, int length) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..length].ToLowerInvariant();

    private static string Safe(string name) => new(name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());
}
