using System.Text.RegularExpressions;
using Majik.Core.Cards.Types;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>What kind of object one alternative of a printed target phrase names.</summary>
public enum PrintedNoun { Permanent, Spell, Card, Player, Opponent, Ability, AnyTarget }

/// <summary>
/// One alternative of a printed target phrase: "artifact creature" (both
/// types, CR 205.2a), "noncreature artifact" (one type and not the other),
/// "legendary creature", "creature token", "Goblin".
/// </summary>
public sealed class PrintedAlternative
{
    public PrintedNoun? Noun;
    public readonly HashSet<CardType> Types = new();
    public readonly HashSet<CardType> NotTypes = new();
    public readonly HashSet<CardSupertype> Supertypes = new();
    public readonly HashSet<CardSupertype> NotSupertypes = new();
    public readonly HashSet<CardSubtype> Subtypes = new();
    public readonly HashSet<CardSubtype> NotSubtypes = new();
    public bool Token;
    public bool NotToken;
    /// <summary>"permanent card": not an instant or sorcery (CR 110.4b).</summary>
    public bool PermanentCard;
    /// <summary>"battle": a type no object of the engine has.</summary>
    public bool Battle;
    /// <summary>A word of this alternative that restricts it by something other
    /// than a type ("tapped", "black", "attacking").</summary>
    public bool OwnRider;

    public bool HasHead => Noun is not null || Types.Count > 0 || Subtypes.Count > 0 || Token || Battle;

    public void MergeInto(PrintedAlternative next)
    {
        next.Types.UnionWith(Types);
        next.NotTypes.UnionWith(NotTypes);
        next.Supertypes.UnionWith(Supertypes);
        next.NotSupertypes.UnionWith(NotSupertypes);
        next.Subtypes.UnionWith(Subtypes);
        next.NotSubtypes.UnionWith(NotSubtypes);
        next.Token |= Token;
        next.NotToken |= NotToken;
        next.OwnRider |= OwnRider;
        next.Battle |= Battle;
    }

    public override string ToString()
    {
        var parts = new List<string>();
        parts.AddRange(NotTypes.Order().Select(t => "non" + t));
        parts.AddRange(NotSupertypes.Order().Select(t => "non" + t));
        parts.AddRange(NotSubtypes.Order().Select(t => "non-" + t));
        if (NotToken) parts.Add("nontoken");
        parts.AddRange(Supertypes.Order().Select(t => t.ToString()));
        parts.AddRange(Subtypes.Order().Select(t => t.ToString()));
        parts.AddRange(Types.Order().Select(t => t.ToString()));
        if (Token) parts.Add("token");
        if (Battle) parts.Add("battle");
        if (PermanentCard) parts.Add("permanent");
        parts.Add((Noun ?? PrintedNoun.Permanent).ToString().ToLowerInvariant());
        if (OwnRider) parts.Add("(+rider)");
        return string.Join(' ', parts);
    }
}

/// <summary>
/// #4908 — a target phrase as a card prints it, read word by word and
/// independently of the engine's reader: its alternatives ("artifact or
/// enchantment" is two, "artifact creature" is one with two types), whose
/// permanents it names ("you control"), and whether it carries a restriction
/// that is not a type (a rider), which this reading does not judge.
/// <para>The guard compares what the engine offers for a card's target
/// requirement with what this reading allows (CR 115.1, 205.2a, 205.4b).</para>
/// </summary>
public sealed class PrintedTargetPhrase
{
    public string Text = string.Empty;
    public readonly List<PrintedAlternative> Alternatives = new();
    /// <summary>+1 "you control", -1 "an opponent controls" / "you don't control", 0 none.</summary>
    public int Controller;
    /// <summary>+1 "your graveyard", -1 "an opponent's graveyard", 0 any.</summary>
    public int GraveyardOwner;
    /// <summary>The phrase restricts its target by more than types and controller.</summary>
    public bool HasRider;

    public bool AnyRider => HasRider || Alternatives.Any(a => a.OwnRider);

    /// <summary>The type words alone: what the guard's lists are keyed by.</summary>
    public string TypeWords => string.Join(" | ", Alternatives.Select(a => a.ToString()))
        + (Controller > 0 ? " [you]" : Controller < 0 ? " [opponent]" : string.Empty);

