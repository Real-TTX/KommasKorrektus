using System.Globalization;
using System.Text.RegularExpressions;

namespace KommasKorrektus.Core.Writing;

/// <summary>A rule of the check: its id (as in the browser's proofcheck.js), what it is called and why it is there.</summary>
public sealed record ProofRule(string Id, string Title, string Hint);

/// <summary>
/// One place the check found: the rule, the paragraph and the stretch in it (<see cref="To"/> exclusive), what stands there and what it should be. <see cref="Fix"/> null and
/// <see cref="Remove"/> true: the paragraph goes (an empty paragraph too many).
/// </summary>
public sealed record ProofFinding(string Rule, int Paragraph, int From, int To, string Found, string? Fix, bool Remove, string Hint);

/// <summary>A name or a spelling of the style sheet the check holds the text to; <see cref="IsName"/>: a character or a place (only those are compared letter by letter).</summary>
public sealed record ProofTerm(string Term, bool IsName);

/// <summary>
/// What an editor or a proofreader looks for in a German manuscript by hand: spaces (twice, before a punctuation mark, missing after one, at the edges of a paragraph), the
/// quotation marks (straight ones, English ones, apostrophes), the ellipsis and the dash, the protected space (z. B., 5 %), a word that stands twice in a row, empty paragraphs,
/// and names that differ a letter from the spelling of the style sheet. The same rules as the browser's <c>wwwroot/js/proofcheck.js</c> (the editor of the web app); change one,
/// change the other. They are careful on purpose: what is found is something a person decides with one click, not something that is changed on its own.
/// </summary>
public static partial class ProofCheck
{
    private const int MaxPerRule = 2000;
    private const char Nbsp = (char)0xa0;
    private const char Low9 = (char)0x201e;       // „
    private const char High6 = (char)0x201c;      // “
    private const char High9 = (char)0x201d;      // ”
    private const char SingleLow9 = (char)0x201a; // ‚
    private const char SingleHigh6 = (char)0x2018; // ‘
    private const char Apostrophe = (char)0x2019; // ’
    private const char Ellipsis = (char)0x2026;   // …
    private const char EnDash = (char)0x2013;     // –

    /// <summary>The rules, in the order they are shown.</summary>
    public static readonly IReadOnlyList<ProofRule> Rules =
    [
        new("spaces", "Mehrfache Leerzeichen", "Zwei oder mehr Leerzeichen hintereinander."),
        new("edges", "Leerzeichen am Rand", "Leerzeichen am Anfang oder am Ende eines Absatzes."),
        new("spaceBefore", "Leerzeichen vor Satzzeichen", "Vor Komma, Punkt, Semikolon, Doppelpunkt, Frage- und Ausrufezeichen steht kein Leerzeichen."),
        new("spaceAfter", "Leerzeichen nach Satzzeichen fehlt", "Nach Komma, Semikolon, Ausrufe- und Fragezeichen und nach einem Satzende folgt ein Leerzeichen."),
        new("quotes", "Anführungszeichen", "Deutsche Anführungszeichen sind „so“ und ‚so‘, der Apostroph ist ’."),
        new("ellipsis", "Auslassungspunkte", "Drei Punkte sind ein Zeichen: …"),
        new("dash", "Gedankenstrich", "Zwischen Leerzeichen steht der Gedankenstrich –, kein Bindestrich."),
        new("nbsp", "Geschütztes Leerzeichen", "In „z. B.“ und zwischen Zahl und Einheit (5 %, 10 km, 8 Uhr) darf die Zeile nicht umbrechen."),
        new("repeat", "Wort doppelt", "Dasselbe Wort steht zweimal hintereinander."),
        new("empty", "Leere Absätze", "Mehrere leere Absätze hintereinander (Abstand gehört in die Formatierung)."),
        new("names", "Schreibweise von Namen", "Ein Wort, das sich nur um einen Buchstaben von einem Namen des Stilblatts unterscheidet."),
    ];

    private static readonly HashSet<string> Interjections = new(StringComparer.Ordinal)
    {
        "ja", "nein", "na", "so", "la", "da", "ha", "ho", "hm", "nun", "bla", "tick", "tack", "hui", "ach", "oh", "hey", "ah", "oha", "pst", "piep", "tuck", "wau", "buh",
        "mäh", "muh", "bumm", "peng", "klopf", "hopp", "brr", "pfui", "hurra", "ja-ja", "immer", "sehr", "ganz", "noch", "wieder", "weit", "tief", "lang", "laut", "leise",
        "schnell", "langsam",
    };

