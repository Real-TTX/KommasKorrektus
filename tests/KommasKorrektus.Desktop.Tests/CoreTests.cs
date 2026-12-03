using KommasKorrektus.Core.Documents;
using KommasKorrektus.Core.Writing;
using KommasKorrektus.Desktop.Core.Business;
using KommasKorrektus.Desktop.Core.Infrastructure;
using KommasKorrektus.Desktop.Core.Models;

namespace KommasKorrektus.Desktop.Tests;

/// <summary>
/// The business layer on its own data folder: projects and the style sheet, the import of Word, PDF and text, passes and versions (the rules of the web app),
/// the files kept in parts, remarks, every export, the check, the permission checks of an archived project, and the settings.
/// </summary>
public sealed class CoreTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    private static Project NewProject(string title = "Probe") =>
        ProjectService.Create(new ProjectInput(title, "Anna Berger", ProjectStatus.InProgress, null, "", 1800, ""));

    [Fact]
    public void A_project_checks_its_fields_and_keeps_its_style_sheet()
    {
        var error = Assert.Throws<BusinessException>(() => ProjectService.Create(new ProjectInput("  ", "", ProjectStatus.Open, null, "", 1800, "")));
        Assert.Equal(nameof(ProjectInput.Title), error.Field);
        error = Assert.Throws<BusinessException>(() => ProjectService.Create(new ProjectInput("A", "", ProjectStatus.Open, null, "", 100, "")));
        Assert.Equal(nameof(ProjectInput.NormPageCharacters), error.Field);

        var project = NewProject();
        var entry = ProjectService.SaveStyleEntry(project.Id, new StyleEntry { Category = StyleCategory.Character, Term = " Jannes " });
        Assert.Equal("Jannes", entry.Term);
        error = Assert.Throws<BusinessException>(() => ProjectService.SaveStyleEntry(project.Id, new StyleEntry { Category = StyleCategory.Character, Term = "jannes" }));
        Assert.Equal(nameof(StyleEntry.Term), error.Field);
        ProjectService.SaveStyleEntry(project.Id, entry with { Decision = "nie Janes" });
        Assert.Equal("nie Janes", Assert.Single(ProjectService.Get(project.Id)!.StyleSheet).Decision);
        ProjectService.DeleteStyleEntry(project.Id, entry.Id);
        Assert.Empty(ProjectService.Get(project.Id)!.StyleSheet);
    }

    [Fact]
    public void A_Word_file_is_imported_with_its_comments_and_kept_for_the_export()
    {
        var project = NewProject();
        var docx = DocxBuilder.FromParagraphs(["Erster Absatz.", "Zweiter Absatz mit Text."]);
        var result = DocumentService.Import(project.Id, "Manuskript.docx", docx);
        Assert.Equal(DocumentKind.Docx, result.Document.Kind);
        Assert.Equal("Manuskript", result.Document.Title);
        Assert.Equal(["Erster Absatz.", "Zweiter Absatz mit Text."], result.Version.Paragraphs);
        Assert.True(result.Version.IsClosed);
        Assert.Equal(VersionOrigin.Import, result.Version.Origin);
        Assert.Equal(6, result.Document.Words);
        Assert.Equal(docx, FileService.Read(result.Document.OriginalFileId!.Value));
    }

    [Fact]
    public void A_large_file_is_kept_in_parts_and_put_together_again()
    {
        var project = NewProject();
        var document = DocumentService.Create(project.Id, "Groß");
        var bytes = new byte[FileService.PartBytes * 2 + 123];
        new Random(7).NextBytes(bytes);
        var stored = FileService.Store(project.Id, document.Id, "gross.docx", bytes);
        Assert.Equal(3, stored.PartCount);
        Assert.Equal(bytes, FileService.Read(stored.Id));
        var part = KkStore.LoadChildren<FilePart>(stored.Id).First();
        KkStore.Delete(EntityKind.FilePart, part.Id, AppClock.Stamp(), keepTombstone: false);
        Assert.Null(FileService.Read(stored.Id)); // a part still on its way: not (yet) a file
    }

    [Fact]
    public void A_text_file_and_a_PDF_that_is_no_PDF_are_read_or_refused_in_German()
    {
        var project = NewProject();
        var text = DocumentService.Import(project.Id, "brief.txt", System.Text.Encoding.UTF8.GetBytes("Hallo Welt.\n\nZweiter Absatz."));
        Assert.Equal(DocumentKind.Text, text.Document.Kind);
        Assert.Null(text.Document.OriginalFileId);
        Assert.Contains("Zweiter Absatz.", text.Version.Paragraphs);
        var error = Assert.Throws<BusinessException>(() => DocumentService.Import(project.Id, "bild.png", [1, 2, 3, 4, 5]));
        Assert.Contains("Dateiformat", error.Message);
        Assert.Throws<BusinessException>(() => DocumentService.Import(project.Id, "leer.txt", []));
    }

    [Fact]
    public void Saves_go_into_the_version_in_work_until_the_pass_is_closed()
    {
        var project = NewProject();
        var document = DocumentService.Create(project.Id, "Kapitel", "Das ist ein Satz.\nNoch einer.");
        var v1 = DocumentService.Latest(document.Id);
        Assert.Equal(1, DocumentService.ReferenceOf(v1));

        var first = DocumentService.SaveText(document.Id, 1, v1.Paragraphs, ["Das ist ein guter Satz.", "Noch einer."]);
        Assert.True(first.IsNewVersion);
        Assert.Equal(2, first.Version.Number);
        Assert.False(first.Version.IsClosed);
        Assert.Equal(1, first.Version.WordsAdded);

        var second = DocumentService.SaveText(document.Id, 2, first.Version.Paragraphs, ["Das ist ein sehr guter Satz.", "Noch einer."]);
        Assert.False(second.IsNewVersion);
        Assert.Equal(2, second.Version.Number);
        Assert.Equal(2, second.Version.WordsAdded); // still counted against version 1
        Assert.Equal(1, DocumentService.ReferenceOf(second.Version));

        var closed = DocumentService.ClosePass(document.Id, "Erster Durchgang");
        Assert.True(closed.IsClosed);
        Assert.Equal(VersionOrigin.Manual, closed.Origin);
        Assert.Equal(2, DocumentService.ReferenceOf(closed));
        Assert.Throws<BusinessException>(() => DocumentService.ClosePass(document.Id));

        var third = DocumentService.SaveText(document.Id, 2, closed.Paragraphs, ["Das ist ein sehr guter Satz.", "Noch einer!"]);
        Assert.Equal(3, third.Version.Number);
        Assert.Equal(3, DocumentService.Get(document.Id)!.CurrentVersion);

        var unchanged = DocumentService.SaveText(document.Id, 3, third.Version.Paragraphs, third.Version.Paragraphs);
        Assert.False(unchanged.IsNewVersion);
        Assert.Equal(3, DocumentService.Versions(document.Id).Count);
    }

    [Fact]
    public void A_text_changed_elsewhere_meanwhile_becomes_a_version_of_its_own()
    {
        var project = NewProject();
        var document = DocumentService.Create(project.Id, "Kapitel", "Eins.");
        var v1 = DocumentService.Latest(document.Id);
        var elsewhere = DocumentService.SaveText(document.Id, 1, v1.Paragraphs, ["Eins, zwei."]);
        var mine = DocumentService.SaveText(document.Id, 1, v1.Paragraphs, ["Eins, drei."]);
        Assert.True(mine.IsConflict);
        Assert.Equal(3, mine.Version.Number);
        Assert.StartsWith("Konflikt", mine.Version.Label);
        var versions = DocumentService.Versions(document.Id);
        Assert.Equal(["Eins, zwei."], versions[1].Paragraphs);
        Assert.True(versions[1].IsClosed);
        Assert.Equal(elsewhere.Version.Id, versions[1].Id);
    }

    [Fact]
    public void A_file_of_the_customer_is_the_next_round_and_an_old_version_comes_back_as_a_new_one()
    {
        var project = NewProject();
        var original = DocxBuilder.FromParagraphs(["Ein Text.", "Zwei Absätze."]);
        var document = DocumentService.Import(project.Id, "text.docx", original).Document;
        DocumentService.SaveText(document.Id, 1, ["Ein Text.", "Zwei Absätze."], ["Ein guter Text.", "Zwei Absätze."]);

        var back = DocumentService.AddCustomerFile(document.Id, "text-kunde.docx", DocxBuilder.FromParagraphs(["Ein guter Text.", "Zwei Absätze, geändert."]));
        Assert.Equal(3, back.Version.Number);
        Assert.Equal(VersionOrigin.Upload, back.Version.Origin);
        Assert.NotNull(back.Version.SourceFileId);
        Assert.True(DocumentService.Version(document.Id, 2).IsClosed);
        Assert.Equal(3, DocumentService.RoundStart(document.Id, 3));
        Assert.Equal(1, DocumentService.RoundStart(document.Id, 2));

        var restored = DocumentService.Restore(document.Id, 1);
        Assert.Equal(4, restored.Number);
        Assert.Equal(VersionOrigin.Restore, restored.Origin);
        Assert.Equal(["Ein Text.", "Zwei Absätze."], restored.Paragraphs);
        Assert.Equal(4, DocumentService.Versions(document.Id).Count);
    }

    [Fact]
    public void Remarks_are_written_ticked_off_and_go_into_Word_as_comments()
    {
        var project = NewProject();
        var original = DocxBuilder.FromParagraphs(["Der Hund bellt laut.", "Die Katze schläft."]);
        var document = DocumentService.Import(project.Id, "tiere.docx", original).Document;
        DocumentService.SaveText(document.Id, 1, ["Der Hund bellt laut.", "Die Katze schläft."], ["Der Hund bellt sehr laut.", "Die Katze schläft."]);
        Assert.Equal(nameof(Remark.Text), Assert.Throws<BusinessException>(() => RemarkService.Add(document.Id, 2, 0, "Hund", " ")).Field);
        var remark = RemarkService.Add(document.Id, 2, 0, "bellt", "Klingt das zu laut?");
        var done = RemarkService.Add(document.Id, 2, 1, "Katze", "Erledigt.");
        RemarkService.SetDone(done.Id, true);
        Assert.Equal(1, RemarkService.OpenByDocument(project.Id)[document.Id]);

        var export = ExportService.Export(new ExportRequest(document.Id, 1, 2, ExportFormat.DocxTracked));
        Assert.EndsWith("(mit Änderungen).docx", export.FileName);
        var comments = DocxComments.Read(export.Bytes);
        var comment = Assert.Single(comments);
        Assert.Equal("Klingt das zu laut?", comment.Text);
        Assert.Equal(["Der Hund bellt sehr laut.", "Die Katze schläft."], DocxReader.ReadParagraphs(ExportService.Export(new ExportRequest(document.Id, 1, 2, ExportFormat.DocxClean)).Bytes));

        RemarkService.Delete(remark.Id);
        Assert.Single(RemarkService.List(document.Id));
    }

    [Fact]
    public void Every_export_makes_its_file()
    {
        SampleProjects.Create();
        var document = DocumentService.List(SampleProjects.ProjectId).First(document => document.Title.StartsWith("Kapitel", StringComparison.Ordinal));
        var latest = DocumentService.Latest(document.Id).Number;
        foreach (var format in Enum.GetValues<ExportFormat>())
        {
            var result = ExportService.Export(new ExportRequest(document.Id, 1, latest, format));
            Assert.True(result.Bytes.Length > 200, $"{format}");
            Assert.EndsWith(ExportService.ExtensionOf(format), result.FileName);
        }

        var path = Path.Combine(_data.Folder, "probe.pdf");
        ExportService.ExportTo(new ExportRequest(document.Id, 1, latest, ExportFormat.PdfChanges), path);
        Assert.Equal("%PDF-", System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(path), 0, 5));
        Assert.Equal(nameof(ExportRequest.FromVersion), Assert.Throws<BusinessException>(() => ExportService.Export(new ExportRequest(document.Id, latest, 1, ExportFormat.Text))).Field);
    }

    [Fact]
    public void The_check_finds_what_a_proofreader_finds_and_knows_the_names_of_the_style_sheet()
    {
        var project = NewProject();
        ProjectService.SaveStyleEntry(project.Id, new StyleEntry { Category = StyleCategory.Place, Term = "Kerrin" });
        var paragraphs = new[] { "Er sagte: \"Komm mit...\" - und ging.", "Das  ist ist ein Test , oder?", "Auf Kehrin regnet es z. B. oft.", "", "" };
        var findings = CheckService.Check(project.Id, paragraphs);
        var rules = findings.Select(finding => finding.Rule).ToHashSet();
        foreach (var rule in new[] { "quotes", "ellipsis", "dash", "spaces", "repeat", "spaceBefore", "names", "nbsp", "empty" })
        {
            Assert.Contains(rule, rules);
        }

        var name = findings.Single(finding => finding.Rule == "names");
        Assert.Equal(("Kehrin", "Kerrin"), (name.Found, name.Fix));
        Assert.Equal("Er sagte: „Komm mit…“ – und ging.", ProofCheck.Apply(paragraphs[0], findings.Where(finding => finding.Paragraph == 0)));

        SettingsService.Update(settings => settings with { DisabledCheckRules = ["names"] });
        Assert.DoesNotContain(CheckService.Check(project.Id, paragraphs), finding => finding.Rule == "names");
    }

    [Fact]
    public void An_archived_project_can_be_read_and_exported_but_not_changed()
    {
        var project = NewProject();
        var document = DocumentService.Create(project.Id, "Text", "Ein Satz.");
        ProjectService.Update(project.Id, new ProjectInput(project.Title, project.Customer, ProjectStatus.Archived, null, "", 1800, ""));
        Assert.Throws<BusinessException>(() => DocumentService.SaveText(document.Id, 1, ["Ein Satz."], ["Zwei Sätze."]));
        Assert.Throws<BusinessException>(() => DocumentService.Create(project.Id, "Neu"));
        Assert.Throws<BusinessException>(() => RemarkService.Add(document.Id, 1, 0, "", "Hallo"));
        Assert.Throws<BusinessException>(() => ProjectService.SaveStyleEntry(project.Id, new StyleEntry { Term = "X" }));
        Assert.NotEmpty(ExportService.Export(new ExportRequest(document.Id, 1, 1, ExportFormat.Text)).Bytes);
        Assert.Single(DocumentService.List(project.Id));
    }

    [Fact]
    public void Deleting_a_project_takes_its_documents_versions_remarks_and_files_with_it()
    {
        var project = NewProject();
        var document = DocumentService.Import(project.Id, "a.docx", DocxBuilder.FromParagraphs(["Text."])).Document;
        RemarkService.Add(document.Id, 1, 0, "", "Hm.");
        ProjectService.Delete(project.Id);
        Assert.Null(ProjectService.Get(project.Id));
        Assert.Null(DocumentService.Get(document.Id));
        foreach (var kind in EntityKinds.All)
        {
            Assert.Empty(KkStore.IdsOf(kind, project.Id));
        }
    }

    [Fact]
    public void The_settings_check_their_values_and_the_web_address()
    {
        Assert.Equal("https://lektorat.example.com", SettingsService.NormalizeWebAddress(" lektorat.example.com/ "));
        Assert.Equal("", SettingsService.NormalizeWebAddress(""));
        Assert.Equal(nameof(AppSettings.WebAddress), Assert.Throws<BusinessException>(() => SettingsService.NormalizeWebAddress("ftp://x")).Field);
        Assert.Throws<BusinessException>(() => SettingsService.Update(settings => settings with { EditorFontSize = 99 }));
        Assert.Throws<BusinessException>(() => SettingsService.Update(settings => settings with { DisabledCheckRules = ["gibt-es-nicht"] }));
        SettingsService.Update(settings => settings with { WebAddress = "lektorat.example.com", AuthorName = " Anna " });
        Assert.Equal("https://lektorat.example.com/Invoices", WebLinks.Of("/Invoices"));
        Assert.Equal("Anna", SettingsService.AuthorName);
        AccessPolicy.UsePolicyReaderForTests(name => name == "LockConfiguration");
        Assert.Throws<BusinessException>(() => SettingsService.Update(settings => settings with { Theme = ThemeChoice.Dark }));
    }

    [Fact]
    public void The_window_place_and_mode_are_remembered_and_a_strange_mode_is_normal()
    {
        Assert.Equal((null, null, "Normal"), (SettingsService.Get().WindowX, SettingsService.Get().WindowY, SettingsService.Get().WindowMode));

        SettingsService.Remember(settings => settings with { WindowX = -1800, WindowY = 120, WindowMode = "Maximized" });
        Assert.Equal((-1800, 120, "Maximized"), (SettingsService.Get().WindowX, SettingsService.Get().WindowY, SettingsService.Get().WindowMode));

        // remembering is no configuration: a locked one does not stop it
        AccessPolicy.UsePolicyReaderForTests(name => name == "LockConfiguration");
        SettingsService.Remember(settings => settings with { WindowMode = "Minimized" });
        Assert.Equal("Normal", SettingsService.Get().WindowMode);
    }

    [Fact]
    public void The_sample_project_has_two_passes_remarks_and_a_style_sheet()
    {
        SampleProjects.Create();
        SampleProjects.Create(); // once only
        Assert.Single(ProjectService.List());
        var chapter = DocumentService.List(SampleProjects.ProjectId).First(document => document.Title.StartsWith("Kapitel", StringComparison.Ordinal));
        var versions = DocumentService.Versions(chapter.Id);
        Assert.Equal(3, versions.Count);
        Assert.True(versions[1].IsClosed);
        Assert.False(versions[2].IsClosed);
        Assert.Equal(2, DocumentService.ReferenceOf(versions[2]));
        Assert.Equal(2, RemarkService.List(chapter.Id).Count);
        Assert.Equal(4, ProjectService.Get(SampleProjects.ProjectId)!.StyleSheet.Count);
    }
}