    private static readonly Regex TargetWord = new(@"\b(any\s+(?:other\s+)?)?targets?\b", RegexOptions.IgnoreCase);
    private static readonly Regex Token = new(@"\G\s*(,|and/or\b|[A-Za-z][A-Za-z'’-]*|[0-9]+/[0-9]+)");

    /// <summary>Keywords whose rule names a target: equip (CR 702.6a),
    /// reconfigure (CR 702.151a), modular (CR 702.43a), fortify (CR 702.67a),
    /// reinforce (CR 702.77a), scavenge (CR 702.97a).</summary>
    private static readonly (string Keyword, string Means)[] KeywordTargets =
    {
        (@"^Equip\b(?! abilities)", "attach to target creature you control"),
        (@"^Reconfigure\b", "attach to target creature you control"),
        (@"\bModular\b", "put its +1/+1 counters on target artifact creature"),
        (@"^Mentor\s*$", "put a +1/+1 counter on target attacking creature with lesser power"),
        (@"^Support [0-9X]+", "put a +1/+1 counter on each of up to two other target creatures"),
        (@"^Fortify\b", "attach to target land you control"),
        (@"^Reinforce (?:[0-9]+|X)\s?—", "put +1/+1 counters on target creature"),
        (@"^Scavenge\b", "put +1/+1 counters on target creature"),
        // CR 701.67a — earthbend N: "Target land you control becomes a 0/0 creature ...".
        (@"\bearthbend [0-9X]+", "target land you control becomes a creature"),
    };

    private static readonly string[] Colours = { "white", "blue", "black", "red", "green" };
    private static readonly HashSet<string> RiderAdjectives = new(StringComparer.Ordinal)
    {
        "white", "blue", "black", "red", "green", "monocolored", "multicolored", "colorless",
        "tapped", "untapped", "attacking", "blocking", "blocked", "unblocked", "face-down", "face-up",
        "enchanted", "equipped", "historic", "outlaw", "modified", "suspected", "goaded",
    };

    private static readonly Regex ControllerAfter = new(
        @"\G\s*(you control|you don't control|you do not control|an opponent controls|your opponents control|opponents control)\b",
        RegexOptions.IgnoreCase);
    private static readonly Regex GraveyardAfter = new(
        @"\G\s*(?:in|from)\s+(your|a|an opponent's|any|a single|target player's|that player's|each)\s+graveyard\b",
        RegexOptions.IgnoreCase);
    private static readonly Regex RiderAfter = new(
        @"\G\s*(?:with|without|that(?:'s| is| are| was| were| has| have| targets| shares| didn't| doesn't| isn't| each| entered| dealt| attacked| blocked| you)|named|not named|other than|of the chosen|of that|of your choice|if (?:it|its)|blocking|blocked by|attacking|in exile|in your hand|from exile|from among|exiled|you own|you both|whose|who|controlled by|defending player controls|that player controls|they control|the active player controls|its controller|equal to|(?:,\s*)?where)\b",
        RegexOptions.IgnoreCase);

    /// <summary>Every target phrase <paramref name="oracle"/> prints.</summary>
    public static List<PrintedTargetPhrase> AllIn(string oracle)
    {
        var found = new List<PrintedTargetPhrase>();
        // Reminder text names no target of this card ("(... target creature ...)").
        var text = Regex.Replace(oracle ?? string.Empty, @"\([^)]*\)", " ");
        // A keyword's target is in its rule, not on the card.
        foreach (var (keyword, means) in KeywordTargets)
            foreach (Match _ in Regex.Matches(text, keyword, RegexOptions.Multiline | RegexOptions.IgnoreCase))
                text += "\n" + means + ".";
        foreach (Match m in TargetWord.Matches(text))
        {
            var before = text[..m.Index].TrimEnd();
            // "becomes the target of", "that targets", "new targets for", "can't be the target".
            if (Regex.IsMatch(before, @"\b(?:the|a|new|single|only|more|those|its|their|same|that|different|chosen|change the)$", RegexOptions.IgnoreCase)
                && !m.Groups[1].Success) continue;
            if (Regex.IsMatch(text[(m.Index + m.Length)..], @"^\s+(?:of|for)\b", RegexOptions.IgnoreCase)) continue;
            var phrase = Read(text, m);
            if (phrase is not null) found.Add(phrase);
        }
        return found;
    }

