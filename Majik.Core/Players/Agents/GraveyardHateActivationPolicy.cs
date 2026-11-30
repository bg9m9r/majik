using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Zones;

namespace Majik.Core.Players.Agents;

/// <summary>
/// #4219 — the bots' one rule for graveyard hate: an activated ability whose
/// only value is exiling cards from graveyards (Relic of Progenitus, Tormod's
/// Crypt, Nihil Spellbomb, Soul-Guide Lantern) is held until there is a
/// graveyard threat to answer. Spent with nothing to answer, the card is gone
/// for a draw at best, and it is not there when the reanimation spell comes.
/// Used where the bots' activations are offered
/// (<c>LegalActionEnumerator.ForPriority</c>), so the heuristic bot under every
/// set of weights and the search bot follow it alike.
/// <para>A graveyard threat, against <c>self</c>:</para>
/// <list type="bullet">
///   <item>an opponent's spell or ability on the stack that targets a card in a
///   graveyard (a reanimation spell, Unburial Rites) or that takes cards from
///   a graveyard ("return ... from your graveyard");</item>
///   <item>a card in an opponent's graveyard that can be used from there:
///   flashback (printed or granted, CR 702.34), escape (CR 702.138), a granted
///   graveyard cast, or an ability activated from the graveyard (unearth,
///   embalm, scavenge: CR 602.1, 113.6);</item>
///   <item>a creature card in an opponent's graveyard worth reanimating
///   (mana value or power 5 or more).</item>
/// </list>
/// </summary>
public static class GraveyardHateActivationPolicy
{
    /// <summary>The smallest mana value or power of a creature card treated as a reanimation target.</summary>
    public const int ReanimationTargetSize = 5;

    // Value beyond the exile: an ability that also puts counters, gains life,
    // makes a token, deals damage or returns a card (Scavenging Ooze, Agatha's
    // Soul Cauldron) is judged on that value, not held.
    private static readonly string[] OtherValue =
        ["counter", "life", "create", "token", "damage", "return", "destroy", "mana"];

    /// <summary>Whether <paramref name="ability"/>'s only value is exiling cards
    /// from graveyards (a draw riding along, as on Relic, is not value enough).</summary>
    public static bool IsGraveyardHate(IActivatedAbility ability)
    {
        if (ability is not ActivatedAbility a || a.Effects.Count == 0) return false;
        var text = string.Join(" | ", a.Effects.Select(e => e.Description ?? string.Empty)).ToLowerInvariant();
        if (!text.Contains("graveyard", StringComparison.Ordinal) || !text.Contains("exile", StringComparison.Ordinal)) return false;
        return !OtherValue.Any(v => text.Contains(v, StringComparison.Ordinal));
    }

    /// <summary>Whether <paramref name="self"/> should activate <paramref name="ability"/>
    /// now. Abilities that are not graveyard hate are not judged here and return true.</summary>
    public static bool WorthActivating(IActivatedAbility ability, Player self, IReadOnlyList<Player> players, Majik.Core.Stack.Stack stack) =>
        !IsGraveyardHate(ability) || ThreatExists(self, players, stack);

    /// <summary>Whether a graveyard threat to <paramref name="self"/> exists (see the type's rules).</summary>
    public static bool ThreatExists(Player self, IReadOnlyList<Player> players, Majik.Core.Stack.Stack stack)
    {
        ArgumentNullException.ThrowIfNull(self);
        foreach (var entry in stack.GetAll())
        {
            var o = Majik.Core.Stack.StackEntry.Unwrap(entry);
            if (o is not Majik.Core.Stack.IStackObject so || ReferenceEquals(so.Controller, self)) continue;
            if (ReachesIntoAGraveyard(o)) return true;
        }
        foreach (var p in players)
        {
            if (ReferenceEquals(p, self)) continue;
            foreach (var card in p.Zones.Graveyard.GetCards())
                if (UsableFromGraveyard(card)) return true;
        }
        return false;
    }

    private static bool ReachesIntoAGraveyard(object stackObject)
    {
        IEnumerable<object> targets;
        IEnumerable<IEffect> effects;
        switch (stackObject)
        {
            case Majik.Core.Spells.Spell s:
                targets = s.Targets.Cast<object>().Concat(s.ChosenTargets);
                effects = s.Effects;
                break;
            case ActivatedAbility a:
                targets = a.ChosenTargets.SelectMany(t => t);
                effects = a.Effects;
                break;
            case TriggeredAbility t:
                targets = t.ChosenTargets.SelectMany(x => x);
                effects = t.Effects;
                break;
            default:
                return false;
        }
        if (targets.Any(t => Majik.Core.Stack.StackEntry.Unwrap(t) is ICard { Zone: ZoneType.Graveyard })) return true;
        return effects.Any(e => (e.Description ?? string.Empty).Contains("from", StringComparison.OrdinalIgnoreCase)
            && e.Description!.Contains("graveyard", StringComparison.OrdinalIgnoreCase)
            && !e.Description.Contains("exile", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Whether its owner can use <paramref name="card"/> from the graveyard,
    /// or it is a creature worth reanimating.</summary>
    public static bool UsableFromGraveyard(ICard card)
    {
        if (card is Card c)
        {
            if (c.PrintedFlashback is not null || c.RuntimeFlashbackCost is not null) return true;
            if (c.RuntimeGraveyardCastCost is not null || c.RuntimeGraveyardNonOwnerCastAllowedCaster is not null) return true;
            if (EscapeAltCostProbe.DefaultLookup(card) is not null) return true;
            if (c.Abilities.OfType<IActivatedAbility>().Any(a => ActivationZone.Of(a) == ZoneType.Graveyard)) return true;
        }
        if (card is Creature creature)
        {
            var manaValue = Majik.Core.ValueObjects.ManaCost.Parse(card.ManaCost ?? string.Empty).TotalValue;
            if (manaValue >= ReanimationTargetSize || creature.Power >= ReanimationTargetSize) return true;
        }
        return false;
    }
}
