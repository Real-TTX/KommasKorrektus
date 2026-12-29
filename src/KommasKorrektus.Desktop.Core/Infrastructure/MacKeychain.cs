using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace KommasKorrektus.Desktop.Core.Infrastructure;

/// <summary>Runs /usr/bin/security with arguments (every process of the computer may read them) and a text for its standard input (nobody else does): its exit code and its output.</summary>
internal delegate (int ExitCode, string Output) SecurityTool(IReadOnlyList<string> arguments, string? input);

/// <summary>
/// The Keychain of macOS through /usr/bin/security, the same way as MatDesktop's MatTokenStore (MatDesign src/MatDesktop/Client). <c>security -i</c> takes whole commands from its
/// standard input, so a secret stands in no argument list; reading one hands it over through a pipe.
/// Not through Security.framework (SecItemAdd): an item a program makes itself belongs to the signature of that very build. KommasKorrektus is signed ad hoc and has another one after every
/// update, so macOS would ask the person each time (measured on macOS 27.2: the next build gets errSecAuthFailed), also for every secret that is stored already. An item made by
/// <c>security</c> belongs to that tool of the system and stays readable for the programs of this user, as with DPAPI on Windows.
/// </summary>
internal sealed class MacKeychain(SecurityTool security)
{
    /// <summary>The exit code for an item that is not there (errSecItemNotFound, -25300, in its last eight bits).</summary>
    public const int NotFound = 44;

    /// <summary>The longest line <c>security -i</c> reads, its line break included; what follows would be read as another command.</summary>
    public const int LongestLine = 4095;

    /// <summary>In front of a secret that is not plain ASCII (the password of a share with an umlaut): <c>security</c> would print it in hexadecimal digits.</summary>
    public const string EncodedMark = "mat-base64:";

    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(2); // a locked Keychain asks the person for its password

    /// <summary>The Keychain of this user.</summary>
    public static MacKeychain OfThisUser { get; } = new(Run);

    /// <summary>Stores the secret (adds or replaces it); an <see cref="InvalidOperationException"/> when the Keychain does not take it.</summary>
    public void Save(string service, string account, string secret)
    {
        var isPlain = secret.All(character => character is >= ' ' and <= '~') && !secret.StartsWith(EncodedMark, StringComparison.Ordinal);
        var stored = isPlain ? secret : EncodedMark + Convert.ToBase64String(Encoding.UTF8.GetBytes(secret));
        var line = $"add-generic-password -U -a {Quote(account)} -s {Quote(service)} -w {Quote(stored)}\n";
        if (Encoding.UTF8.GetByteCount(line) > LongestLine)
        {
            throw new InvalidOperationException("The secret is longer than the Keychain takes in one line");
        }

        var (exitCode, _) = security(["-i"], line);
        if (exitCode != 0 || Find(service, account) != (0, stored))
        {
            throw new InvalidOperationException($"The Keychain did not store the secret ({exitCode})");
        }
    }

    /// <summary>Removes the secret; nothing to remove is fine.</summary>
    public void Delete(string service, string account)
    {
        var (exitCode, _) = security(["delete-generic-password", "-a", account, "-s", service], null);
        if (exitCode is not (0 or NotFound))
        {
            throw new InvalidOperationException($"The Keychain did not remove the secret ({exitCode})");
        }
    }

    /// <summary>The secret, null when there is none; an <see cref="InvalidOperationException"/> when the Keychain refuses.</summary>
    public string? Read(string service, string account)
    {
        var (exitCode, stored) = Find(service, account);
        return exitCode switch
        {
            0 when stored.StartsWith(EncodedMark, StringComparison.Ordinal) => Encoding.UTF8.GetString(Convert.FromBase64String(stored[EncodedMark.Length..])),
            0 => stored.Length == 0 ? null : stored,
            NotFound => null,
            _ => throw new InvalidOperationException($"The Keychain did not hand over the secret ({exitCode})"),
        };
    }

    private (int ExitCode, string Stored) Find(string service, string account)
    {
        var (exitCode, output) = security(["find-generic-password", "-a", account, "-s", service, "-w"], null);
        return (exitCode, output.EndsWith('\n') ? output[..^1] : output); // the line break is the tool's, a space at the end is not
    }

    /// <summary>One word of a command of <c>security -i</c>: in quotes, where a backslash takes the next character as it is.</summary>
    private static string Quote(string value) =>
        "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    private static (int ExitCode, string Output) Run(IReadOnlyList<string> arguments, string? input)
    {
        var startInfo = new ProcessStartInfo("/usr/bin/security")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        try
        {
            using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("security could not be started");
            var output = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync(); // read, so that the tool never waits for room
            try
            {
                process.StandardInput.Write(input);
                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // it has ended already: its exit code says why
            }

            if (!process.WaitForExit(Patience))
            {
                process.Kill();
                throw new InvalidOperationException("The Keychain did not answer");
            }

            return (process.ExitCode, output.GetAwaiter().GetResult());
        }
        catch (Win32Exception exception)
        {
            throw new InvalidOperationException("security could not be started", exception);
        }
    }
}