    /// <summary>The phrase that starts at the "target" word <paramref name="at"/>, or
    /// null when no noun follows ("change the target", a verb).</summary>
    private static PrintedTargetPhrase? Read(string text, Match at)
    {
        var phrase = new PrintedTargetPhrase();
        var pos = at.Index + at.Length;
        if (at.Groups[1].Success)
        {
            // "any target", "any other target" (CR 115.4).
            phrase.Alternatives.Add(new PrintedAlternative { Noun = PrintedNoun.AnyTarget });
            phrase.Text = at.Value;
            return phrase;
        }

        var current = new PrintedAlternative();
        var separators = new List<string>(); // separator that followed each finished alternative
        var alternatives = new List<PrintedAlternative>();
        string? pendingSeparator = null;
        var end = pos;
        while (Token.Match(text, pos) is { Success: true } t)
        {
            var raw = t.Groups[1].Value;
            var w = raw.ToLowerInvariant().Replace('’', '\'');
            // "target player's graveyard": the player is the target.
            if (w.EndsWith("'s", StringComparison.Ordinal)) w = w[..^2];
            if (w == "," || w == "or" || w == "and/or")
            {
                // ", or" is one separator; "or" wins.
                pendingSeparator = pendingSeparator == "or" || w != "," ? "or" : ",";
                pos = t.Index + t.Length;
                continue;
            }
            // A comma, then a word that is not part of a list, ends the phrase.
            var next = new PrintedAlternative();
            var target = pendingSeparator is null ? current : next;
            if (!ReadWord(w, raw, target)) break;
            if (pendingSeparator is not null)
            {
                alternatives.Add(current);
                separators.Add(pendingSeparator);
                current = next;
                pendingSeparator = null;
            }
            pos = t.Index + t.Length;
            end = pos;
        }
        alternatives.Add(current);
        if (!alternatives.Any(a => a.HasHead))
        {
            // A plural "targets" with no noun: "one or two targets" (CR 115.4).
            if (!at.Value.EndsWith('s')) return null;
            phrase.Alternatives.Add(new PrintedAlternative { Noun = PrintedNoun.AnyTarget });
            phrase.Text = at.Value;
            return phrase;
        }

        // "nonartifact, nonblack creature": adjectives before a comma belong
        // to the alternative that follows. "legendary or Rat card": an
        // adjective before "or" is its own alternative.
        for (var i = 0; i < alternatives.Count - 1; i++)
        {
            if (alternatives[i].HasHead || separators[i] != ",") continue;
            alternatives[i].MergeInto(alternatives[i + 1]);
            alternatives.RemoveAt(i);
            separators.RemoveAt(i);
            i--;
        }
        // "attacking or blocking creature", "activated or triggered ability":
        // an adjective before "or" shares the head of the alternative after it.
        for (var i = alternatives.Count - 2; i >= 0; i--)
        {
            if (alternatives[i].HasHead) continue;
            alternatives[i].Types.UnionWith(alternatives[i + 1].Types);
            alternatives[i].Noun = alternatives[i + 1].Noun;
            alternatives[i].Token = alternatives[i + 1].Token;
        }
        // "instant or sorcery spell", "artifact or creature card": the noun
        // of the last alternative is the noun of those before it that have none.
        var last = alternatives[^1];
        if (last.Noun is PrintedNoun.Spell or PrintedNoun.Card)
            foreach (var a in alternatives.Where(a => a.Noun is null))
            {
                a.Noun = last.Noun;
                a.PermanentCard |= last.PermanentCard && a.Types.Count == 0;
            }
        phrase.Alternatives.AddRange(alternatives);

        // What follows the noun: whose permanents, which graveyard, a rider.
        for (var guard = 0; guard < 4; guard++)
        {
            if (ControllerAfter.Match(text, end) is { Success: true } c)
            {
                phrase.Controller = c.Groups[1].Value.ToLowerInvariant() == "you control" ? +1 : -1;
                end = c.Index + c.Length;
            }
            else if (GraveyardAfter.Match(text, end) is { Success: true } g)
            {
                var whose = g.Groups[1].Value.ToLowerInvariant();
                phrase.GraveyardOwner = whose == "your" ? +1 : whose == "an opponent's" ? -1 : 0;
                if (whose is "target player's" or "that player's" or "a single") phrase.HasRider = true;
                end = g.Index + g.Length;
            }
            else if (RiderAfter.Match(text, end) is { Success: true } r)
            {
                phrase.HasRider = true;
                end = r.Index + r.Length;
                break;
            }
            else break;
        }
        phrase.Text = text[at.Index..end].Trim();
        return phrase;
    }

