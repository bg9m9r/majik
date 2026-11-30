using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Majik.Core.Abilities;
using Majik.Core.Costs;

namespace Majik.Bot.Heuristic;

/// <summary>
/// The kinds of instruction in an activated ability's printed effect
/// (CR 602.1: "[Cost]: [Effect]"), read from the card's Oracle text, not from
/// the engine's effect descriptions. Each sentence of the effect is one
/// instruction and gets one kind; an instruction of a kind not listed here is
/// <see cref="EffectKind.Other"/>, which is any instruction that acts on the
/// game beyond its controller's own library and hand (exile all graveyards,
/// destroy, deal damage, create, becomes, gets).
/// </summary>
public static class PrintedAbilityEffects
{
    public enum EffectKind
    {
        /// <summary>Look at, reveal, scry, surveil, draw, or put cards from the
        /// controller's library into their hand or back into their library,
        /// or shuffle it.</summary>
        CardSelection,

        /// <summary>Anything else.</summary>
        Other,
    }

    /// <summary>Instruction openings of the card-selection kind (CR 701.18
    /// scry, 701.25 surveil, 121 draw, 701.19 search; "look at", "reveal"
    /// and "put … into your hand / on the bottom of your library").</summary>
    private static readonly Regex Selection = new(
        @"^(?:then\s+)?(?:you\s+may\s+)?(?:" +
        @"look at the top [^.,]* of your library|" +
        @"scry \w+|surveil \w+|draw (?:a|an|\w+) cards?|" +
        @"reveal [^.]*from among them and put (?:it|them|that card|those cards) into your hand|" +
        @"put (?:one|a|an|that card|it|them|those cards|up to \w+)[^.]* into your hand|" +
        @"put the rest (?:on the bottom of|on top of|back into) your library(?: in (?:a random|any) order)?|" +
        @"search your library for [^.]*put (?:it|them|that card) into your hand(?:, then shuffle)?|" +
        @"shuffle(?: your library)?" +
        @")$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex Reminder = new(@"\s*\([^)]*\)", RegexOptions.CultureInvariant);

    private static readonly Regex ManaSymbol = new(@"\{(?![TQE]\})[^}]+\}", RegexOptions.CultureInvariant);

    private static readonly ConcurrentDictionary<(string Name, string Cost), EffectKind[]?> Cache = new();

    /// <summary>The kind of each instruction of a printed effect.</summary>
    public static IReadOnlyList<EffectKind> Kinds(string effect) =>
        Regex.Split(Reminder.Replace(effect, "").Trim(), @"(?<=\.)\s+")
            .Select(s => s.Trim().TrimEnd('.'))
            .Where(s => s.Length > 0)
            .Select(s => Selection.IsMatch(s) ? EffectKind.CardSelection : EffectKind.Other)
            .ToArray();

    /// <summary>The kinds of the printed effect of the ability's line on its
    /// source's Oracle text: the "[Cost]: [Effect]" line whose mana symbols
    /// are the ability's mana cost. Null when the card or the line is not
    /// found (a token, a test-built card).</summary>
    public static IReadOnlyList<EffectKind>? Of(IActivatedAbility ability)
    {
        if (ability.Source is not Majik.Core.Cards.ICard card || string.IsNullOrEmpty(card.Name)) return null;
        var mana = ability.Costs.OfType<ManaCostCost>().FirstOrDefault();
        var cost = mana is null ? "" : Symbols(mana.Cost.ToBraceString());
        return Cache.GetOrAdd((card.Name, cost), static key => Read(key.Name, key.Cost));
    }

    /// <summary>The mana symbols of a cost as an order-free key ({0} is none).</summary>
    private static string Symbols(string cost) =>
        string.Concat(ManaSymbol.Matches(cost).Select(m => m.Value.ToUpperInvariant())
            .Where(v => v != "{0}").OrderBy(v => v, StringComparer.Ordinal));

    private static EffectKind[]? Read(string name, string cost)
    {
        var oracle = Majik.Bot.Search.SharedCardData.Repo.GetByName(name)?.OracleText;
        if (string.IsNullOrEmpty(oracle)) return null;
        foreach (var line in oracle.Split('\n'))
        {
            var colon = line.IndexOf(": ", StringComparison.Ordinal);
            if (colon <= 0) continue;
            var lineCost = Symbols(line[..colon]);
            if (!string.Equals(lineCost, cost, StringComparison.OrdinalIgnoreCase)) continue;
            return Kinds(line[(colon + 2)..]).ToArray();
        }
        return null;
    }
}
