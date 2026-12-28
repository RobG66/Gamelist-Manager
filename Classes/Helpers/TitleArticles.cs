using System;
using System.Collections.Generic;
using System.Linq;

namespace Gamelist_Manager.Classes.Helpers;

public sealed class TitleArticles
{
    private readonly string[] _articles;
    private readonly string _label;
    public string Words { get; }

    private TitleArticles(string label, string[] articles)
    {
        _articles = articles;
        Words = string.Join(", ", articles);
        _label = label;
    }

    public override string ToString() => _label;

    // Keep each language separate so English names such as "Die Hard" are left alone.
    private static readonly Dictionary<string, TitleArticles[]> Options = new()
    {
        ["English"] = Create(["The"], ["A", "An"], english: true),
        ["Danish"] = Create(["Den", "Det", "De"], ["En", "Et"]),
        ["Dutch"] = Create(["De", "Het", "'t", "\u2019t"], ["Een"]),
        ["French"] = Create(["Le", "La", "Les", "L'", "L\u2019"], ["Un", "Une", "Des"]),
        ["German"] = Create(["Der", "Die", "Das", "Den", "Dem", "Des"],
                            ["Ein", "Eine", "Einen", "Einem", "Einer", "Eines"]),
        ["Hungarian"] = Create(["A", "Az"], ["Egy"]),
        ["Italian"] = Create(["Il", "Lo", "La", "I", "Gli", "Le", "L'", "L\u2019"],
                             ["Un", "Uno", "Una", "Un'", "Un\u2019"]),
        ["Norwegian"] = Create(["Den", "Det", "De"], ["En", "Ei", "Et"]),
        ["Portuguese"] = Create(["O", "A", "Os", "As"], ["Um", "Uma", "Uns", "Umas"]),
        ["Spanish"] = Create(["El", "La", "Los", "Las", "Lo"], ["Un", "Una", "Unos", "Unas"]),
        ["Swedish"] = Create(["Den", "Det", "De"], ["En", "Ett"])
    };

    private static TitleArticles[] Create(string[] definite, string[] indefinite, bool english = false)
    {
        var first = new TitleArticles(english ? "Definite (The)" : "Definite only", definite);
        var second = new TitleArticles(english ? "Indefinite (A, An)" : "Indefinite only", indefinite);
        var both = new TitleArticles(english ? "Both (The, A, An)" : "Both", [.. definite, .. indefinite]);
        // The first choice is the default when switching languages.
        return english ? [both, first, second] : [first, second, both];
    }

    public static IReadOnlyList<string> Languages { get; } = Options.Keys.ToArray();

    public static IReadOnlyList<TitleArticles> ForLanguage(string? language) =>
        language != null && Options.TryGetValue(language, out var options) ? options : [];

    public string Move(string name, bool toFront)
    {
        if (string.IsNullOrWhiteSpace(name)) return name;

        int start = name.Length - name.TrimStart().Length;
        int end = TitleEnd(name);
        if (end <= start) return name;
        string title = name[start..end];

        int comma = title.LastIndexOf(',');
        if (comma > 0)
        {
            string trailing = title[(comma + 1)..].TrimStart();
            if (_articles.Contains(trailing, StringComparer.OrdinalIgnoreCase))
            {
                if (!toFront) return name;
                string separator = IsElided(trailing) ? "" : " ";
                return name[..start] + trailing + separator + title[..comma].TrimEnd() + name[end..];
            }
        }
        if (toFront) return name;

        foreach (string article in _articles)
        {
            if (title.Length <= article.Length ||
                !title.StartsWith(article, StringComparison.OrdinalIgnoreCase)) continue;
            if (!IsElided(article) && !char.IsWhiteSpace(title[article.Length])) continue;

            string body = title[article.Length..].TrimStart();
            if (body.Length == 0 || body[0] == ',') return name;
            return name[..start] + body + ", " + title[..article.Length] + name[end..];
        }
        return name;
    }

    private static bool IsElided(string article) => article.EndsWith('\'') || article.EndsWith('\u2019');

    // Leave trailing tags and their original spacing in place, including stacked tags.
    private static int TitleEnd(string name)
    {
        var title = name.AsSpan().TrimEnd();
        while (!title.IsEmpty && title[^1] is ')' or ']' or '}')
        {
            char open = title[^1] switch { ')' => '(', ']' => '[', _ => '{' };
            int depth = 1;
            int index = title.Length - 1;
            while (index > 0 && depth > 0)
            {
                char current = title[--index];
                if (current == open) depth--;
                else if (current == title[^1]) depth++;
            }
            if (depth != 0) break;
            title = title[..index].TrimEnd();
        }
        return title.Length;
    }
}
