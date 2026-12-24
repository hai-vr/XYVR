using System.Text;
using XYVR.Core;

namespace XYVR.UI.Terminal;

/// The search syntax, ported from ui-frontend/src/src/pages/searchUtils.ts so that both interfaces find the same things.
internal sealed class Search
{
    private static readonly string[] Prefixes = ["app:", "accounts:", "links:", "bio:", "alias:", "name:", "on:", "session:", "tag:"];

    private readonly List<string> _specialTerms = [];
    private readonly List<string> _regularTerms = [];
    private readonly List<string[]> _regularVariants;
    private readonly bool _confusables;
    private readonly IReadOnlyList<ImmutableTag> _tags;

    public bool IsEmpty { get; }
    public bool ShowBios => _specialTerms.Any(it => it.StartsWith("bio:"));
    public bool ShowAliases => _specialTerms.Any(it => it.StartsWith("alias:"));

    public Search(string query, IReadOnlyList<ImmutableTag> tags)
    {
        _tags = tags;
        IsEmpty = string.IsNullOrWhiteSpace(query);
        foreach (var term in SplitQuoted(query.ToLowerInvariant().Trim()))
        {
            if (IsSpecial(term)) _specialTerms.Add(term);
            else _regularTerms.Add(term);
        }

        _confusables = _specialTerms.Contains(":confusables");
        _regularVariants = _regularTerms.Select(term => KanaVariants(term).Select(it => Normalize(it)).ToArray()).ToList();
    }

    private static bool IsSpecial(string term) =>
        Prefixes.Any(term.StartsWith) || term is ":confusables" or ":help" or "has:alt" or "has:bot";

    private static List<string> SplitQuoted(string input)
    {
        var terms = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;

        void Flush()
        {
            var term = current.ToString().Trim();
            if (term.Length == 0) return;
            terms.Add(term);
            current.Clear();
        }

        for (var i = 0; i < input.Length; i++)
        {
            var c = input[i];
            if (c == '"')
            {
                if (inQuotes && (i + 1 >= input.Length || input[i + 1] == ' ')) Flush();
                inQuotes = !inQuotes;
            }
            else if (c == ' ' && !inQuotes) Flush();
            else current.Append(c);
        }

        Flush();
        return terms;
    }

    public bool Matches(Individual individual)
    {
        if (IsEmpty) return true;
        // "tag:" is about the individual, not about their accounts.
        if (!_specialTerms.All(term => term.StartsWith("tag:") ? MatchesTag(individual, term[4..]) : MatchesSpecial(individual.accounts, term))) return false;
        if (_regularTerms.Count == 0) return true;
        if (_regularTerms.Any(term => individual.accounts.Any(account => account.inAppIdentifier.ToLowerInvariant() == term))) return true;

        var name = Normalize(individual.displayName.ToLowerInvariant());
        var note = Normalize((individual.note ?? "").ToLowerInvariant());
        if (_regularVariants.All(variants => variants.Any(v => name.Contains(v) || note.Contains(v)))) return true;

        return individual.accounts.Any(AccountMatches);
    }

    /// A part of the name of one of their tags, or the whole ID of one. An empty value matches anyone who has a tag.
    private bool MatchesTag(Individual individual, string value)
    {
        var variants = KanaVariants(value).Select(it => Normalize(it)).ToArray();
        return _tags.Any(tag => individual.tags.Contains(tag.guid)
                                && (tag.guid.Equals(value, StringComparison.OrdinalIgnoreCase)
                                    || variants.Any(Normalize(tag.name.ToLowerInvariant()).Contains)));
    }

    private bool AccountMatches(Account account)
    {
        var name = Normalize(account.inAppDisplayName.ToLowerInvariant(), _confusables);
        var identifier = account.namedApp == "Cluster" ? Normalize(account.inAppIdentifier.ToLowerInvariant()) : null;
        if (_regularVariants.All(variants => variants.Any(v => name.Contains(v) || identifier?.Contains(v) == true))) return true;

        return account.callers.Any(caller =>
        {
            var note = Normalize((caller.note ?? "").ToLowerInvariant());
            return _regularVariants.All(variants => variants.Any(note.Contains));
        });
    }

    public bool MatchesDisplayName(Individual individual)
    {
        if (_regularTerms.Count == 0) return false;

        var name = Normalize(individual.displayName.ToLowerInvariant());
        return _regularVariants.All(variants => variants.Any(name.Contains));
    }

    public bool MatchesIdentifier(Individual individual) => _regularTerms.Count > 0 && individual.accounts.Any(account =>
    {
        if (account.namedApp != "Cluster") return false;

        var identifier = Normalize(account.inAppIdentifier.ToLowerInvariant());
        return _regularVariants.All(variants => variants.Any(identifier.Contains));
    });

