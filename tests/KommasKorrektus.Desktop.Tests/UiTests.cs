using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using MatDesktop;
using KommasKorrektus.Desktop.Controls;
using KommasKorrektus.Desktop.Core.Business;
using KommasKorrektus.Desktop.Core.Infrastructure;
using KommasKorrektus.Desktop.Core.Models;
using KommasKorrektus.Desktop.Pages;

[assembly: AvaloniaTestApplication(typeof(KommasKorrektus.Desktop.Tests.UiTestApp))]

namespace KommasKorrektus.Desktop.Tests;

/// <summary>The real app (App.axaml, themes, pages) rendered headless with Skia: real pixels, no screen needed.</summary>
public static class UiTestApp
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>
/// The main window driven like a user would (the projects, the forms, the sections and their keys) and screenshots of every page in light and dark
/// (set KOMMASKORREKTUS_SCREENSHOTS to a folder to keep them; docs/images has the ones of the README, from the snapshot command).
/// </summary>
public sealed class UiTests
{
    private static readonly string? ShotFolder = Environment.GetEnvironmentVariable("KOMMASKORREKTUS_SCREENSHOTS");

    [AvaloniaFact]
    public void Anwendung_ins_Tray_minimieren_turned_off_takes_the_tray_icon_away_and_closing_ends_KommasKorrektus()
    {
        using var data = new TestData();
        var icon = new Avalonia.Controls.TrayIcon();
        Avalonia.Controls.TrayIcon.SetIcons(Application.Current!, [icon]);
        var window = Open();
        var exits = 0;
        window.ExitRequested += (_, _) => exits++;
        try
        {
            // off by default (an editing studio, closed when the work is done): no icon, the X ends KommasKorrektus instead of hiding
            Assert.False(SettingsService.Get().MinimizeToTray);
            TrayBehavior.ApplyTrayIcon();
            Assert.False(icon.IsVisible);
            window.Close();
            Settle(window);
            Assert.Equal(1, exits);
            Assert.True(window.IsVisible);

            // turned on in Einstellungen › Allgemein: the icon is there, the X only hides
            window.ShowSettings();
            Settle(window);
            var page = window.SettingsPage;
            Assert.False(page.TraySwitch.IsChecked);
            Assert.Contains("Schließen beendet KommasKorrektus", page.TrayRow.Description);
            page.TraySwitch.IsChecked = true;
            Settle(window);
            Assert.True(SettingsService.Get().MinimizeToTray);
            TrayBehavior.ApplyTrayIcon();
            Assert.True(icon.IsVisible);
            window.CloseToTrayOrExit();
            Settle(window);
            Assert.False(window.IsVisible);
            Assert.Equal(1, exits);

            // off again: the icon goes, the X ends KommasKorrektus
            window.ShowFromTray();
            Settle(window);
            page.TraySwitch.IsChecked = false;
            Settle(window);
            Assert.False(SettingsService.Get().MinimizeToTray);
            TrayBehavior.ApplyTrayIcon();
            Assert.False(icon.IsVisible);
            window.Close();
            Settle(window);
            Assert.Equal(2, exits);
            Assert.True(window.IsVisible);
        }
        finally
        {
            Avalonia.Controls.TrayIcon.SetIcons(Application.Current!, []);
            icon.Dispose();
        }
    }

