using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Bot.Search;

/// <summary>
/// #4009 — the X for a permanent whose X sets a mana value it locks (Chalice
/// of the Void: "enters with X charge counters", "Whenever a player casts a
/// spell with mana value equal to the number of charge counters ..., counter
/// that spell"). The most mana is not the best X: the right X is the mana
/// value the opponent's spells have and the bot's own do not.
/// <list type="bullet">
///   <item>Each affordable X from 0 up is scored: the opponent's nonland
///   cards seen (graveyard, battlefield, exile, stack) with that mana value,
///   less the bot's own nonland cards still to cast (hand and library) with
///   it, at half weight.</item>
///   <item>With nothing of the opponent's seen, the X that hits fewest of the
///   bot's own cards among 1 and 2 (the cheap spells most decks run).</item>
///   <item>Ties go to the smaller X (cheaper).</item>
///   <item>X = 0 only when the opponent has shown a mana-value-0 spell
///   (tokens do not count: they are not cast).</item>
/// </list>
/// Recognised from the card's text, so every card with that wording uses it.
/// </summary>
internal static class ManaValueLockX
{
    private static readonly ConcurrentDictionary<string, bool> Cache = new();

    private static readonly Regex LockPattern = new(
        @"casts a spell with mana value equal to the number of \w+ counters on",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static bool IsManaValueLock(ICard card) =>
        Cache.GetOrAdd(card.Name, static name =>
            SharedCardData.Repo.GetByName(name)?.OracleText is { } t && LockPattern.IsMatch(t));

    /// <summary>The X to choose, at most <paramref name="largestAffordable"/>
    /// and one <paramref name="allowed"/> accepts (CR 601.2e). X = 0 only when
    /// the opponent has shown a mana-value-0 spell; otherwise the result is at
    /// least 1, or 0 when no such X can be chosen (and the caller does not cast
    /// it, <see cref="XCastRule"/>).</summary>
    public static int Choose(GameContext ctx, Player self, int largestAffordable, Func<int, bool> allowed)
    {
        var seen = SeenManaValues(ctx, self);
        var lowest = seen.Contains(0) ? 0 : 1;
        if (largestAffordable < lowest) return 0;
        var choices = Enumerable.Range(lowest, largestAffordable - lowest + 1).Where(allowed).ToList();
        if (choices.Count == 0) return 0;
        var own = self.Zones.Hand.GetCards().Concat(self.Zones.Library.GetCards())
            .Where(IsSpellCard).Select(ManaValue).ToList();

        if (seen.Count == 0)
        {
            return choices.Where(x => x <= 2).DefaultIfEmpty(choices[0])
                .OrderBy(x => own.Count(v => v == x)).ThenBy(x => x).First();
        }

        return choices
            .Select(x => (X: x, Score: seen.Count(v => v == x) * 2 - own.Count(v => v == x)))
            .OrderByDescending(s => s.Score).ThenBy(s => s.X)
            .First().X;
    }

    /// <summary>Whether the opponent has shown a spell card with mana value
    /// <paramref name="manaValue"/> (tokens are not spells cast).</summary>
    public static bool OpponentHasShown(GameContext ctx, Player self, int manaValue) =>
        SeenManaValues(ctx, self).Contains(manaValue);

    // The opponent's nonland cards seen: graveyard, battlefield, exile and the
    // stack. Tokens are left out: they were never cast (CR 111.1).
    private static List<int> SeenManaValues(GameContext ctx, Player self)
    {
        var opponents = ctx.AllPlayers.Where(p => !ReferenceEquals(p, self)).ToList();
        return opponents.SelectMany(p => p.Zones.Graveyard.GetCards()
                .Concat(p.Zones.Battlefield.GetCards())
                .Concat(p.Zones.Exile.GetCards()))
            .Concat(ctx.Stack.GetAll().OfType<Majik.Core.Spells.ISpell>()
                .Where(s => !ReferenceEquals(s.Controller, self)).Select(s => s.Card))
            .Where(c => c is not Permanent { IsToken: true })
            .Where(IsSpellCard).Select(ManaValue).ToList();
    }

    private static bool IsSpellCard(ICard c) => !c.HasType(CardType.Land);

    private static int ManaValue(ICard c) => ManaCost.Parse(c.ManaCost ?? "").TotalValue;
}