    public static ProofRule RuleOf(string id) => Rules.FirstOrDefault(rule => rule.Id == id) ?? new ProofRule(id, id, "");

    /// <summary>
    /// The findings of a text, in the order of the text. <paramref name="paragraphs"/> are the texts (a line break inside one as U+2028), <paramref name="terms"/> the style
    /// sheet; <paramref name="rules"/> limits the check to these rule ids (null: all). A rule that finds more than 2000 places stops there.
    /// </summary>
    public static IReadOnlyList<ProofFinding> Check(IReadOnlyList<string> paragraphs, IReadOnlyList<ProofTerm>? terms = null, IReadOnlySet<string>? rules = null)
    {
        var findings = new List<ProofFinding>();
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        void Add(string rule, int n, int from, int to, string found, string? fix, bool remove = false)
        {
            if (rules is not null && !rules.Contains(rule))
            {
                return;
            }

            counts[rule] = counts.GetValueOrDefault(rule) + 1;
            if (counts[rule] > MaxPerRule)
            {
                return;
            }

            findings.Add(new ProofFinding(rule, n, from, to, found, fix, remove, RuleOf(rule).Hint));
        }

        for (var n = 0; n < paragraphs.Count; n++)
        {
            var text = paragraphs[n];
            CheckParagraph(text, n, Add);
            if (n > 0 && text.Length == 0 && paragraphs[n - 1].Length == 0)
            {
                Add("empty", n, 0, 0, "", null, remove: true);
            }
        }

        CheckNames(paragraphs, terms, Add);
        return [.. findings.OrderBy(f => f.Paragraph).ThenBy(f => f.From)];
    }

    /// <summary>A paragraph with the fixes of some of its findings put in (from the back, so the places in front stay right). Findings that overlap a later one are skipped.</summary>
    public static string Apply(string paragraph, IEnumerable<ProofFinding> findings)
    {
        var text = paragraph;
        var limit = int.MaxValue;
        foreach (var finding in findings.Where(f => f.Fix is not null).OrderByDescending(f => f.From))
        {
            if (finding.To > limit || finding.To > text.Length || text[finding.From..finding.To] != finding.Found)
            {
                continue;
            }

            text = string.Concat(text.AsSpan(0, finding.From), finding.Fix, text.AsSpan(finding.To));
            limit = finding.From;
        }

        return text;
    }

    /// <summary>How far apart two words are (letters put in, taken away or changed), stopping as soon as it is above <paramref name="limit"/>.</summary>
    public static int Levenshtein(string a, string b, int limit)
    {
        if (Math.Abs(a.Length - b.Length) > limit)
        {
            return limit + 1;
        }

        var previous = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++)
        {
            previous[j] = j;
        }

        for (var i = 1; i <= a.Length; i++)
        {
            var row = new int[b.Length + 1];
            row[0] = i;
            var best = i;
            for (var k = 1; k <= b.Length; k++)
            {
                var cost = a[i - 1] == b[k - 1] ? 0 : 1;
                row[k] = Math.Min(Math.Min(previous[k] + 1, row[k - 1] + 1), previous[k - 1] + cost);
                best = Math.Min(best, row[k]);
            }

            if (best > limit)
            {
                return limit + 1;
            }

            previous = row;
        }