    [AvaloniaFact]
    public void Opening_a_project_and_a_document_shows_them_in_the_title_bar_and_every_section_follows()
    {
        using var data = new TestData();
        var other = ProjectService.Create(new ProjectInput("Ein anderes Buch", "", ProjectStatus.Open, null, "", 1800, ""));
        SampleProjects.Create();
        var window = Open();
        Assert.IsType<ProjectsPage>(window.CurrentPage);
        Assert.Equal("Kein Projekt geöffnet", window.WorkHeader);
        Assert.Equal(2, window.ProjectsPage.List.ItemCount);

        window.ProjectsPage.List.SelectedItem = ((IEnumerable<ProjectsPage.ProjectRow>)window.ProjectsPage.List.ItemsSource!).First(row => row.Project.Id == SampleProjects.ProjectId);
        Settle(window);
        window.ProjectsPage.List.ContainerFromItem(window.ProjectsPage.List.SelectedItem!)!.Focus();
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Settle(window);
        Assert.Equal(SampleProjects.ProjectId, window.CurrentProjectId);
        Assert.Equal(SampleProjects.Title, window.WorkHeader);
        Assert.IsType<DocumentsPage>(window.CurrentPage);
        Assert.Equal(2, window.DocumentsPage.List.ItemCount);

        var chapter = ChapterOf(SampleProjects.ProjectId);
        window.DocumentsPage.List.SelectedItem = ((IEnumerable<DocumentsPage.DocumentRow>)window.DocumentsPage.List.ItemsSource!).First(row => row.Document.Id == chapter.Id);
        Settle(window);
        window.DocumentsPage.List.ContainerFromItem(window.DocumentsPage.List.SelectedItem!)!.Focus();
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Settle(window, waitLonger: true);
        Assert.IsType<EditorPage>(window.CurrentPage);
        Assert.Equal($"{SampleProjects.Title} › {chapter.Title}", window.WorkHeader);
        Assert.Equal(chapter.Id, SettingsService.Get().LastDocumentByProject[SampleProjects.ProjectId]);

        // the open project is deleted elsewhere: the window goes back to the projects
        ProjectService.Delete(SampleProjects.ProjectId);
        Settle(window);
        Assert.Null(window.CurrentProjectId);
        Assert.IsType<ProjectsPage>(window.CurrentPage);
        Assert.Equal(other.Id, ((ProjectsPage.ProjectRow)window.ProjectsPage.List.SelectedItem!).Project.Id);
        window.Close();
    }

    [AvaloniaFact]
    public void The_project_form_makes_a_project_and_shows_errors_at_their_field()
    {
        using var data = new TestData();
        var window = Open();
        window.ProjectsPage.ShowNew();
        Settle(window);
        var form = window.ProjectsPage.Form;

        // without a title the error is at the title field and nothing is created
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Settle(window);
        Assert.Equal("Bitte gib dem Projekt einen Titel.", FieldError(form, nameof(ProjectInput.Title)));
        Assert.Empty(ProjectService.List());

        form.TitleBox.Text = "Die Brücke";
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Settle(window);
        var project = Assert.Single(ProjectService.List());
        Assert.Equal(project.Id, window.CurrentProjectId);
        Assert.IsType<DocumentsPage>(window.CurrentPage);
        window.Close();
    }

    [AvaloniaFact]
    public void The_editor_saves_marks_the_changes_takes_one_back_and_corrects_what_the_check_found()
    {
        using var data = new TestData();
        var project = ProjectService.Create(new ProjectInput("Probe", "", ProjectStatus.InProgress, null, "", 1800, ""));
        var document = DocumentService.Create(project.Id, "Text", "Der Hund bellt.\nDie Katze schläft...");
        var window = Open();
        window.OpenDocument(document.Id);
        Settle(window, waitLonger: true);
        var editor = window.EditorPage;
        Assert.Equal(1, editor.ReferenceNumber);

        // a change: marked against version 1, saved with Ctrl+S into version 2 (in work)
        var text = editor.Editor.Editor.Document;
        text.Insert(text.GetLineByNumber(1).Offset + 9, "laut ");
        WaitUntil(window, () => editor.Changes.ItemCount == 1, () => EditorState(editor, data));
        Assert.Equal(1, editor.Changes.ItemCount);
        Assert.True(editor.IsDirty);
        editor.Editor.FocusText();
        window.KeyPressQwerty(PhysicalKey.S, CommandModifier);
        Settle(window);
        Assert.False(editor.IsDirty);
        Assert.Equal(2, editor.BaseNumber);
        Assert.Equal(["Der Hund laut bellt.", "Die Katze schläft..."], DocumentService.Latest(document.Id).Paragraphs);
        Assert.Equal(1, editor.ReferenceNumber); // fixed while the pass is open

        // taking the change back
        editor.TakeBack(editor.Places[0]);
        WaitUntil(window, () => editor.Changes.ItemCount == 0, () => EditorState(editor, data));
        Assert.Equal("Der Hund bellt.", editor.Editor.Paragraphs[0]);

        // the check: three dots become one sign
        editor.PanelTabs.SelectedIndex = 1;
        WaitUntil(window, () => editor.Findings.ItemCount > 0, () => EditorState(editor, data));
        var ellipsis = editor.Findings.Items.OfType<KommasKorrektus.Core.Writing.ProofFinding>().Single(finding => finding.Rule == "ellipsis");
        editor.Fix(ellipsis);
        WaitUntil(window, () => editor.Editor.Paragraphs[1].EndsWith('…'), () => EditorState(editor, data));
        Assert.Equal("Die Katze schläft…", editor.Editor.Paragraphs[1]);
        Assert.True(editor.SaveNow());

        // closing the pass: the changes are counted from the closed version from now on
        editor.ClosePass();
        Settle(window);
        Assert.Equal(2, editor.ReferenceNumber);
        Assert.True(DocumentService.Latest(document.Id).IsClosed);
        Save(window, "editor");
        window.Close();
    }

