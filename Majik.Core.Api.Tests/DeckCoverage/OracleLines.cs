using System.Text.RegularExpressions;

namespace Majik.Core.Api.Tests.DeckCoverage;

/// <summary>What one line of oracle text is, for the ability check.</summary>
public enum LineKind
{
    /// <summary>A keyword line ("Flying, lifelink"; "Flashback {2}{R}").</summary>
    Keyword,
    /// <summary>"{T}: Add {G}." (CR 605.1a).</summary>
    Mana,
    /// <summary>An activated ability of a permanent (CR 602.1).</summary>
    Activated,
    /// <summary>A planeswalker loyalty ability (CR 606).</summary>
    Loyalty,
    /// <summary>"When / Whenever / At" (CR 603.1).</summary>
    Triggered,
    /// <summary>A Saga chapter ability (CR 714.2).</summary>
    Chapter,
    /// <summary>A static ability of a permanent (CR 604.1).</summary>
    Static,
    /// <summary>An alternative or additional cost written out in text
    /// ("rather than pay this spell's mana cost", "As an additional cost").</summary>
    CastCost,
    /// <summary>The instructions of an instant or sorcery (CR 608.2), judged
    /// by whether the cast changes the game, not by this check.</summary>
    SpellText,
}

/// <summary>One classified line. <see cref="Keyword"/> is the keyword's
/// name for <see cref="LineKind.Keyword"/> lines (one entry per keyword on
/// the line).</summary>
public sealed record OracleLine(int Number, LineKind Kind, string Text, string? Keyword = null, string? Cost = null);

/// <summary>
/// Splits oracle text into ability lines (CR 113.2: each paragraph is a
/// separate ability; a keyword line may list several keywords, CR 702.1).
/// Reminder text in parentheses is ignored (CR 207.2).
/// </summary>
public static class OracleLines
{
    private static readonly Regex Reminder = new(@"\([^()]*\)", RegexOptions.Compiled);
    private static readonly Regex AbilityWord = new(@"^(?<word>[A-Z][A-Za-z' ,-]+?) — ", RegexOptions.Compiled);
    private static readonly Regex LoyaltyCost = new(@"^(?<sign>[+−-]?)(?<n>\d+|X): ", RegexOptions.Compiled);
    private static readonly Regex Chapter = new(@"^(I|II|III|IV|V|VI)(, (I|II|III|IV|V|VI))* — ", RegexOptions.Compiled);

    /// <summary>Keywords the check knows, longest first so "First strike"
    /// wins over "First". Landcycling variants are matched separately.</summary>
    public static readonly string[] Known = new[]
    {
        "Flying", "First strike", "Double strike", "Deathtouch", "Haste", "Hexproof", "Indestructible", "Lifelink",
        "Menace", "Reach", "Trample", "Vigilance", "Defender", "Flash", "Prowess", "Ward", "Protection", "Shroud",
        "Changeling", "Devoid", "Infect", "Wither", "Persist", "Undying", "Toxic", "Annihilator", "Exalted", "Riot",
        "Fear", "Intimidate", "Split second", "Cascade", "Convoke", "Delve", "Affinity", "Improvise", "Storm",
        "Flashback", "Kicker", "Multikicker", "Evoke", "Dash", "Blitz", "Escape", "Suspend", "Madness", "Cycling",
        "Ninjutsu", "Equip", "Reconfigure", "Unearth", "Embalm", "Eternalize", "Encore", "Buyback", "Retrace",
        "Jump-start", "Overload", "Spectacle", "Surge", "Emerge", "Bestow", "Foretell", "Plot", "Disturb", "Mutate",
        "Rebound", "Entwine", "Escalate", "Replicate", "Splice", "Transmute", "Megamorph", "Morph", "Disguise",
        "Cleave", "Squad", "Offspring", "Bargain", "Casualty", "Craft", "Living weapon", "Battle cry", "Afflict",
        "Mentor", "Training", "Myriad", "Melee", "Dethrone", "Evolve", "Extort", "Fabricate", "Modular", "Sunburst",
        "Bloodthirst", "Devour", "Enlist", "Backup", "Read ahead", "Daybound", "Nightbound", "Decayed", "Echo",
        "Fading", "Vanishing", "Cumulative upkeep", "Phasing", "Flanking", "Soulbond", "Hideaway", "Champion",
        "Partner", "Companion", "Ingest", "Awaken", "Prototype", "Freerunning", "Gift", "Impending", "Saddle",
        "Enchant", "Landwalk", "Islandwalk", "Swampwalk", "Forestwalk", "Mountainwalk", "Plainswalk", "Scavenge",
        "Exploit", "Outlast", "Renown", "Prowl", "Miracle", "Forecast", "Aftermath", "Fuse", "Hexproof from",
        "Demonstrate", "Mobilize", "Station", "Warp", "Sneak", "Specialize", "Boast", "Channel",
    }.OrderByDescending(k => k.Length).ToArray();

