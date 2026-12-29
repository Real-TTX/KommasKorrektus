using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MatCloud.Contract;
using MatDesktop;
using KommasKorrektus.Core.Writing;
using KommasKorrektus.Desktop.Controls;
using KommasKorrektus.Desktop.Core.Business;
using KommasKorrektus.Desktop.Core.Infrastructure;
using KommasKorrektus.Desktop.Core.Models;
using KommasKorrektus.Desktop.Dialogs;

namespace KommasKorrektus.Desktop.Pages;

/// <summary>
/// The settings. Every change goes through the business layer (SettingsService, AutostartService, SyncService, UpdateService), which checks values and
/// policies; an error is shown at its field or above the tabs.
/// </summary>
public partial class SettingsPage : UserControl
{
    public const string GeneralTab = "general";
    public const string EditorTab = "editor";
    public const string CheckTab = "check";
    public const string WebTab = "web";
    public const string CloudTab = "cloud";
    public const string UpdatesTab = "updates";

    private readonly Dictionary<string, ToggleSwitch> _ruleSwitches = new(StringComparer.Ordinal);
    private bool _isLoading;
    private UpdateManifest? _availableUpdate;
    private CancellationTokenSource? _browserSignIn;
    private string? _browserAddress;

    public SettingsPage()
    {
        InitializeComponent();
        FontSizeChoice.ItemsSource = AppSettings.FontSizeChoices.Select(size => $"{size} pt").ToList();
        LineSpacingChoice.ItemsSource = AppSettings.LineSpacingChoices.Select(spacing => spacing.ToString("0.0#", System.Globalization.CultureInfo.GetCultureInfo("de-DE"))).ToList();
        TextWidthChoice.ItemsSource = AppSettings.TextWidthChoices.Select(width => width switch { 0 => "Ganze Breite", <= 560 => "Schmal", <= 680 => "Buchseite", <= 780 => "Mittel", _ => "Breit" }).ToList();
        AutosaveChoice.ItemsSource = AppSettings.AutosaveChoices.Select(seconds => seconds == 0 ? "Nur mit Strg+S" : $"nach {seconds} Sekunden").ToList();
        foreach (var rule in ProofCheck.Rules)
        {
            var toggle = new ToggleSwitch { OnContent = "", OffContent = "" };
            Avalonia.Automation.AutomationProperties.SetName(toggle, rule.Title);
            var id = rule.Id;
            toggle.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with
            {
                DisabledCheckRules = toggle.IsChecked == true
                    ? settings.DisabledCheckRules.Where(other => other != id).ToList()
                    : settings.DisabledCheckRules.Append(id).Distinct().ToList(),
            }));
            _ruleSwitches[id] = toggle;
            RulesPanel.Children.Add(new MatSettingRow
            {
                Title = rule.Title,
                Description = rule.Hint,
                Content = toggle,
                BorderThickness = rule == ProofCheck.Rules[^1] ? new Thickness(0) : new Thickness(0, 0, 0, 1),
            });
        }

        foreach (var (path, name, icon) in WebLinks.Pages)
        {
            var button = new Button { Content = new IconLabel { Icon = icon, Text = name }, Margin = new Thickness(0, 0, 8, 8) };
            button.Click += (_, _) =>
            {
                if (WebLinks.Of(path) is { } address)
                {
                    Ui.OpenExternal(address);
                }
            };
            WebPagesPanel.Children.Add(button);
        }

        AutostartSwitch.IsCheckedChanged += (_, _) => Apply(() =>
        {
            if (AutostartSwitch.IsChecked == true)
            {
                AutostartService.Enable(App.ExecutablePath);
            }
            else
            {
                AutostartService.Disable();
            }
        });
        TrayRow.Description = TrayBehavior.Description;
        TraySwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { MinimizeToTray = TraySwitch.IsChecked == true }));
        ThemeChoice.SelectionChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { Theme = (ThemeChoice)Math.Max(0, ThemeChoice.SelectedIndex) }));
        AuthorNameBox.LostFocus += (_, _) => Apply(() =>
        {
            if ((AuthorNameBox.Text ?? "").Trim() != SettingsService.Get().AuthorName)
            {
                SettingsService.Update(settings => settings with { AuthorName = AuthorNameBox.Text ?? "" });
            }
        });
        FontChoice.SelectionChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { EditorFont = (EditorFont)Math.Max(0, FontChoice.SelectedIndex) }));
        FontSizeChoice.SelectionChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { EditorFontSize = AppSettings.FontSizeChoices[Math.Max(0, FontSizeChoice.SelectedIndex)] }));
        LineSpacingChoice.SelectionChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { LineSpacing = AppSettings.LineSpacingChoices[Math.Max(0, LineSpacingChoice.SelectedIndex)] }));
        TextWidthChoice.SelectionChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { TextWidth = AppSettings.TextWidthChoices[Math.Max(0, TextWidthChoice.SelectedIndex)] }));
        AutosaveChoice.SelectionChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { AutosaveSeconds = AppSettings.AutosaveChoices[Math.Max(0, AutosaveChoice.SelectedIndex)] }));
        MarkingChoice.SelectionChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { ChangeMarking = (ChangeMarking)Math.Max(0, MarkingChoice.SelectedIndex) }));
        MarksSwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { ShowParagraphMarks = MarksSwitch.IsChecked == true }));
        MarkCheckSwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { MarkCheckWhileWriting = MarkCheckSwitch.IsChecked == true }));
        CheckUpdatesSwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { CheckForUpdates = CheckUpdatesSwitch.IsChecked == true }));
        AutoInstallSwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { InstallUpdatesAutomatically = AutoInstallSwitch.IsChecked == true }));

        SettingsService.Changed += (_, _) => Ui.Post(Load);
        SyncService.StatusChanged += (_, _) => Ui.Post(LoadCloud);
        WebSyncService.StatusChanged += (_, _) => Ui.Post(LoadWeb);
        DataEvents.Changed += (_, change) =>
        {
            if (change.Kind == EntityKind.Project)
            {
                Ui.Post(LoadWeb);
            }
        };
        UpdateCoordinator.Checked += (_, result) => ShowUpdateResult(result);
        Load();
    }

    /// <summary>A sign-in in the browser is waiting for its confirmation (the main window stays open meanwhile).</summary>
    public bool IsSigningInInBrowser => _browserSignIn is not null;

    public void SelectTab(string tab) => Tabs.SelectedItem = tab switch
    {
        EditorTab => EditorTabItem,
        CheckTab => CheckTabItem,
        WebTab => WebTabItem,
        CloudTab => CloudTabItem,
        UpdatesTab => UpdatesTabItem,
        _ => GeneralTabItem,
    };

    /// <summary>Shows the stored settings (again after every change, also from the tray or the sidebar).</summary>
    private void Load()
    {
        _isLoading = true;
        try
        {
            var settings = SettingsService.Get();
            var locked = AccessPolicy.IsConfigurationLocked;
            PolicyNote.IsVisible = locked || AccessPolicy.IsCloudDisabled || AccessPolicy.AreUpdatesDisabled;

            AutostartSwitch.IsChecked = AutostartService.IsEnabled();
            AutostartSwitch.IsEnabled = AutostartService.IsSupported && !locked;
            TraySwitch.IsChecked = settings.MinimizeToTray;
            TraySwitch.IsEnabled = !locked;
            ThemeChoice.SelectedIndex = (int)settings.Theme;
            if (!AuthorNameBox.IsFocused)
            {
                AuthorNameBox.Text = settings.AuthorName;
                AuthorNameBox.Watermark = Environment.UserName;
            }

            FontChoice.SelectedIndex = (int)settings.EditorFont;
            FontSizeChoice.SelectedIndex = AppSettings.FontSizeChoices.ToList().IndexOf(settings.EditorFontSize);
            LineSpacingChoice.SelectedIndex = AppSettings.LineSpacingChoices.ToList().IndexOf(settings.LineSpacing);
            TextWidthChoice.SelectedIndex = AppSettings.TextWidthChoices.ToList().IndexOf(settings.TextWidth);
            AutosaveChoice.SelectedIndex = AppSettings.AutosaveChoices.ToList().IndexOf(settings.AutosaveSeconds);
            MarkingChoice.SelectedIndex = (int)settings.ChangeMarking;
            MarksSwitch.IsChecked = settings.ShowParagraphMarks;
            MarkCheckSwitch.IsChecked = settings.MarkCheckWhileWriting;
            foreach (var (id, toggle) in _ruleSwitches)
            {
                toggle.IsChecked = !settings.DisabledCheckRules.Contains(id);
                toggle.IsEnabled = !locked;
            }

            if (!WebAddressBox.IsFocused)
            {
                WebAddressBox.Text = settings.WebAddress;
            }

            foreach (var control in new Control[] { ThemeChoice, AuthorNameBox, FontChoice, FontSizeChoice, LineSpacingChoice, TextWidthChoice, AutosaveChoice, MarkingChoice,
                         MarksSwitch, MarkCheckSwitch, WebAddressBox, SaveWebButton, CheckUpdatesSwitch, AutoInstallSwitch })
            {
                control.IsEnabled = !locked;
            }

            OpenWebButton.IsEnabled = WebPagesPanel.IsEnabled = settings.WebAddress.Length > 0;
            CheckUpdatesSwitch.IsChecked = settings.CheckForUpdates;
            AutoInstallSwitch.IsChecked = settings.InstallUpdatesAutomatically;
            InstalledVersionText.Text = MatVersion.Value(AppInfo.Version, AppInfo.Channel);
            ChannelText.Text = AppInfo.Channel switch
            {
                "release" => "Release (Branch main)",
                "nightly" => "Nightly (Branch dev)",
                _ => "Lokaler Build – keine Updates",
            };
            LastCheckText.Text = UpdateService.LastCheck is { } last ? Ui.FormatDateTime(last) : "–";
            CheckUpdateButton.IsEnabled = UpdateService.CanUpdate;
            CheckUpdatesSwitch.IsEnabled = AutoInstallSwitch.IsEnabled = UpdateService.CanUpdate && !locked;
            LauncherManagedCard.IsVisible = LauncherLink.IsManaged;

            DataFolderRow.Description = AppPaths.DataDirectory;
            LogFolderRow.Description = AppPaths.LogDirectory;
            LoadCloud();
            LoadWeb();
        }
        finally
        {
            _isLoading = false;
        }
    }

    private void LoadCloud()
    {
        var cloud = SettingsService.Get().Cloud;
        var status = SyncService.Status;
        CloudLogin.IsVisible = !cloud.IsConnected;
        CloudConnected.IsVisible = cloud.IsConnected;
        CloudLogin.IsEnabled = !AccessPolicy.IsCloudDisabled;
        if (AccessPolicy.IsCloudDisabled)
        {
            CloudMessage.Show("Von deiner Organisation festgelegt: die Cloud-Synchronisierung ist ausgeschaltet (Richtlinie DisableCloud).", InfoSeverity.Warning);
        }
        else if (status.State == CloudState.SignedOut)
        {
            CloudMessage.Show(status.Message, InfoSeverity.Warning);
        }

        if (!cloud.IsConnected)
        {
            if (string.IsNullOrEmpty(ServerUrlBox.Text))
            {
                ServerUrlBox.Text = cloud.ServerUrl.Length > 0 ? cloud.ServerUrl : SyncService.DefaultServerUrl;
            }

            if (string.IsNullOrEmpty(UserNameBox.Text))
            {
                UserNameBox.Text = cloud.UserName;
            }

            if (string.IsNullOrEmpty(DeviceNameBox.Text))
            {
                DeviceNameBox.Text = cloud.DeviceName.Length > 0 ? cloud.DeviceName : AppInfo.MachineName;
            }

            return;
        }

        ServerUrlBox.Text = cloud.ServerUrl; // not shown now: after signing out the sign-in starts with it
        CloudServerText.Text = cloud.ServerUrl;
        CloudAccountText.Text = cloud.DisplayName.Length > 0 && cloud.DisplayName != cloud.UserName ? $"{cloud.DisplayName} ({cloud.UserName})" : cloud.UserName;
        CloudDeviceText.Text = cloud.DeviceName;
        CloudStateText.Text = status.Message;
        CloudLastSyncText.Text = status.LastSync is { } last ? Ui.FormatDateTime(last) : "–";
    }

    private void Apply(Action change)
    {
        if (_isLoading)
        {
            return;
        }

        try
        {
            FormErrors.ShowError(this, null, "");
            PageMessage.Hide();
            change();
        }
        catch (BusinessException exception)
        {
            ShowError(exception.Message, exception.Field);
            Load();
        }
    }

    private void ShowError(string message, string? field)
    {
        if (!FormErrors.ShowError(this, field, message))
        {
            PageMessage.Show(message, InfoSeverity.Error);
        }
    }

    private void OnSaveWebClick(object? sender, RoutedEventArgs e)
    {
        WebMessage.Hide();
        Apply(() =>
        {
            var saved = SettingsService.Update(settings => settings with { WebAddress = WebAddressBox.Text ?? "" });
            WebAddressBox.Text = saved.WebAddress;
            WebMessage.Show(saved.WebAddress.Length > 0 ? $"Gespeichert: {saved.WebAddress}" : "Ohne Website: KommasKorrektus arbeitet für sich allein.", InfoSeverity.Success);
        });
    }

    private void OnOpenWebClick(object? sender, RoutedEventArgs e)
    {
        if (WebLinks.Of("/") is { } address)
        {
            Ui.OpenExternal(address);
        }
    }

    /// <summary>A sign-in at the website in the browser waits for its confirmation.</summary>
    public bool IsSigningInAtWeb => _webSignIn is not null;

    private CancellationTokenSource? _webSignIn;
    private string? _webBrowserAddress;

    /// <summary>The website and the state of the sign-in (again on every change of the settings or the sync).</summary>
    private void LoadWeb()
    {
        var settings = SettingsService.Get();
        var connected = WebSyncService.IsConnected;
        var waiting = _webSignIn is not null;
        WebConnected.IsVisible = connected;
        WebLoginActions.IsVisible = !connected && !waiting;
        WebCode.IsVisible = !connected && waiting;
        WebDeviceField.IsVisible = !connected;
        WebAddressBox.IsEnabled = !connected && !waiting && !AccessPolicy.IsConfigurationLocked;
        if (string.IsNullOrEmpty(WebDeviceNameBox.Text))
        {
            WebDeviceNameBox.Text = AppInfo.MachineName;
        }

        if (!connected)
        {
            if (WebSyncService.Status.State == WebState.SignedOut)
            {
                WebMessage.Show(WebSyncService.Status.Message, InfoSeverity.Warning);
            }

            return;
        }

        var status = WebSyncService.Status;
        var linked = ProjectService.List().Where(project => project.IsWebLinked).ToList();
        WebServerText.Text = settings.Web.Address;
        WebAccountText.Text = settings.Web.DisplayName.Length > 0 ? $"{settings.Web.DisplayName} ({settings.Web.Email})" : settings.Web.Email;
        WebDeviceText.Text = settings.Web.DeviceName;
        WebStateText.Text = status.LastSync is { } last ? $"{status.Message} · {Ui.FormatDateTime(last)}" : status.Message;
        WebLinkedText.Text = linked.Count == 0
            ? "Noch kein Projekt – verknüpfe eins unter Projekte › Bearbeiten › Allgemein."
            : string.Join(", ", linked.Select(project => WebSyncService.IsSyncedHere(project) ? project.Title : $"{project.Title} (über {project.WebSyncDeviceName})"));
    }

    /// <summary>The website shows a code, the browser opens, the editor confirms it there; KommasKorrektus waits (Abbrechen ends it).</summary>
    private async void OnWebSignInClick(object? sender, RoutedEventArgs e)
    {
        if (_webSignIn is not null)
        {
            return;
        }

        WebMessage.Hide();
        FormErrors.ShowError(this, null, "");
        _webSignIn = new CancellationTokenSource();
        LoadWeb();
        try
        {
            if (await WebSyncService.ConnectInBrowserAsync(WebAddressBox.Text ?? "", WebDeviceNameBox.Text ?? "", start => Ui.Post(() => ShowWebCode(start)),
                    Ui.OpenExternal, _webSignIn.Token))
            {
                WebMessage.Show("Verbunden. Verknüpfe jetzt ein Projekt mit einem Projekt der Website (Projekte › Bearbeiten › Allgemein).", InfoSeverity.Success);
            }
        }
        catch (BusinessException exception)
        {
            if (!FormErrors.ShowError(this, exception.Field, exception.Message))
            {
                WebMessage.Show(exception.Message, InfoSeverity.Error);
            }
        }
        finally
        {
            _webSignIn.Dispose();
            _webSignIn = null;
            Load();
        }
    }

    /// <summary>The code of a started sign-in at the website, big, with the hint to confirm it there.</summary>
    internal void ShowWebCode(KommasKorrektus.Core.Desktop.DesktopContract.LinkStart start)
    {
        _webBrowserAddress = start.VerificationUrl;
        WebCodeText.Text = start.Code;
        WebLoginActions.IsVisible = false;
        WebCode.IsVisible = true;
        FocusAfterLayout(WebCancelButton);
    }

    private void OnWebOpenLinkClick(object? sender, RoutedEventArgs e)
    {
        if (_webBrowserAddress is not null)
        {
            Ui.OpenExternal(_webBrowserAddress);
        }
    }

    private void OnWebCancelClick(object? sender, RoutedEventArgs e) => _webSignIn?.Cancel();

    private async void OnWebSyncNowClick(object? sender, RoutedEventArgs e)
    {
        WebSyncNowButton.IsEnabled = false;
        try
        {
            await WebSyncService.SyncOnceAsync();
            WebMessage.Show("Abgeglichen.", InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            WebMessage.Show(exception.Message, InfoSeverity.Error);
        }
        finally
        {
            WebSyncNowButton.IsEnabled = true;
            LoadWeb();
        }
    }

    private async void OnWebDisconnectClick(object? sender, RoutedEventArgs e)
    {
        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(this), "Von der Website abmelden?",
                "Dieser Computer gleicht nicht mehr mit der Website ab. Die Verknüpfungen der Projekte und alles auf diesem Computer bleiben; nach einer neuen Anmeldung geht es weiter.",
                "Abmelden", isDestructive: true))
        {
            return;
        }

        await WebSyncService.DisconnectAsync();
        WebMessage.Show("Abgemeldet.", InfoSeverity.Info);
        Load();
    }

    /// <summary>The first way: MatCloud shows a code, the browser opens, the person confirms it there; KommasKorrektus waits (Abbrechen ends it).</summary>
    private async void OnBrowserConnectClick(object? sender, RoutedEventArgs e)
    {
        if (_browserSignIn is not null)
        {
            return;
        }

        CloudMessage.Hide();
        FormErrors.ShowError(this, null, "");
        _browserSignIn = new CancellationTokenSource();
        ServerUrlBox.IsEnabled = DeviceNameBox.IsEnabled = BrowserConnectButton.IsEnabled = ShowPasswordSignInButton.IsEnabled = false;
        try
        {
            if (await SyncService.ConnectInBrowserAsync(ServerUrlBox.Text ?? "", DeviceNameBox.Text ?? "", start => Ui.Post(() => ShowBrowserCode(start)),
                    Ui.OpenExternal, _browserSignIn.Token))
            {
                CloudMessage.Show("Verbunden. Deine Projekte werden jetzt mit der Cloud abgeglichen.", InfoSeverity.Success);
            }
        }
        catch (BusinessException exception)
        {
            if (!FormErrors.ShowError(this, exception.Field, exception.Message))
            {
                CloudMessage.Show(exception.Message, InfoSeverity.Error);
            }
        }
        finally
        {
            _browserSignIn.Dispose();
            _browserSignIn = null;
            ServerUrlBox.IsEnabled = DeviceNameBox.IsEnabled = BrowserConnectButton.IsEnabled = ShowPasswordSignInButton.IsEnabled = true;
            ShowSignInWay(password: false);
            LoadCloud();
        }
    }

    /// <summary>The code of a started sign-in in the browser, big, with the hint to confirm it there.</summary>
    internal void ShowBrowserCode(DeviceLinkStart start)
    {
        _browserAddress = start.VerificationUrl;
        BrowserCodeText.Text = start.Code;
        BrowserSignIn.IsVisible = PasswordSignIn.IsVisible = false;
        BrowserCode.IsVisible = true;
        FocusAfterLayout(CancelLinkButton);
    }

    /// <summary>The way to sign in: in the browser (first) or with user name and password (second).</summary>
    internal void ShowSignInWay(bool password)
    {
        BrowserCode.IsVisible = false;
        BrowserSignIn.IsVisible = !password;
        PasswordSignIn.IsVisible = password;
        BrowserConnectButton.IsDefault = !password;
        ConnectButton.IsDefault = password;
    }

    private void OnShowPasswordSignInClick(object? sender, RoutedEventArgs e)
    {
        ShowSignInWay(password: true);
        FocusAfterLayout(string.IsNullOrEmpty(UserNameBox.Text) ? UserNameBox : PasswordBox);
    }

    private void OnShowBrowserSignInClick(object? sender, RoutedEventArgs e)
    {
        ShowSignInWay(password: false);
        FocusAfterLayout(BrowserConnectButton);
    }

    /// <summary>A control that has just become visible takes the focus once it is laid out (before that it cannot).</summary>
    private static void FocusAfterLayout(Control control) =>
        Dispatcher.UIThread.Post(() => control.Focus(NavigationMethod.Tab), DispatcherPriority.Loaded);

    private void OnOpenLinkClick(object? sender, RoutedEventArgs e)
    {
        if (_browserAddress is not null)
        {
            Ui.OpenExternal(_browserAddress);
        }
    }

    private void OnCancelLinkClick(object? sender, RoutedEventArgs e) => _browserSignIn?.Cancel();

    /// <summary>The second way: user name and password of a local account of MatCloud.</summary>
    private async void OnConnectClick(object? sender, RoutedEventArgs e)
    {
        ConnectButton.IsEnabled = false;
        CloudMessage.Hide();
        try
        {
            FormErrors.ShowError(this, null, "");
            await SyncService.ConnectAsync(ServerUrlBox.Text ?? "", UserNameBox.Text ?? "", PasswordBox.Text ?? "", DeviceNameBox.Text ?? "");
            PasswordBox.Text = "";
            CloudMessage.Show("Verbunden. Deine Projekte werden jetzt mit der Cloud abgeglichen.", InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            if (!FormErrors.ShowError(this, exception.Field, exception.Message))
            {
                CloudMessage.Show(exception.Message, InfoSeverity.Error);
            }
        }
        finally
        {
            ConnectButton.IsEnabled = true;
            LoadCloud();
        }
    }

    private void OnSyncNowClick(object? sender, RoutedEventArgs e) => SyncService.Kick();

    private void OnOpenCloudClick(object? sender, RoutedEventArgs e) => Ui.OpenExternal(SettingsService.Get().Cloud.ServerUrl);

    private async void OnDisconnectClick(object? sender, RoutedEventArgs e)
    {
        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(this), "Von der Cloud abmelden?",
                "Dieser Computer wird aus deinem Cloud-Konto entfernt und gleicht nicht mehr ab. Deine Projekte auf diesem Computer bleiben erhalten.",
                "Abmelden", isDestructive: true))
        {
            return;
        }

        await SyncService.DisconnectAsync();
        CloudMessage.Show("Abgemeldet.", InfoSeverity.Info);
        LoadCloud();
    }

    private async void OnCheckUpdateClick(object? sender, RoutedEventArgs e)
    {
        CheckUpdateButton.IsEnabled = false;
        try
        {
            ShowUpdateResult(await UpdateCoordinator.CheckAsync());
        }
        catch (BusinessException exception)
        {
            UpdateMessage.Show(exception.Message, InfoSeverity.Error);
        }
        finally
        {
            CheckUpdateButton.IsEnabled = UpdateService.CanUpdate;
            LastCheckText.Text = UpdateService.LastCheck is { } last ? Ui.FormatDateTime(last) : "–";
        }
    }

    private void ShowUpdateResult(UpdateCheckResult result)
    {
        _availableUpdate = result.Manifest;
        InstallUpdateButton.IsVisible = result is { IsUpdateAvailable: true, CanInstall: true }; // else the message names the way
        UpdateMessage.Show(result.Message, result.HasFailed ? InfoSeverity.Warning : result.IsUpdateAvailable ? InfoSeverity.Success : InfoSeverity.Info);
    }

    private async void OnInstallUpdateClick(object? sender, RoutedEventArgs e)
    {
        if (_availableUpdate is null)
        {
            return;
        }

        InstallUpdateButton.IsEnabled = CheckUpdateButton.IsEnabled = false;
        UpdateProgress.IsVisible = true;
        try
        {
            await UpdateCoordinator.InstallAsync(_availableUpdate, new Progress<double>(value => UpdateProgress.Value = value), showWindow: true);
        }
        catch (Exception exception) when (exception is BusinessException or HttpRequestException or IOException)
        {
            UpdateMessage.Show($"Das Update ist fehlgeschlagen: {exception.Message}", InfoSeverity.Error);
            InstallUpdateButton.IsEnabled = CheckUpdateButton.IsEnabled = true;
            UpdateProgress.IsVisible = false;
        }
    }

    /// <summary>An app MatLauncher keeps up to date: its page in the launcher (MatLauncher docs/MANAGED-APPS.md).</summary>
    private void OnShowInLauncherClick(object? sender, RoutedEventArgs e) => LauncherLink.ShowInLauncher();

    private void OnReleasePageClick(object? sender, RoutedEventArgs e) => Ui.OpenExternal(UpdateService.ReleasePageUrl(AppInfo.IsLocalBuild ? "release" : AppInfo.Channel));

    private void OnOpenDataFolderClick(object? sender, RoutedEventArgs e) => Ui.OpenExternal(AppPaths.DataDirectory);


    private void OnOpenLogFolderClick(object? sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppPaths.LogDirectory);
        Ui.OpenExternal(AppPaths.LogDirectory);
    }
}
