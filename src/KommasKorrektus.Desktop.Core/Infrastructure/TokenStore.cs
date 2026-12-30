using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace KommasKorrektus.Desktop.Core.Infrastructure;

/// <summary>
/// Keeps secrets (the device token of the cloud, the passwords of SMB shares) where only this user can read them: Windows DPAPI (the protected value lives in
/// settings.json), macOS Keychain (generic password "info.schmoldt.kommaskorrektus.cloud"). No secret ever goes into a log
/// or onto a command line, which every process of the computer may read (<see cref="MacKeychain"/>).
/// </summary>
internal static class TokenStore
{
    private const string KeychainService = "info.schmoldt.kommaskorrektus.cloud";
    private static readonly byte[] Entropy = "KommasKorrektus.Cloud.DeviceToken"u8.ToArray();

    private static readonly Dictionary<string, string> TestTokens = [];
    private static bool _useTestStore;

    /// <summary>Stores the token; returns the value to keep in the settings (Windows) or an empty string (Keychain).</summary>
    public static string Save(string account, string token)
    {
        if (_useTestStore)
        {
            TestTokens[TestKey(account)] = token;
            return "test";
        }

        if (OperatingSystem.IsWindows())
        {
            return Convert.ToBase64String(Protect(token));
        }

        if (OperatingSystem.IsMacOS())
        {
            MacKeychain.OfThisUser.Save(KeychainService, account, token);
            return "";
        }

        if (OperatingSystem.IsLinux())
        {
            Business.LinuxApp.SaveSecret(KeychainService, account, token);
            return "";
        }

        return Convert.ToBase64String(Encoding.UTF8.GetBytes(token));
    }

    public static string? Read(string account, string protectedValue)
    {
        if (_useTestStore)
        {
            return TestTokens.GetValueOrDefault(TestKey(account));
        }

        try
        {
            if (OperatingSystem.IsWindows())
            {
                return protectedValue.Length == 0 ? null : Unprotect(Convert.FromBase64String(protectedValue));
            }

            if (OperatingSystem.IsMacOS())
            {
                return MacKeychain.OfThisUser.Read(KeychainService, account);
            }

            if (OperatingSystem.IsLinux())
            {
                return Business.LinuxApp.ReadSecret(KeychainService, account);
            }

            return protectedValue.Length == 0 ? null : Encoding.UTF8.GetString(Convert.FromBase64String(protectedValue));
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException or InvalidOperationException or IOException)
        {
            Log.Warning($"The device token could not be read: {exception.GetType().Name}");
            return null;
        }
    }

    /// <summary>Linux: the secret is there, but its keyring is closed (a computer that signs in without a password). Never asks.</summary>
    public static bool IsLocked(string account) => OperatingSystem.IsLinux() && !_useTestStore && Business.LinuxApp.IsSecretLocked(KeychainService, account);

    public static void Delete(string account)
    {
        if (_useTestStore)
        {
            TestTokens.Remove(TestKey(account));
            return;
        }

        if (OperatingSystem.IsLinux())
        {
            Business.LinuxApp.DeleteSecret(KeychainService, account);
            return;
        }

        if (OperatingSystem.IsMacOS())
        {
            try
            {
                MacKeychain.OfThisUser.Delete(KeychainService, account);
            }
            catch (InvalidOperationException exception)
            {
                Log.Warning($"A secret could not be removed: {exception.Message}");
            }
        }
    }

    /// <summary>In the tests every data folder is a computer of its own: its tokens are its own, like the Keychain of each Mac.</summary>
    private static string TestKey(string account) => $"{AppPaths.DataDirectory}|{account}";

    internal static void UseMemoryForTests(bool enabled)
    {
        _useTestStore = enabled;
        TestTokens.Clear();
    }

    [SupportedOSPlatform("windows")]
    private static byte[] Protect(string token) =>
        ProtectedData.Protect(Encoding.UTF8.GetBytes(token), Entropy, DataProtectionScope.CurrentUser);

    [SupportedOSPlatform("windows")]
    private static string Unprotect(byte[] data) =>
        Encoding.UTF8.GetString(ProtectedData.Unprotect(data, Entropy, DataProtectionScope.CurrentUser));
}
