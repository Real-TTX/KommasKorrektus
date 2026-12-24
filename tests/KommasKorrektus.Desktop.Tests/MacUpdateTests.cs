using System.Diagnostics;
using KommasKorrektus.Desktop.Core.Business;

namespace KommasKorrektus.Desktop.Tests;

/// <summary>The update of a KommasKorrektus that was started at sign-in (macOS): launchd kills the process group of a job that ends, the login window sends SIGTERM.</summary>
public sealed class MacUpdateTests
{
    [Fact]
    public async Task The_script_of_an_update_has_its_own_process_group_and_ignores_the_end_signal()
    {
        if (!OperatingSystem.IsMacOS())
        {
            return;
        }

        var folder = Directory.CreateTempSubdirectory("anna's update ").FullName;
        try
        {
            var script = Path.Combine(folder, "script.sh");
            var answer = Path.Combine(folder, "answer");
            await File.WriteAllTextAsync(script, "kill -TERM $$\ncd \"$(dirname \"$0\")\"; echo $$ $(ps -o pgid= -p $$) > answer.new; mv answer.new answer\n");
            MacAppBundle.StartDetached(script);
            for (var waited = Stopwatch.StartNew(); !File.Exists(answer) && waited.Elapsed < TimeSpan.FromSeconds(20);)
            {
                await Task.Delay(50);
            }

            var ids = (await File.ReadAllTextAsync(answer)).Split(' ', StringSplitOptions.TrimEntries);
            Assert.Equal(ids[0], ids[1]);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
