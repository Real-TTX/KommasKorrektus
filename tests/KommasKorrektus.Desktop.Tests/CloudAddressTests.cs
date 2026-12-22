using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using KommasKorrektus.Desktop.Core.Business;
using KommasKorrektus.Desktop.Core.Models;
using KommasKorrektus.Desktop.Pages;

namespace KommasKorrektus.Desktop.Tests;

/// <summary>The address the sign-in at MatCloud starts with (Einstellungen › Cloud): matcloud.info, and once a cloud was used, that one.</summary>
public sealed class CloudAddressTests
{
    private const string OwnCloud = "https://cloud.example.com";

    [AvaloniaFact]
    public void The_sign_in_starts_with_matcloud_info_while_no_cloud_was_used_yet()
    {
        using var data = new TestData();
        var window = Open();
        try
        {
            var page = window.SettingsPage;
            Assert.True(page.CloudLogin.IsVisible);
            Assert.Equal("https://matcloud.info", page.ServerUrlBox.Text);
        }
        finally
        {
            Close(window);
        }
    }

    [AvaloniaFact]
    public void The_address_of_a_cloud_used_before_stays_also_after_signing_out()
    {
        using var data = new TestData();
        var window = Open();
        try
        {
            // signed in while the page is already there (MatLauncher's hand-over): the address in the field is still the first one
            var page = window.SettingsPage;
            SettingsService.UpdateCloud(_ => new CloudSettings { ServerUrl = OwnCloud, UserName = "anna", DeviceId = 7 });
            Settle(window);
            Assert.True(page.CloudConnected.IsVisible);

            SettingsService.UpdateCloud(current => new CloudSettings { ServerUrl = current.ServerUrl, UserName = current.UserName });
            Settle(window);
            Assert.True(page.CloudLogin.IsVisible);
            Assert.Equal(OwnCloud, page.ServerUrlBox.Text);
        }
        finally
        {
            Close(window);
        }

        window = Open(); // the next start
        try
        {
            Assert.Equal(OwnCloud, window.SettingsPage.ServerUrlBox.Text);
        }
        finally
        {
            Close(window);
        }
    }

    private static MainWindow Open()
    {
        var window = new MainWindow { Width = 1280, Height = 860 };
        window.Show();
        window.ShowSettings(SettingsPage.CloudTab);
        Settle(window);
        return window;
    }

    private static void Close(MainWindow window)
    {
        window.IsExiting = true;
        window.Close();
    }

    private static void Settle(Window window)
    {
        for (var round = 0; round < 5; round++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }

        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }
}