    private static bool ReadWord(string w, string raw, PrintedAlternative a)
    {
        // "permanent card" (CR 110.4b): a card of a permanent type.
        if (a.Noun == PrintedNoun.Permanent && w is "card" or "cards" && a.Types.Count == 0)
        {
            a.Noun = PrintedNoun.Card;
            a.PermanentCard = true;
            return true;
        }
        // A noun ends its alternative: nothing but a separator may follow it.
        if (a.Noun is not null) return false;
        switch (w)
        {
            case "other" or "another": return true;
            case "activated" or "triggered": return true;
            case "permanent" or "permanents":
                if (a.Types.Count == 0 && a.Subtypes.Count == 0 && !a.Token) a.Noun = PrintedNoun.Permanent;
                else a.PermanentCard = true;
                return true;
            case "spell" or "spells": a.Noun = PrintedNoun.Spell; return true;
            case "card" or "cards": a.Noun = PrintedNoun.Card; return true;
            case "player" or "players": a.Noun = PrintedNoun.Player; return true;
            case "opponent" or "opponents": a.Noun = PrintedNoun.Opponent; return true;
            case "ability" or "abilities": a.Noun = PrintedNoun.Ability; return true;
            case "token" or "tokens": a.Token = true; return true;
            case "battle" or "battles": a.Battle = true; return true;
            case "nontoken": a.NotToken = true; return true;
            case "legendary": a.Supertypes.Add(CardSupertype.Legendary); return true;
            case "basic": a.Supertypes.Add(CardSupertype.Basic); return true;
            case "snow": a.Supertypes.Add(CardSupertype.Snow); return true;
        }
        // "target 1/1 creature": a rider.
        if (RiderAdjectives.Contains(w) || char.IsDigit(w[0])) { a.OwnRider = true; return true; }
        if (w.StartsWith("non", StringComparison.Ordinal) && w.Length > 3)
        {
            var rest = w.StartsWith("non-", StringComparison.Ordinal) ? w[4..] : w[3..];
            if (Colours.Contains(rest) || RiderAdjectives.Contains(rest)) { a.OwnRider = true; return true; }
            if (TypeOf(rest) is { } nt) { a.NotTypes.Add(nt); return true; }
            if (Enum.TryParse<CardSupertype>(rest, true, out var nst)) { a.NotSupertypes.Add(nst); return true; }
            if (SubtypeOf(rest) is { } nsub) { a.NotSubtypes.Add(nsub); return true; }
            return false;
        }
        if (TypeOf(w) is { } type) { a.Types.Add(type); return true; }
        // A subtype is printed capitalised ("Goblin", "Vehicle", "Aura").
        if (char.IsUpper(raw[0]) && SubtypeOf(w) is { } sub) { a.Subtypes.Add(sub); return true; }
        return false;
    }

    private static CardType? TypeOf(string w)
    {
        var singular = w switch { "sorceries" => "sorcery", _ => w.EndsWith('s') ? w[..^1] : w };
        return singular is "artifact" or "creature" or "enchantment" or "land" or "planeswalker" or "instant" or "sorcery" or "kindred"
            ? Enum.Parse<CardType>(singular, ignoreCase: true)
            : null;
    }

    private static CardSubtype? SubtypeOf(string w)
    {
        foreach (var candidate in new[] { w, w.EndsWith('s') ? w[..^1] : w, w.EndsWith("ves", StringComparison.Ordinal) ? w[..^3] + "f" : w })
            if (Enum.TryParse<CardSubtype>(candidate.Replace("-", string.Empty).Replace("'", string.Empty), true, out var st)
                && !int.TryParse(candidate, out _)) return st;
        return null;
    }
}
