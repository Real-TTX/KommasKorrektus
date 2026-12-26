using System.Text;
using System.Text.RegularExpressions;
using KommasKorrektus.Desktop.Core.Infrastructure;

namespace KommasKorrektus.Desktop.Tests;

/// <summary>
/// The Keychain of macOS (<see cref="MacKeychain"/>) against a stand-in for /usr/bin/security that behaves as the real one did on macOS 27.2: commands on the standard input,
/// exit code 44 for an item that is not there, hexadecimal digits for a secret that is not plain ASCII. The real Keychain is never touched.
/// </summary>
public sealed partial class KeychainTests : IDisposable
{
    private const string Service = "service";

    private readonly TestData _data = new();
    private readonly FakeSecurity _security = new();
    private readonly MacKeychain _keychain;

    public KeychainTests() => _keychain = new MacKeychain(_security.Run);

    public void Dispose() => _data.Dispose();

    [Theory]
    [InlineData("mbk_4f1c")]
    [InlineData("""with "quotes", a \ and a space at the end """)]
    [InlineData("Käse & Brötchen")]
    [InlineData("two\nlines")]
    [InlineData("mat-base64:looks like one")]
    public void A_secret_comes_back_as_it_was_and_never_stands_on_a_command_line(string secret)
    {
        _keychain.Save(Service, "anna", "the one before");
        _keychain.Save(Service, "anna", secret);
        Assert.Equal(secret, _keychain.Read(Service, "anna"));
        Assert.All(_security.CommandLines, line => Assert.DoesNotContain(secret, line)); // every process of the computer reads these
        _keychain.Delete(Service, "anna");
        _keychain.Delete(Service, "anna"); // nothing there any more
        Assert.Null(_keychain.Read(Service, "anna"));
    }

    [Fact]
    public void A_Keychain_that_refuses_is_neither_stored_nor_there_is_none()
    {
        _keychain.Save(Service, "anna", "old-secret");
        _security.RefusesToStore = true;
        Assert.Throws<InvalidOperationException>(() => _keychain.Save(Service, "anna", "new"));
        Assert.Equal("old-secret", _keychain.Read(Service, "anna"));
        Assert.Single(_security.Items);
        Assert.Throws<InvalidOperationException>(() => _keychain.Save(Service, "anna", new string('x', MacKeychain.LongestLine)));

        _security.IsLocked = true;
        Assert.Throws<InvalidOperationException>(() => _keychain.Read(Service, "anna"));
        Assert.Throws<InvalidOperationException>(() => _keychain.Delete(Service, "anna"));
    }

    private sealed partial class FakeSecurity
    {
        private const int Locked = 36;

        public Dictionary<(string Service, string Account), string> Items { get; } = [];

        public List<string> CommandLines { get; } = [];

        public bool RefusesToStore { get; set; }

        public bool IsLocked { get; set; }

        public (int ExitCode, string Output) Run(IReadOnlyList<string> arguments, string? input)
        {
            CommandLines.Add(string.Join(' ', arguments));
            if (IsLocked)
            {
                return (Locked, "");
            }

            if (arguments is ["-i"])
            {
                var line = Assert.Single(input!.Split('\n', StringSplitOptions.RemoveEmptyEntries)); // a second line would be another command
                var words = Word().Matches(line).Select(match => match.Groups[1].Success ? Regex.Replace(match.Groups[1].Value, @"\\(.)", "$1") : match.Value).ToList();
                Assert.Equal(["add-generic-password", "-U", "-a", "-s", "-w"], [words[0], words[1], words[2], words[4], words[6]]);
                if (RefusesToStore)
                {
                    return (1, "");
                }

                Items[(words[5], words[3])] = words[7];
                return (0, "");
            }

            var key = (arguments[4], arguments[2]);
            if (!Items.TryGetValue(key, out var stored))
            {
                return (MacKeychain.NotFound, "");
            }

            if (arguments[0] == "delete-generic-password")
            {
                Items.Remove(key);
                return (0, "");
            }

            Assert.Equal(["find-generic-password", "-w"], [arguments[0], arguments[^1]]);
            return (0, (stored.All(char.IsAscii) ? stored : Convert.ToHexStringLower(Encoding.UTF8.GetBytes(stored))) + "\n");
        }

        [GeneratedRegex("""  "((?:[^"\\]|\\.)*)"|\S+  """, RegexOptions.IgnorePatternWhitespace)]
        private static partial Regex Word();
    }
}