    public static IReadOnlyList<OracleLine> Classify(string? oracle, bool isInstantOrSorcery)
    {
        var lines = new List<OracleLine>();
        if (string.IsNullOrWhiteSpace(oracle)) return lines;
        var number = 0;
        foreach (var raw in oracle.Split('\n'))
        {
            var text = Reminder.Replace(raw, "").Trim();
            if (text.Length == 0) continue;
            number++;
            lines.AddRange(ClassifyOne(number, text, isInstantOrSorcery));
        }
        return lines;
    }

    private static IEnumerable<OracleLine> ClassifyOne(int n, string text, bool spell)
    {
        if (Chapter.IsMatch(text)) { yield return new OracleLine(n, LineKind.Chapter, text); yield break; }

        // An ability word ("Landfall — ", CR 207.2c) has no rules meaning,
        // except "Channel", which marks an ability activated from hand.
        var body = text;
        string? word = null;
        if (AbilityWord.Match(text) is { Success: true } aw && !Known.Any(k => aw.Groups["word"].Value.StartsWith(k + " ", StringComparison.Ordinal)))
        {
            word = aw.Groups["word"].Value;
            body = text[aw.Length..];
        }

        if (LoyaltyCost.Match(body) is { Success: true } lc)
        {
            yield return new OracleLine(n, LineKind.Loyalty, text, Cost: (lc.Groups["sign"].Value == "" ? "" : lc.Groups["sign"].Value == "+" ? "+" : "-") + lc.Groups["n"].Value);
            yield break;
        }

        if (KeywordPieces(body) is { } keywords)
        {
            foreach (var k in keywords) yield return new OracleLine(n, LineKind.Keyword, text, Keyword: k);
            yield break;
        }

        if (word == "Channel") { yield return new OracleLine(n, LineKind.Keyword, text, Keyword: "Channel"); yield break; }

        if (ActivatedCost(body) is { } cost)
        {
            var effect = body[(cost.Length + 1)..].Trim();
            yield return new OracleLine(n, effect.StartsWith("Add ", StringComparison.Ordinal) ? LineKind.Mana : LineKind.Activated, text, Cost: cost);
            yield break;
        }

        if (body.StartsWith("When", StringComparison.Ordinal) || body.StartsWith("At ", StringComparison.Ordinal))
        {
            yield return new OracleLine(n, LineKind.Triggered, text);
            yield break;
        }

        if (body.Contains("rather than pay", StringComparison.Ordinal)
            || body.StartsWith("As an additional cost to cast", StringComparison.Ordinal)
            || Regex.IsMatch(body, @"^This spell costs .* (less|more) to cast")
            || body.Contains("without paying its mana cost", StringComparison.Ordinal) && body.StartsWith("If ", StringComparison.Ordinal) && body.Contains("you may cast this spell", StringComparison.Ordinal))
        {
            yield return new OracleLine(n, LineKind.CastCost, text);
            yield break;
        }

        yield return new OracleLine(n, spell ? LineKind.SpellText : LineKind.Static, text);
    }