        return previous[b.Length];
    }

    private delegate void AddFinding(string rule, int n, int from, int to, string found, string? fix, bool remove = false);

    private static void CheckParagraph(string text, int n, AddFinding add)
    {
        // spaces twice (not at the edges: those are another rule)
        foreach (Match m in MultipleSpaces().Matches(text))
        {
            if (m.Index == 0 || m.Index + m.Length == text.Length)
            {
                continue;
            }

            add("spaces", n, m.Index, m.Index + m.Length, m.Value, " ");
        }

        // spaces at the edges
        var leading = LeadingBlanks().Match(text);
        if (leading.Success && leading.Length < text.Length)
        {
            add("edges", n, 0, leading.Length, leading.Value, "");
        }

        var trailing = TrailingBlanks().Match(text);
        if (trailing.Success && trailing.Index > 0)
        {
            add("edges", n, trailing.Index, text.Length, trailing.Value, "");
        }

        // a space before a punctuation mark
        foreach (var regex in new[] { SpaceBeforePunctuation(), SpaceBeforeFullStop() })
        {
            foreach (Match m in regex.Matches(text))
            {
                if (!InAddress(text, m.Index))
                {
                    add("spaceBefore", n, m.Index, m.Index + m.Length, m.Value, "");
                }
            }
        }

        // no space after a punctuation mark
        foreach (Match m in MissingSpaceAfter().Matches(text))
        {
            if (!InAddress(text, m.Index))
            {
                add("spaceAfter", n, m.Index, m.Index + 1, m.Value, m.Value + " ");
            }
        }

        CheckQuotes(text, n, add);

        // three dots are one sign
        foreach (Match m in ThreeDots().Matches(text))
        {
            add("ellipsis", n, m.Index, m.Index + 3, m.Value, Ellipsis.ToString());
        }

        // a hyphen with a blank on both sides is a dash
        foreach (Match m in HyphenAsDash().Matches(text))
        {
            add("dash", n, m.Index, m.Index + m.Length, m.Value, EnDash.ToString());
        }

        // protected spaces: z. B., and a number and its unit
        foreach (var regex in new[] { AbbreviationSpace(), UnitSpace() })
        {
            foreach (Match m in regex.Matches(text))
            {
                add("nbsp", n, m.Index, m.Index + 1, m.Value, Nbsp.ToString());
            }
        }

        // a word twice in a row
        foreach (Match m in RepeatedWord().Matches(text))
        {
            var word = m.Groups[1].Value;
            if (Interjections.Contains(word.ToLower(CultureInfo.GetCultureInfo("de-DE"))))
            {
                continue;
            }

            add("repeat", n, m.Index + word.Length, m.Index + m.Length, m.Value[word.Length..], "");
        }
    }

    private static void CheckQuotes(string text, int n, AddFinding add)
    {
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            var next = i + 1 < text.Length ? text[i + 1] : '\0';
            var before = i > 0 ? text[i - 1] : '\0';
            var nextIsLetter = next != '\0' && char.IsLetter(next);
            var beforeIsLetter = before != '\0' && char.IsLetter(before);
            if (c == '"')
            {
                if (before is >= '0' and <= '9' && !nextIsLetter)
                {
                    continue; // 5" is a measure
                }

                add("quotes", n, i, i + 1, "\"", (IsOpening(text, i) ? Low9 : High6).ToString());
            }
            else if (c == High6 && IsOpening(text, i) && next != '\0' && !char.IsWhiteSpace(next))
            {
                add("quotes", n, i, i + 1, c.ToString(), Low9.ToString()); // English opening
            }
            else if (c == High9)
            {
                add("quotes", n, i, i + 1, c.ToString(), (IsOpening(text, i) ? Low9 : High6).ToString()); // English closing
            }
            else if (c == '\'')
            {
                if (beforeIsLetter && nextIsLetter)
                {
                    add("quotes", n, i, i + 1, "'", Apostrophe.ToString());
                }
                else if (IsOpening(text, i) && nextIsLetter)
                {
                    add("quotes", n, i, i + 1, "'", SingleLow9.ToString());
                }
                else if (beforeIsLetter || before is '.' or ',' or '!' or '?')
                {
                    add("quotes", n, i, i + 1, "'", SingleHigh6.ToString());
                }
            }
            else if (c == SingleHigh6 && IsOpening(text, i) && nextIsLetter)
            {
                add("quotes", n, i, i + 1, c.ToString(), SingleLow9.ToString()); // English opening, single
            }
        }
    }

    private static void CheckNames(IReadOnlyList<string> paragraphs, IReadOnlyList<ProofTerm>? terms, AddFinding add)
    {
        var names = (terms ?? []).Where(t => t.IsName && t.Term.Length >= 4 && NameShape().IsMatch(t.Term)).Select(t => t.Term).Distinct().ToList();
        if (names.Count == 0)
        {
            return;
        }

        var exact = new HashSet<string>(names, StringComparer.Ordinal);
        var lower = names.Select(term => (Term: term, Low: term.ToLowerInvariant())).ToList();
        for (var n = 0; n < paragraphs.Count; n++)
        {
            foreach (Match m in Word().Matches(paragraphs[n]))
            {
                var word = m.Value;
                if (word.Length < 4 || exact.Contains(word))
                {
                    continue;
                }

                var low = word.ToLowerInvariant();
                foreach (var (term, termLow) in lower)
                {
                    if (low == termLow)
                    {
                        // the same name in other capitals (a word at the start of a sentence is written with a capital anyway)
                        if (word != term && char.ToLowerInvariant(word[0]) == word[0] && char.ToLowerInvariant(term[0]) != term[0])
                        {
                            add("names", n, m.Index, m.Index + word.Length, word, term);
                        }

                        break;
                    }

                    if (low[0] != termLow[0] || Math.Abs(low.Length - termLow.Length) > 2)
                    {
                        continue;
                    }

                    // an ending (Rabenwalds, Annas) is the name, not another one
                    if (low.StartsWith(termLow, StringComparison.Ordinal) || termLow.StartsWith(low, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var limit = termLow.Length >= 9 ? 2 : 1;
                    if (Levenshtein(low, termLow, limit) <= limit)
                    {
                        add("names", n, m.Index, m.Index + word.Length, word, term);
                        break;
                    }
                }
            }
        }
    }

    /// <summary>Whether the stretch of text around an index is an address or a file name, where the rules about punctuation do not apply.</summary>
    private static bool InAddress(string text, int index)
    {
        var from = index;
        var to = index;
        while (from > 0 && !char.IsWhiteSpace(text[from - 1]))
        {
            from--;
        }

        while (to < text.Length && !char.IsWhiteSpace(text[to]))
        {
            to++;
        }

        return AddressShape().IsMatch(text[from..to]);
    }

    private static bool IsOpening(string text, int i) => i == 0 || "([{–—-‚„«»…/".Contains(text[i - 1]) || char.IsWhiteSpace(text[i - 1]);

    [GeneratedRegex(" {2,}")]
    private static partial Regex MultipleSpaces();

    [GeneratedRegex(@"^[ \t]+")]
    private static partial Regex LeadingBlanks();

    [GeneratedRegex(@"[ \t]+$")]
    private static partial Regex TrailingBlanks();

    [GeneratedRegex(@"(?<=[\p{L}\p{N}""“”’)\]]) +(?=[,;:!?])")]
    private static partial Regex SpaceBeforePunctuation();

    [GeneratedRegex(@"(?<=[\p{L}\p{N}""“”’)\]]) +(?=\.(?!\.)(?:\s|$|[""“”’)»]))")]
    private static partial Regex SpaceBeforeFullStop();

    [GeneratedRegex(@"[,;!?](?=\p{L})|:(?=\p{Lu}\p{Ll})|(?<=\p{Ll}{2})\.(?=\p{Lu}\p{Ll})")]
    private static partial Regex MissingSpaceAfter();

    [GeneratedRegex(@"(?<!\.)\.{3}(?!\.)")]
    private static partial Regex ThreeDots();

    [GeneratedRegex(@"(?<=\S )-{1,2}(?= \S)")]
    private static partial Regex HyphenAsDash();

    [GeneratedRegex(@"(?<=(?<![\p{L}])\p{L}\.) (?=\p{L}\.)")]
    private static partial Regex AbbreviationSpace();

    [GeneratedRegex(@"(?<=\d) (?=(?:%|‰|€|\$|°C|°|km|m|cm|mm|kg|g|mg|l|ml|h|min|s|Uhr|Euro|Prozent|Mio\.|Mrd\.)(?![\p{L}]))")]
    private static partial Regex UnitSpace();

    [GeneratedRegex(@"(?<![\p{L}])(\p{L}{2,}) +\1(?![\p{L}])", RegexOptions.IgnoreCase)]
    private static partial Regex RepeatedWord();

    [GeneratedRegex(@"^[\p{L}\p{M}'’-]+$")]
    private static partial Regex NameShape();

    [GeneratedRegex(@"\p{L}[\p{L}\p{M}'’-]*")]
    private static partial Regex Word();

    [GeneratedRegex(@"[/@\\]|^www\.|\.(?:de|com|org|net|at|ch|eu|docx?|pdf|txt|jpe?g|png)(?:\b|$)", RegexOptions.IgnoreCase)]
    private static partial Regex AddressShape();
}