    private bool MatchesSpecial(List<Account> accounts, string term)
    {
        if (term is ":confusables" or ":help") return true;
        if (term == "has:bot") return accounts.Any(a => a.isTechnical);
        if (term == "has:alt") return accounts.Where(a => !a.isTechnical).GroupBy(a => a.namedApp).Any(group => group.Count() > 1);

        var colon = term.IndexOf(':');
        var prefix = term[..(colon + 1)];
        var value = term[(colon + 1)..];
        switch (prefix)
        {
            case "links:":
                return value == "" || accounts.Any(a => a.Urls.Any(url => url.ToLowerInvariant().Contains(value)));
            case "bio:":
                return value == "" || accounts.Any(a => a.Bio?.ToLowerInvariant().Contains(value) == true);
            case "alias:":
            case "name:":
                if (value == "") return true;

                var variants = KanaVariants(value).Select(it => Normalize(it, _confusables)).ToArray();
                return accounts.Any(a => (prefix == "alias:" ? a.allDisplayNames : [a.inAppDisplayName])
                    .Any(displayName =>
                    {
                        var normalized = Normalize(displayName.ToLowerInvariant());
                        return variants.Any(normalized.Contains);
                    }));
            case "session:":
                return accounts.Any(a => a.InKnownSession
                                         && (value == "" || a.mainSession?.liveSession?.inAppVirtualSpaceName?.ToLowerInvariant().Contains(value) == true));
            case "app:":
                return accounts.Any(a => a.namedApp.Equals(value, StringComparison.OrdinalIgnoreCase));
            case "on:":
                return accounts.Any(a => (value == "" || a.namedApp.Equals(value, StringComparison.OrdinalIgnoreCase))
                                         && a.onlineStatus is not (null or "Offline"));
            case "accounts:":
                return value.StartsWith('>') && int.TryParse(value[1..], out var min) && accounts.Count > min;
            default:
                return false;
        }
    }

    private static string Normalize(string input, bool confusables = false)
    {
        string decomposed;
        try
        {
            decomposed = input.Normalize(NormalizationForm.FormD);
        }
        catch (ArgumentException)
        {
            decomposed = input; // Invalid surrogate pairs
        }

        var sb = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (c is >= '̀' and <= 'ͯ') continue;

            var result = c switch
            {
                '․' => '.',
                >= '！' and <= '～' => (char)(c - 0xFEE0),
                _ => c
            };
            if (confusables && Confusables.TryGetValue(result, out var latin)) result = latin;
            sb.Append(result);
        }

        return sb.ToString();
    }

    // Cyrillic and Greek letters that look like Latin ones, as pairs of (lookalike, Latin).
    private static readonly Dictionary<char, char> Confusables =
        "аaеeоoрpсcуyхxіiјjѕsАAВBЕEКKМMНHОOРPСCТTУYХXІIЈJЅSοoΟOΑAΒBΕEΖZΗHΙIΚKΜMΝNΡPΤTΥYΧX"
            .Chunk(2)
            .ToDictionary(pair => pair[0], pair => pair[1]);

    private static readonly (string romaji, string kana)[] Romaji =
        ("a=あ i=い u=う e=え o=お ka=か ki=き ku=く ke=け ko=こ ga=が gi=ぎ gu=ぐ ge=げ go=ご " +
         "sa=さ shi=し su=す se=せ so=そ za=ざ ji=じ zu=ず ze=ぜ zo=ぞ ta=た chi=ち tsu=つ te=て to=と " +
         "da=だ di=ぢ du=づ de=で do=ど na=な ni=に nu=ぬ ne=ね no=の ha=は hi=ひ fu=ふ he=へ ho=ほ " +
         "ba=ば bi=び bu=ぶ be=べ bo=ぼ pa=ぱ pi=ぴ pu=ぷ pe=ぺ po=ぽ ma=ま mi=み mu=む me=め mo=も " +
         "ya=や yu=ゆ yo=よ ra=ら ri=り ru=る re=れ ro=ろ wa=わ wi=ゐ we=ゑ wo=を n=ん " +
         "kya=きゃ kyu=きゅ kyo=きょ gya=ぎゃ gyu=ぎゅ gyo=ぎょ sha=しゃ shu=しゅ sho=しょ ja=じゃ ju=じゅ jo=じょ " +
         "cha=ちゃ chu=ちゅ cho=ちょ nya=にゃ nyu=にゅ nyo=にょ hya=ひゃ hyu=ひゅ hyo=ひょ bya=びゃ byu=びゅ byo=びょ " +
         "pya=ぴゃ pyu=ぴゅ pyo=ぴょ mya=みゃ myu=みゅ myo=みょ rya=りゃ ryu=りゅ ryo=りょ")
        .Split(' ')
        .Select(pair => pair.Split('='))
        .Select(pair => (romaji: pair[0], kana: pair[1]))
        .OrderByDescending(pair => pair.romaji.Length)
        .ToArray();

    private static IEnumerable<string> KanaVariants(string term)
    {
        yield return term;

        var hiragana = Romaji.Aggregate(term, (current, pair) => current.Replace(pair.romaji, pair.kana));
        if (hiragana == term) yield break;

        yield return hiragana;
        yield return string.Concat(hiragana.Select(c => c is >= 'ぁ' and <= 'ゖ' ? (char)(c + 0x60) : c));
    }
}