    [AvaloniaFact]
    public void The_editor_shows_what_was_taken_away_in_the_text_and_the_version_before_beside_it()
    {
        using var data = new TestData();
        var project = ProjectService.Create(new ProjectInput("Probe", "", ProjectStatus.InProgress, null, "", 1800, ""));
        var document = DocumentService.Create(project.Id, "Text", "Der alte Hund bellt laut.\nDie Katze schläft.");
        var window = Open();
        window.OpenDocument(document.Id);
        Settle(window, waitLonger: true);
        var editor = window.EditorPage;

        // "alte" becomes "junge": the new word green in the text, the old one struck through right before it – shown, never part of the text
        var text = editor.Editor.Editor.Document;
        text.Replace(4, "alte".Length, "junge");
        WaitUntil(window, () => editor.Changes.ItemCount == 1, () => EditorState(editor, data));
        var ghost = Assert.Single(editor.Editor.Ghosts);
        Assert.Equal(("alte", 4), (ghost.Text, ghost.Offset));
        Assert.Equal(["Der junge Hund bellt laut.", "Die Katze schläft."], editor.Editor.Paragraphs);
        var textView = editor.Editor.Editor.TextArea.TextView;
        var line = textView.GetOrConstructVisualLine(text.GetLineByNumber(1));
        Assert.Contains(line.Elements, element => element.DocumentLength == 0 && element.VisualLength == "alte".Length);

        // the simple marking keeps only the bar
        editor.Editor.SetChanges(editor.Places, new HashSet<int> { 0 }, ChangeMarking.Simple);
        Assert.Empty(editor.Editor.Ghosts);
        editor.Editor.SetChanges(editor.Places, new HashSet<int> { 0 }, ChangeMarking.All);

        // "Vergleichen": the version before beside the text, read-only, what was taken away marked there; Alt+V puts it away again (remembered)
        editor.SetBeside(true);
        Settle(window, waitLonger: true);
        Assert.True(editor.Beside.IsVisible);
        Assert.Equal(["Der alte Hund bellt laut.", "Die Katze schläft."], editor.Beside.Paragraphs);
        Assert.True(editor.Beside.IsReadOnly);
        Assert.True(SettingsService.Get().ShowsVersionBeside);
        editor.Editor.FocusText();
        window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.Alt);
        Settle(window);
        Assert.False(editor.IsBesideShown);
        Assert.False(SettingsService.Get().ShowsVersionBeside);
        Save(window, "editor-beside");
        window.Close();
    }

    [Fact]
    public void The_two_sides_of_a_comparison_scroll_paragraph_by_paragraph()
    {
        // old: A B C D – new: A X B D (X put in, C taken away)
        var places = KommasKorrektus.Core.Diff.DocumentDiff.CompareWithPlaces(["Anfang.", "Mitte.", "Weiter.", "Ende."], ["Anfang.", "Neu dazu.", "Mitte.", "Ende."]).Places;
        Assert.Equal(0, EditorPage.PairedParagraph(places, 0, fromNew: true));
        Assert.Equal(1, EditorPage.PairedParagraph(places, 2, fromNew: true));   // "Mitte." stands across from "Mitte."
        Assert.Equal(3, EditorPage.PairedParagraph(places, 3, fromNew: true));   // "Ende." across from "Ende."
        Assert.Equal(2, EditorPage.PairedParagraph(places, 1, fromNew: false));  // and back
        Assert.Equal(3, EditorPage.PairedParagraph(places, 3, fromNew: false));
        Assert.Equal(5, EditorPage.PairedParagraph([], 5, fromNew: true));       // no change: the same paragraph
    }

    [AvaloniaFact]
    public void A_row_of_buttons_that_does_not_fit_shows_their_icons_before_it_wraps()
    {
        var first = PageParts.Button("save", "Speichern", "MatButton.Primary");
        var second = PageParts.Button("edit", "Im Editor öffnen");
        var third = PageParts.Button("x", "Zurück");
        var bar = new ActionBar { Children = { first, second, third } };
        var window = new Window { Width = 220, Height = 200, Content = bar };
        window.Show();
        Settle(window);
        Assert.True(bar.IsCompact);
        Assert.True(((IconLabel)first.Content!).IsTextVisible);                  // the first keeps its text
        Assert.False(((IconLabel)second.Content!).IsTextVisible);
        Assert.Equal("Im Editor öffnen", ToolTip.GetTip(second));
        Assert.Equal("Im Editor öffnen", Avalonia.Automation.AutomationProperties.GetName(second));

        window.Width = 900;
        Settle(window);
        Assert.False(bar.IsCompact);
        Assert.True(((IconLabel)second.Content!).IsTextVisible);
        Assert.Null(ToolTip.GetTip(second));
        window.Close();
    }

    [AvaloniaFact]
    public void Maximized_the_window_keeps_its_content_off_the_hidden_frame()
    {
        // Windows hides the frame of a maximized window with its own title bar past the screen: the content keeps that much away (the status bar
        // of the editor was cut off at the bottom)
        using var data = new TestData();
        var window = Open();
        window.WindowState = WindowState.Maximized;
        Settle(window);
        Assert.Equal(window.OffScreenMargin, window.Padding);
        window.WindowState = WindowState.Normal;
        Settle(window);
        Assert.Equal(default, window.Padding);
        window.Close();
    }

    [AvaloniaFact]
    public void The_window_starts_where_it_was_and_centred_in_its_default_size_when_that_is_off_the_screens()
    {
        using var data = new TestData();
        var probe = new MainWindow();
        var screen = probe.ScreenAreas().Single(area => area.IsPrimary);
        probe.Close();

        // on the screen: where it was, and a move, a resize and maximising are remembered
        SettingsService.Remember(settings => settings with { WindowX = screen.X + 30, WindowY = screen.Y + 20, WindowWidth = 900, WindowHeight = 600 });
        var window = new MainWindow();
        window.ShowFromTray();
        Settle(window);
        Assert.Equal(new PixelPoint(screen.X + 30, screen.Y + 20), window.Position);
        Assert.Equal((900d, 600d), (window.Width, window.Height));

        window.Position = new PixelPoint(screen.X + 50, screen.Y + 40);
        window.Width = 1000;
        Settle(window);
        window.CapturePlacement();
        window.WindowState = WindowState.Maximized;
        Settle(window);
        window.CapturePlacement();
        var saved = SettingsService.Get();
        Assert.Equal((screen.X + 50, screen.Y + 40, 1000d, 600d, "Maximized"), (saved.WindowX, saved.WindowY, saved.WindowWidth, saved.WindowHeight, saved.WindowMode));
        window.Close();

        // on a screen that is gone: maximised again (its content off the hidden frame), its normal bounds the default size centred on the primary screen
        SettingsService.Remember(settings => settings with { WindowX = screen.Right + 4000, WindowY = screen.Y, WindowWidth = 2400, WindowHeight = 1500 });
        var again = new MainWindow();
        var defaults = new AppSettings();
        var (width, height) = (Math.Min(defaults.WindowWidth, screen.Width / screen.Scaling), Math.Min(defaults.WindowHeight, screen.Height / screen.Scaling));
        Assert.Equal(WindowState.Maximized, again.WindowState);
        Assert.Equal(again.OffScreenMargin, again.Padding);
        Assert.Equal((width, height), (again.Width, again.Height));
        Assert.True(MatWindowPlacement.IsVisible(again.Position.X, again.Position.Y, again.Width, again.Height, [screen]));

        // normal and off the screens: centred in the default size
        SettingsService.Remember(settings => settings with { WindowMode = "Normal" });
        var normal = new MainWindow();
        Assert.Equal(WindowState.Normal, normal.WindowState);
        Assert.Equal((width, height), (normal.Width, normal.Height));
        Assert.Equal(screen.X + ((screen.Width - (int)Math.Round(width * screen.Scaling)) / 2), normal.Position.X);
        again.Close();
        normal.Close();
    }

    [AvaloniaFact]
    public void A_remark_is_written_in_the_editor_and_listed_in_the_document()
    {
        using var data = new TestData();
        var project = ProjectService.Create(new ProjectInput("Probe", "", ProjectStatus.InProgress, null, "", 1800, ""));
        var document = DocumentService.Create(project.Id, "Text", "Der Hund bellt.");
        var window = Open();
        window.OpenDocument(document.Id);
        Settle(window, waitLonger: true);
        var editor = window.EditorPage;
        editor.Editor.Select(4, 8);
        editor.StartRemark();
        Settle(window);
        Assert.Equal(2, editor.PanelTabs.SelectedIndex);
        editor.SaveRemark("Welcher Hund?");
        Settle(window);
        var remark = Assert.Single(RemarkService.List(document.Id));
        Assert.Equal(("Hund", "Welcher Hund?"), (remark.Quote, remark.Text));
        Assert.Equal(1, editor.Remarks.List.ItemCount);

        window.ShowDocuments();
        window.DocumentsPage.ShowEdit(document.Id, DocumentForm.RemarksTab);
        Settle(window);
        Assert.Equal(1, window.DocumentsPage.Form.Remarks.List.ItemCount);
        window.Close();
    }

    [AvaloniaFact]
    public void Every_page_renders_in_light_and_dark_and_the_keys_switch_the_sections()
    {
        using var data = new TestData();
        SampleProjects.Create();
        var chapter = ChapterOf(SampleProjects.ProjectId);
        SettingsService.RememberDocument(SampleProjects.ProjectId, chapter.Id);
        foreach (var theme in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark })
        {
            Application.Current!.RequestedThemeVariant = theme;
            var window = Open();
            Assert.IsType<DocumentsPage>(window.CurrentPage);
            Save(window, $"documents-{theme}");
            var pages = new (PhysicalKey Key, Type Page, string Name)[]
            {
                (PhysicalKey.Digit1, typeof(ProjectsPage), "projects"),
                (PhysicalKey.Digit3, typeof(EditorPage), "editor"),
                (PhysicalKey.Digit4, typeof(ComparePage), "compare"),
                (PhysicalKey.Digit5, typeof(ExportPage), "export"),
                (PhysicalKey.Comma, typeof(SettingsPage), "settings"),
                (PhysicalKey.Digit2, typeof(DocumentsPage), "documents-again"),
            };
            foreach (var (key, page, name) in pages)
            {
                window.KeyPressQwerty(key, CommandModifier);
                Settle(window, waitLonger: true);
                Assert.IsType(page, window.CurrentPage);
                Save(window, $"{name}-{theme}");
            }

            Assert.True(window.ComparePage.Rows.ItemCount > 0);
            Assert.Equal(6, window.ExportPage.FormatList.ItemCount);
            window.Close();
        }

        Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Default;
    }

    private static Document ChapterOf(Guid projectId) =>
        DocumentService.List(projectId).First(document => document.Title.StartsWith("Kapitel", StringComparison.Ordinal));

    [AvaloniaFact]
    public void The_snapshot_draws_every_window_in_light_and_dark_at_its_natural_size()
    {
        using var data = new TestData();
        var folder = Path.Combine(data.Folder, "snapshot");
        var report = Snapshot.Render(folder);

        // Every picture is written – only the setup assistant is left out where it does not exist (macOS).
        Assert.Equal(Snapshot.FileNames.Order(), report.Written.Concat(report.Skipped.Select(skipped => skipped.File)).Order());
        Assert.All(report.Skipped, skipped => Assert.StartsWith("setup-", skipped.File));
        if (OperatingSystem.IsWindows())
        {
            Assert.Empty(report.Skipped);
        }

        foreach (var name in report.Written)
        {
            Assert.True(new FileInfo(Path.Combine(folder, name)).Length > 0, name);
        }

        // 1x, the size the windows have on screen; the pictures the launcher's store shows are there.
        Assert.Equal((1360, 860), PictureSize(folder, "main-editor-dark.png"));
        Assert.Contains("main-projects-light.png", report.Written);
        Assert.Contains("main-compare-light.png", report.Written);
        Assert.Contains("main-check-light.png", report.Written);
        Assert.Equal((64, 64), PictureSize(folder, "tray-icon-windows.png"));

        // Clock, version and computer name run and read as before.
        Assert.Null(AppClock.Pinned);
        Assert.NotEqual(Snapshot.Version, AppInfo.Version);
    }

    [AvaloniaFact]
    public void The_word_mark_reads_KommasKorrektus_in_the_title_bar_on_About_and_in_the_setup()
    {
        // "Kommas" and "Korrektus" in the accent: one word mark everywhere (no name of another app left over from a template)
        using var data = new TestData();
        var window = Open();
        Assert.Equal(["KommasKorrektus"], WordMarks(window));
        window.ShowAbout();
        Settle(window);
        Assert.Equal(["KommasKorrektus", "KommasKorrektus"], WordMarks(window));
        window.Close();

        if (OperatingSystem.IsWindows())
        {
            var setup = Setup.KommasKorrektusSetup.Create(false, false, AppInfo.Version, @"C:\Users\Anna\AppData\Local\Programs\KommasKorrektus", _ => Task.CompletedTask);
            setup.Show();
            Settle(setup);
            Assert.Equal(["KommasKorrektus"], WordMarks(setup));
            setup.Close();
        }
    }

    /// <summary>The texts of the word marks of a window: text blocks whose first run is "Kommas".</summary>
    private static List<string> WordMarks(Window window) =>
        Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window).OfType<TextBlock>()
            .Where(text => text.Inlines?.OfType<Avalonia.Controls.Documents.Run>().FirstOrDefault()?.Text == "Kommas")
            .Select(text => string.Concat(text.Inlines!.OfType<Avalonia.Controls.Documents.Run>().Select(run => run.Text)))
            .ToList();

    [AvaloniaFact]
    public void The_version_reads_the_same_everywhere()
    {
        using var data = new TestData();
        var expected = MatVersion.Format(AppInfo.Version, AppInfo.Channel);
        Assert.Matches(@"^Version \S+ · (release|nightly|local)$", expected);

        // SETUP-07: at the foot of the menu (it opens About), in About and in the footer of the setup.
        var window = Open();
        Assert.Equal(expected, window.Sidebar.VersionText);
        window.VersionButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Settle(window);
        Assert.Equal(expected, Assert.IsType<AboutPage>(window.CurrentPage).VersionText.Text);
        window.Close();

        if (OperatingSystem.IsWindows())
        {
            foreach (var (uninstall, update) in new[] { (false, false), (false, true), (true, false) })
            {
                var setup = Setup.KommasKorrektusSetup.Create(uninstall, update, AppInfo.Version, @"C:\Users\Anna\AppData\Local\Programs\KommasKorrektus", _ => Task.CompletedTask);
                Assert.Equal(expected, setup.VersionText.Text);
            }
        }
    }

    [AvaloniaFact]
    public void The_tray_menu_has_the_order_of_every_tray()
    {
        using var data = new TestData();
        SampleProjects.Create();
        SettingsService.Remember(settings => settings with { LastProjectId = SampleProjects.ProjectId, LastDocumentByProject = new Dictionary<Guid, Guid> { [SampleProjects.ProjectId] = ChapterOf(SampleProjects.ProjectId).Id } });
        ProjectService.Create(new ProjectInput("Zweites Buch", "", ProjectStatus.Open, null, "", 1800, ""));
        using var tray = new Tray.TrayIcon(App.Instance);
        var roles = tray.Menu.Build().Select(entry => entry.Role).ToList();

        // TRAY-01: name and version, the state, Open, KommasKorrektus's own items, Settings and the log folder, Quit last; no Uninstall.
        Assert.Equal(
            [MatTrayRole.Title, MatTrayRole.State, MatTrayRole.Separator, MatTrayRole.Open, MatTrayRole.Separator],
            roles.Take(5));
        Assert.Equal([MatTrayRole.Settings, MatTrayRole.LogFolder, MatTrayRole.Separator, MatTrayRole.Quit], roles.TakeLast(4));
        var entries = tray.Menu.Build();
        Assert.Equal($"KommasKorrektus {AppInfo.Version}", entries[0].Text);
        Assert.Equal("KommasKorrektus öffnen", entries[3].Text);
        Assert.Contains(entries, entry => entry.Role == MatTrayRole.Own && entry.Text.StartsWith("Weiter: Kapitel 1", StringComparison.Ordinal));
        Assert.Contains(entries, entry => entry.Role == MatTrayRole.Own && entry.Text == "Zweites Buch");
        Assert.Contains(entries, entry => entry.Role == MatTrayRole.Own && entry.Text == "Dokument importieren …");
        Assert.Equal("Beenden", entries[^1].Text);

        // An update waiting adds "Update installieren …" before the separator above Quit.
        tray.SetUpdateAvailable(true);
        Assert.Equal(MatTrayRole.InstallUpdate, tray.Menu.Build()[^3].Role);
    }

    [Fact]
    public void No_window_writes_a_colour_of_its_own()
    {
        // DESK-02: every colour of the chrome comes from MatDesktop's theme; the one value KommasKorrektus gives is its accent (App.Accent). The
        // colours of the DATA (cards, events, elements) are the validated palette in Core (DataPalette).
        var source = Path.Combine(Repository.Root, "src", "KommasKorrektus.Desktop");
        var files = Directory.EnumerateFiles(source, "*.*", SearchOption.AllDirectories)
            .Where(file => file.EndsWith(".cs", StringComparison.Ordinal) || file.EndsWith(".axaml", StringComparison.Ordinal))
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}MatDesktop{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                           && !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                           && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
        var literal = new System.Text.RegularExpressions.Regex(@"#[0-9A-Fa-f]{6}\b|#[0-9A-Fa-f]{8}\b|\bColor\.(Parse|FromRgb|FromArgb)|\bColors\.\w+|\bBrushes\.\w+");
        var findings = files
            .SelectMany(file => File.ReadAllLines(file).Select((line, index) => (file, line, index)))
            .Where(item => literal.IsMatch(item.line) && !item.line.Contains("public const string Accent", StringComparison.Ordinal))
            .Select(item => $"{Path.GetRelativePath(source, item.file)}:{item.index + 1}: {item.line.Trim()}")
            .ToList();
        Assert.Empty(findings);
    }

    [Fact]
    public void The_copy_of_MatDesktop_is_unchanged()
    {
        // MatDesktop is copied from MatDesign (node tools/matdesktop-copy.js src/KommasKorrektus there) and never edited here: every
        // file matches the hash its manifest names.
        var folder = Path.Combine(Repository.Root, "src", "KommasKorrektus.Desktop", "MatDesktop");
        var lines = File.ReadAllLines(Path.Combine(folder, "matdesktop.version"));
        Assert.StartsWith("MatDesktop ", lines[0]);
        foreach (var line in lines.Skip(1).Where(line => line.Length > 0))
        {
            var (hash, file) = (line[..64], line[66..]);
            var text = File.ReadAllText(Path.Combine(folder, file)).Replace("\r\n", "\n", StringComparison.Ordinal);
            var actual = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
            Assert.True(hash == actual, $"MatDesktop/{file} was changed: copy it again from MatDesign instead of editing it");
        }
    }

    [Fact]
    public void The_copy_of_the_MatCloud_contract_is_unchanged()
    {
        // The contract of MatCloud is copied from there (node ../MatCloud/tools/contract-copy.js src/KommasKorrektus.Desktop.Core) and never edited here:
        // every file matches the hash its manifest names (SHA-256 of the text with LF line ends, the header line included), and the folder
        // has no file the manifest does not name.
        var folder = Path.Combine(Repository.Root, "src", "KommasKorrektus.Desktop.Core", "MatCloud");
        var lines = File.ReadAllLines(Path.Combine(folder, "matcloud.version"));
        Assert.StartsWith("MatCloud.Contract ", lines[0]);
        var listed = new List<string>();
        foreach (var line in lines.Skip(1).Where(line => line.Length > 0))
        {
            var (hash, file) = (line[..64], line[66..]);
            listed.Add(file);
            var text = File.ReadAllText(Path.Combine(folder, file)).Replace("\r\n", "\n", StringComparison.Ordinal);
            Assert.StartsWith("// MatCloud.Contract ", text);
            var actual = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
            Assert.True(hash == actual, $"MatCloud/{file} was changed: copy the contract again from MatCloud instead of editing it");
        }

        var present = Directory.GetFiles(folder, "*.cs", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(folder, file).Replace('\\', '/'));
        Assert.Equal(listed.Order(), present.Order());
    }


    private static string? FieldError(Control root, string field) =>
        Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(root).OfType<MatFormField>()
            .First(candidate => KommasKorrektus.Desktop.Controls.FormErrors.GetField(candidate) == field).Error;

    private static (int Width, int Height) PictureSize(string folder, string name)
    {
        using var codec = SkiaSharp.SKCodec.Create(Path.Combine(folder, name));
        return (codec.Info.Width, codec.Info.Height);
    }

    private static RawInputModifiers CommandModifier => OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

    private static MainWindow Open(double width = 1360, double height = 860)
    {
        SettingsService.Remember(settings => settings with { WindowWidth = width, WindowHeight = height });
        var window = new MainWindow { Width = width, Height = height };
        window.ShowFromTray();
        window.Width = width;
        window.Height = height;
        Settle(window);
        return window;
    }

    /// <summary>
    /// Runs the dispatcher until the condition holds (background work), at most fifteen seconds (the first editor of a run on a slow runner) – then the
    /// test fails HERE, with what <paramref name="state"/> tells, instead of at a later check that only says "empty". A DispatcherTimer never ticks in
    /// this loop (only the dispatcher's own loop fires timers); what a test waits for must come back through the queue.
    /// </summary>
    private static void WaitUntil(Window window, Func<bool> condition, Func<string>? state = null)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.Elapsed >= TimeSpan.FromSeconds(15))
            {
                Assert.Fail($"Waited {watch.Elapsed.TotalSeconds:0.0} s in vain. {state?.Invoke()}");
            }

            Settle(window);
        }
    }

    /// <summary>What the editor knows, and the app's log, for the message of a wait that ran out (on a runner nobody can look at).</summary>
    private static string EditorState(EditorPage editor, TestData data)
    {
        object? Field(string name) => typeof(EditorPage).GetField(name, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.GetValue(editor);
        var logs = Directory.GetFiles(data.Folder, "*.log", SearchOption.AllDirectories).Select(File.ReadAllText);
        return $"Text version {Field("_textVersion")}, analysed {Field("_analyzedVersion")}, changes {editor.Changes.ItemCount}, findings {editor.Findings.ItemCount}, " +
               $"paragraphs [{string.Join(" | ", editor.Editor.Paragraphs)}]\nLog:\n{string.Join("\n", logs)}";
    }

    private static void Settle(Window window, bool waitLonger = false)
    {
        for (var round = 0; round < (waitLonger ? 30 : 8); round++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(waitLonger ? 30 : 15);
        }

        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static void Save(Window window, string name)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (ShotFolder is null)
        {
            return;
        }

        Directory.CreateDirectory(ShotFolder);
        frame.Save(Path.Combine(ShotFolder, $"{name}.png"));
    }
}