    /// <summary>The keywords of a keyword line, or null when the line is not
    /// made only of keywords.</summary>
    private static List<string>? KeywordPieces(string body)
    {
        var pieces = body.TrimEnd('.').Split(new[] { ", ", "; " }, StringSplitOptions.RemoveEmptyEntries);
        var found = new List<string>();
        foreach (var piece in pieces)
        {
            var k = KeywordOf(piece);
            if (k is null) return found.Count > 0 && pieces.Length > 1 && IsKeywordParameterTail(piece) ? found : null;
            found.Add(k);
        }
        return found.Count > 0 ? found : null;
    }

    /// <summary>"Protection from white, from blue": the tail piece is a
    /// parameter of the previous keyword.</summary>
    private static bool IsKeywordParameterTail(string piece) => piece.StartsWith("from ", StringComparison.Ordinal);

    private static string? KeywordOf(string piece)
    {
        if (Regex.IsMatch(piece, @"^(Basic l|Plainsc|Islandc|Swampc|Mountainc|Forestc|L)andcycling\b|^\w+cycling\b"))
            return "Cycling";
        foreach (var k in Known)
        {
            if (!piece.StartsWith(k, StringComparison.OrdinalIgnoreCase)) continue;
            var rest = piece[k.Length..];
            // The keyword alone, or followed by its parameter: a cost, a
            // number, "from ...", an em-dash cost ("Evoke—Exile a white card").
            if (rest.Length == 0 || rest[0] == ' ' || rest[0] == '—' || rest[0] == '{')
            {
                // "Flash" must not swallow "Flashback"; the longest-first order handles it.
                // A keyword followed by a full sentence is not a keyword line
                // ("Equip abilities you activate cost {1} less").
                if (rest.Length > 0 && rest[0] == ' ' && LooksLikeSentence(k, rest)) return null;
                return k == "Hexproof from" ? "Hexproof" : k;
            }
        }
        return null;
    }

    private static bool LooksLikeSentence(string keyword, string rest)
    {
        var tail = rest.Trim();
        if (tail.Length == 0) return false;
        if (tail[0] == '{' || char.IsDigit(tail[0]) || tail[0] == 'X' || tail.StartsWith("from ", StringComparison.Ordinal)
            || tail.StartsWith("—", StringComparison.Ordinal)) return false;
        // Parameterised keywords whose parameter is a word: "Enchant creature",
        // "Affinity for artifacts", "Ward—Pay 2 life", "Equip Knight {1}".
        if (keyword is "Enchant" or "Affinity" or "Champion" or "Landwalk" or "Splice" or "Equip" or "Ward"
            or "Cumulative upkeep" or "Partner" or "Companion" or "Craft" or "Offspring" or "Toxic" or "Annihilator"
            or "Bushido" or "Backup" or "Modular" or "Fading" or "Vanishing" or "Afflict" or "Hideaway"
            || keyword.EndsWith("walk", StringComparison.Ordinal))
            return tail.Split(' ').Length > 4 && !tail.Contains('{');
        return true;
    }

    /// <summary>The cost of an activated ability ("{2}, {T}, Sacrifice
    /// this artifact"), or null: text before the first ": " that is not in
    /// quotes and looks like a cost (CR 602.1a).</summary>
    private static string? ActivatedCost(string body)
    {
        var colon = -1;
        var inQuote = false;
        for (var i = 0; i < body.Length - 1; i++)
        {
            if (body[i] == '"') inQuote = !inQuote;
            if (!inQuote && body[i] == ':' && body[i + 1] == ' ') { colon = i; break; }
        }
        if (colon <= 0) return null;
        var cost = body[..colon];
        if (cost.Length > 120) return null;
        if (cost.Contains('{') || Regex.IsMatch(cost, @"^(Sacrifice|Pay|Discard|Exile|Tap|Untap|Remove|Return|Put|Reveal|Collect|Forage|Mill)\b"))
            return cost;
        return null;
    }
}
