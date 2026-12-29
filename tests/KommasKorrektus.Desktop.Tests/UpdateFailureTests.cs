using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KommasKorrektus.Desktop.Core.Business;
using KommasKorrektus.Desktop.Core.Infrastructure;
using KommasKorrektus.Desktop.Core.Models;

namespace KommasKorrektus.Desktop.Tests;

/// <summary>An update that cannot work never starts over by itself: nobody asks between the check and the restart. Nothing here is really started.</summary>
public sealed class UpdateFailureTests : IDisposable
{
    private readonly TestData _data = new();
    private readonly List<string> _started = [], _requests = [];

    public UpdateFailureTests()
    {
        AppInfo.Pin("0.1.5", "release", buildNumber: 5);
    }

    public void Dispose()
    {
        AppInfo.Pin(null);
        _data.Dispose();
    }

    [Fact]
    public async Task A_build_whose_installation_failed_is_never_installed_automatically_again()
    {
        var manifest = Manifest(7);
        using var http = UpdateService.UseHttpHandlerForTests(new Channel(manifest, _requests));
        using var installer = UpdateService.UseInstallerForTests(_started.Add);
        Assert.True(UpdateService.MayInstallAutomatically(manifest));
        Assert.False((await UpdateService.CheckAsync()).HasFailed);
        await UpdateService.DownloadAndStartInstallerAsync(manifest);
        Assert.EndsWith($"Package-7.{Extension}", Assert.Single(_started));

        // the old build runs again and finds the same update: only the person tries it once more, and the next build gets its own try
        Assert.False(UpdateService.MayInstallAutomatically(manifest));
        Assert.True(UpdateService.MayInstallAutomatically(Manifest(8)));
        Assert.True((await UpdateService.CheckAsync()).HasFailed); // the settings show it as a warning
    }

    [Fact]
    public async Task Where_the_program_cannot_replace_itself_nothing_is_downloaded()
    {
        var manifest = Manifest(7);
        using var http = UpdateService.UseHttpHandlerForTests(new Channel(manifest, _requests));
        using var installer = UpdateService.UseInstallerForTests(_started.Add, canReplaceProgram: false);
        Assert.False(UpdateService.MayInstallAutomatically(manifest));
        await Assert.ThrowsAsync<BusinessException>(() => UpdateService.DownloadAndStartInstallerAsync(manifest));
        Assert.Empty(_started);
        Assert.Empty(_requests);

        var found = await UpdateService.CheckAsync();
        Assert.Equal((true, false), (found.IsUpdateAvailable, found.CanInstall));
        Assert.Contains("GitHub", found.Message);
    }

    [Fact]
    public void A_bundle_is_replaced_only_where_this_person_may_write()
    {
        var bundle = Path.Combine(Path.GetTempPath(), "Applications", "Program.app");
        var folder = Path.GetDirectoryName(bundle)!;
        Assert.True(MacAppBundle.CanReplace(bundle, _ => true));
        Assert.False(MacAppBundle.CanReplace(bundle, path => path != folder)); // /Applications for a standard user, a disk image
        Assert.False(MacAppBundle.CanReplace(bundle, path => path != bundle)); // an app another person installed
        Assert.False(MacAppBundle.CanReplace(null, _ => true)); // no bundle at all
        if (OperatingSystem.IsMacOS())
        {
            Assert.True(MacAppBundle.IsWritable(Path.GetTempPath()));
            Assert.False(MacAppBundle.IsWritable("/System"));
        }
    }

    private static string Extension => OperatingSystem.IsWindows() ? "exe" : "zip";

    private static byte[] Content(int build) => Encoding.UTF8.GetBytes($"package of build {build}");

    private static UpdateManifest Manifest(int build)
    {
        var package = new { file = $"Package-{build}.{Extension}", sha256 = Convert.ToHexStringLower(SHA256.HashData(Content(build))) };
        return JsonSerializer.Deserialize<UpdateManifest>(JsonSerializer.Serialize(new
        {
            version = $"0.1.{build}",
            channel = "release",
            buildNumber = build,
            setup = package.file,
            package.sha256,
            publishedAt = new DateTimeOffset(2026, 12, 26, 0, 0, 0, TimeSpan.Zero),
            packages = new Dictionary<string, object> { [UpdateService.PlatformKey] = package },
        }))!;
    }

    /// <summary>The rolling release: its list and the package of the one build.</summary>
    private sealed class Channel(UpdateManifest manifest, List<string> requests) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var file = Path.GetFileName(request.RequestUri!.AbsolutePath);
            requests.Add(file);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = file == UpdateService.ManifestFileName
                    ? new StringContent(JsonSerializer.Serialize(manifest), Encoding.UTF8, "application/json")
                    : new ByteArrayContent(Content(manifest.BuildNumber)),
            });
        }
    }
}
