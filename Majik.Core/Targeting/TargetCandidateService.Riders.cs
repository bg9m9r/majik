using System;
using System.Text.RegularExpressions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Spells;

namespace Majik.Core.Targeting;

public static partial class TargetCandidateService
{
    /// <summary>Which kinds of stack object a description names: "spell",
    /// "activated ability", "triggered ability" ("activated or triggered
    /// ability" names both; "spell or ability" names all three). Null when it
    /// names no ability.</summary>
    internal static (bool Spell, bool Activated, bool Triggered)? StackKinds(string d)
    {
        var anyAbility = d.Contains("spell or ability");
        var activated = anyAbility || d.Contains("activated ability") || d.Contains("activated or triggered ability");
        var triggered = anyAbility || d.Contains("triggered ability");
        if (!activated && !triggered) return null;
        return (d.Contains("spell"), activated, triggered);
    }

    private static bool IsStackKind(object o, string? description)
    {
        if (StackKinds((description ?? string.Empty).ToLowerInvariant()) is not { } k) return false;
        return Majik.Core.Stack.StackEntry.Unwrap(o) switch
        {
            ISpell => k.Spell,
            IActivatedAbility => k.Activated,
            ITriggeredAbility => k.Triggered,
            _ => false,
        };
    }

    private static readonly Regex ManaValueRider = new(
        @"spell with mana value (\d+|x)(?: or (less|greater|more))?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>CR 202.3 / 105.2c — riders a description puts on a spell
    /// target: "with mana value N [or less / or greater]" and "colorless
    /// spell". "Mana value X" (Disrupting Shoal) reads <paramref name="x"/>,
    /// the X announced for the spell being cast (CR 601.2b); unknown, it is
    /// not applied. Null when there are none.</summary>
    internal static Func<ISpell, bool>? SpellRider(string? description, int? x = null)
    {
        var d = (description ?? string.Empty).ToLowerInvariant();
        Func<ISpell, bool>? rider = null;
        var m = ManaValueRider.Match(d);
        int? value = !m.Success ? null
            : m.Groups[1].Value == "x" ? x
            : int.TryParse(m.Groups[1].Value, out var literal) ? literal : null;
        if (value is { } n)
        {
            var cmp = m.Groups[2].Value;
            rider = s => cmp switch
            {
                "less" => SpellManaValue(s) <= n,
                "greater" or "more" => SpellManaValue(s) >= n,
                _ => SpellManaValue(s) == n,
            };
        }
        if (d.Contains("colorless spell"))
        {
            var before = rider;
            rider = s => (before?.Invoke(s) ?? true) && CardColors.GetColors(s.Card).Count == 0;
        }
        return rider;
    }

    private static readonly Regex SpellTypeList = new(
        @"(?<!non-)\b((?:(?:artifact|creature|enchantment|instant|sorcery|planeswalker|battle|kindred)(?:,\s*|\s+or\s+|,\s+or\s+))+(?:artifact|creature|enchantment|instant|sorcery|planeswalker|battle|kindred)|(?:artifact|creature|enchantment|instant|sorcery|planeswalker))\s+spell",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>CR 205.2a — the card types on a spell target ("artifact or
    /// creature spell", "instant or sorcery spell", and since #4369 a single
    /// type: "sorcery spell", "artifact spell"): the spell must have one of
    /// them. Null for none, and for "creature spell" alone (its own category).</summary>
    internal static IReadOnlyList<CardType>? SpellTypes(string? description)
    {
        var m = SpellTypeList.Match((description ?? string.Empty).ToLowerInvariant());
        if (!m.Success) return null;
        var words = Regex.Split(m.Groups[1].Value, @",\s*or\s+|,\s*|\s+or\s+")
            .Where(w => w.Length > 0).ToList();
        var types = words
            .Select(w => Enum.TryParse<CardType>(w, ignoreCase: true, out var t) ? t : (CardType?)null)
            .OfType<CardType>()
            .ToList();
        // "creature or battle spell": the engine has no battle type, so no
        // battle spell can exist and the list is its known types.
        return types.Count > 1 || (types.Count == 1 && (words.Count > 1 || types[0] != CardType.Creature)) ? types : null;
    }

    private static readonly Regex NonSpellTypeRx = new(
        @"\bnon-?(artifact|enchantment|instant|sorcery|planeswalker|battle|land)\s+spell\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>"target nonartifact spell" (Revolutionary Rebuff): a spell
    /// without that card type. "noncreature spell" has its own category.</summary>
    internal static CardType? NonSpellType(string? description)
    {
        var m = NonSpellTypeRx.Match(description ?? string.Empty);
        return m.Success && Enum.TryParse<CardType>(m.Groups[1].Value, ignoreCase: true, out var t) ? t : null;
    }

    private static readonly Regex SpellOrPermanentRx = new(
        @"\bspell or (permanent|creature|artifact|enchantment|land|planeswalker)\b|\b(permanent|creature|artifact|enchantment|land|planeswalker) or spell\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>"target spell or permanent", "target spell or creature": a
    /// spell, or a permanent of the named kind. Returns the description with
    /// the spell alternative removed (the permanent half), or null.</summary>
    internal static string? PermanentHalfOfSpellOrPermanent(string? description)
    {
        var d = (description ?? string.Empty).ToLowerInvariant();
        var m = SpellOrPermanentRx.Match(d);
        if (!m.Success) return null;
        var noun = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
        return d.Remove(m.Index, m.Length).Insert(m.Index, noun);
    }

    private static readonly string[] CardTypeWords =
        { "artifact", "creature", "enchantment", "instant", "sorcery", "land", "planeswalker", "battle" };

    /// <summary>CR 115.1 / 404 — "target [type] card in [whose] graveyard":
    /// the cards of the named types ("instant or sorcery card", "creature
    /// card"; "permanent card" is any permanent type, CR 110.4b) in the named
    /// graveyards ("your graveyard", "an opponent's graveyard"; otherwise
    /// every graveyard).</summary>
    internal static IEnumerable<object> GraveyardCards(string? description, Majik.Core.Game.GameContext ctx, Majik.Core.Players.Player caster)
    {
        var d = (description ?? string.Empty).ToLowerInvariant();
        IEnumerable<Majik.Core.Players.Player> owners = ctx.AllPlayers;
        if (d.Contains("your graveyard")) owners = owners.Where(p => ReferenceEquals(p, caster));
        else if (d.Contains("opponent's graveyard") || d.Contains("opponents' graveyards"))
            owners = owners.Where(p => !ReferenceEquals(p, caster));

        return owners.SelectMany(p => p.Zones.Graveyard.GetCards()).Where(c => MatchesGraveyardCard(c, d));
    }

    internal static bool MatchesGraveyardCard(ICard card, string d)
    {
        var cut = d.IndexOf(" card", StringComparison.Ordinal);
        var head = cut >= 0 ? d[..cut] : string.Empty;
        var words = Regex.Split(head, @"[^a-z-]+");
        var wanted = CardTypeWords.Where(w => words.Contains(w)).ToList();
        var excluded = CardTypeWords.Where(w => words.Contains("non" + w) || words.Contains("non-" + w)).ToList();
        var permanentCard = words.Contains("permanent");

        bool Has(string w) => Enum.TryParse<CardType>(w, ignoreCase: true, out var t) && CurrentTypes.HasType(card, t);
        return card.Zone == Zones.ZoneType.Graveyard && !excluded.Any(Has)
            && (wanted.Count == 0 || wanted.Any(Has))
            && (!permanentCard || !(Has("instant") || Has("sorcery")));
    }

    private static readonly Regex OpponentNoun = new(
        @"\bopponents?\b(?!\s+(?:controls?|doesn't control|don't control|does not control|do not control|owns?))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Whether "opponent" in <paramref name="d"/> names a player to
    /// target ("target opponent"), not a controller ("a creature an opponent
    /// controls").</summary>
    internal static bool NamesOpponent(string d) => OpponentNoun.IsMatch(d);

    /// <summary>CR 202.3 — a spell's mana value: its mana cost, with X as
    /// announced (CR 202.3e).</summary>
    // CR 707.10 — a copy has the X of the spell it copies, which may have left
    // the stack.
    private static int SpellManaValue(ISpell spell) => Majik.Core.Rules.SpellManaValue.With(
        spell.Card,
        spell.Card is Majik.Core.Cards.Card card
            ? Majik.Core.Cards.ObjectViews.Of(card, (spell as Majik.Core.Spells.Spell)?.SourceObject).Cast.PendingCastX ?? 0
            : 0);
}