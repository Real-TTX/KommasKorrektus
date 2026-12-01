using System.Diagnostics;
using System.Text;
using System.Text.Json;
using KommasKorrektus.Core.Writing;

namespace KommasKorrektus.Tests.Core;

/// <summary>
/// The check of the browser (<c>wwwroot/js/proofcheck.js</c>: the editor of the web app) and the one of the desktop app (<see cref="ProofCheck"/>) have to find the
/// same things in any text, or a manuscript is right in one and wrong in the other.
/// </summary>
public sealed class ProofCheckParityTests
{
    /// <summary>A text as its UTF-16 code units (as proofcheck-parity.mjs writes it).</summary>
    private static string Codes(string text) => "[" + string.Join(",", text.Select(c => (int)c)) + "]";

    private static readonly string[] Pool =
    [
        "Er", "sagte", "das", "dass", "Haus", "ist", "ist", "ja", "ja", "Kerrin", "Kehrin", "Kerin", "kerrin", "Jannes", "Janes", "Rabenwald", "Rabenwalds", ",", ".", ";", ":", "!",
        "?", "\"", "'", "“", "”", "‘", "...", "…", "-", "--", "–", "z.", "B.", "5", "%", "10", "km", "8", "Uhr", "www.example.de", "datei.docx", "(", ")",
        "gibt's", "Annas", " ", "Ofen", "Ofen", "Straße", "ÄRGER",
    ];

    private static List<(string[] Paragraphs, (string Term, string Kind)[] Terms)> Cases()
    {
        var random = new Random(2026);
        var cases = new List<(string[], (string, string)[])>
        {
            (["Er sagte: \"Komm mit...\" - und ging.", "Das  ist ist ein Test , oder?", "Auf Kehrin regnet es z. B. oft.", "", ""], [("Kerrin", "Place")]),
            (["  Leerzeichen am Rand  ", "Ein Satz.Noch einer,der fehlt;so: Wie?Ja!Nein", "5\" Bildschirm und 'Ofen' sowie gibt's"], []),
            (["„Richtig“ und “falsch” und ‘einfach’.", "www.example.de , datei.docx ."], [("Rabenwald", "Character"), ("Kerrin", "Place"), ("Mayer", "Spelling")]),
        };
        for (var i = 0; i < 300; i++)
        {
            var paragraphs = new string[random.Next(1, 5)];
            for (var p = 0; p < paragraphs.Length; p++)
            {
                var text = new StringBuilder();
                var words = random.Next(0, 14);
                for (var w = 0; w < words; w++)
                {
                    text.Append(Pool[random.Next(Pool.Length)]);
                    text.Append(random.Next(6) switch { 0 => "", 1 => "  ", _ => " " });
                }

                paragraphs[p] = text.ToString();
            }

            cases.Add((paragraphs, [("Kerrin", "Place"), ("Jannes", "Character"), ("Rabenwald", "Character")]));
        }

        return cases;
    }

    [NodeFact]
    public void The_browser_and_the_desktop_app_check_alike()
    {
        var cases = Cases();
        var root = Root();
        var file = Path.Combine(Path.GetTempPath(), $"kk-proofcheck-{Guid.NewGuid():N}.json");
        File.WriteAllText(file, JsonSerializer.Serialize(cases.Select(c => new
        {
            paragraphs = c.Paragraphs,
            terms = c.Terms.Select(t => new { term = t.Term, kind = t.Kind }),
        })));
        try
        {
            using var node = Process.Start(new ProcessStartInfo("node", $"\"{Path.Combine(root, "tests", "js", "proofcheck-parity.mjs")}\" \"{file}\"")
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, StandardOutputEncoding = Encoding.UTF8,
            })!;
            var errors = node.StandardError.ReadToEndAsync();
            var output = node.StandardOutput.ReadToEnd();
            Assert.True(node.WaitForExit(60_000), "node did not finish");
            Assert.True(node.ExitCode == 0, errors.GetAwaiter().GetResult());

            var browser = JsonSerializer.Deserialize<List<List<string>>>(output)!;
            Assert.Equal(cases.Count, browser.Count);
            for (var i = 0; i < cases.Count; i++)
            {
                var terms = cases[i].Terms.Select(t => new ProofTerm(t.Term, t.Kind is "Character" or "Place")).ToList();
                var desktop = ProofCheck.Check(cases[i].Paragraphs, terms)
                    .Select(f => $"{f.Rule}:{f.Paragraph}:{f.From}-{f.To}:{Codes(f.Found)}>{(f.Fix is null ? "null" : Codes(f.Fix))}:{(f.Remove ? "true" : "false")}")
                    .ToList();
                Assert.True(desktop.SequenceEqual(browser[i]),
                    $"Case {i}: {JsonSerializer.Serialize(cases[i].Paragraphs)}\nDesktop: {string.Join(" | ", desktop)}\nBrowser: {string.Join(" | ", browser[i])}");
            }
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void A_fix_is_put_in_from_the_back_and_overlapping_ones_are_left_out()
    {
        var text = "Er sagte: \"Komm mit...\" - und ging.";
        var findings = ProofCheck.Check([text]);
        Assert.Equal("Er sagte: „Komm mit…“ – und ging.", ProofCheck.Apply(text, findings));
        Assert.Equal(text, ProofCheck.Apply(text, []));
    }

    private static string Root()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "KommasKorrektus.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new DirectoryNotFoundException("KommasKorrektus.slnx");
    }
}
