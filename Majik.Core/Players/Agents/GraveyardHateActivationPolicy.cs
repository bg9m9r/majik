using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Zones;

namespace Majik.Core.Players.Agents;

/// <summary>
/// #4219 — the bots' one rule for graveyard hate: an activated ability whose
/// only effect exiles cards from graveyards (marked
/// <see cref="ActivatedAbility.ExilesGraveyardCards"/>: Relic of Progenitus,
/// Tormod's Crypt, Nihil Spellbomb, Soul-Guide Lantern, Faerie Macabre,
/// Scavenger Grounds, Sentinel Totem) is held until there is a graveyard threat
/// to answer. Spent with nothing to answer, the card is gone for a draw at
/// best, and it is not there when the reanimation spell comes. Used where the
/// bots' activations are offered (<c>LegalActionEnumerator.ForPriority</c>),
/// so the heuristic bot under every set of weights and the search bot follow
/// it alike.
/// <para>A graveyard threat, against <c>self</c>:</para>
/// <list type="bullet">
///   <item>an opponent's spell or ability on the stack that, resolved now,
///   would move a card out of a graveyard (anywhere but exile): a reanimation
///   spell, Living End, a persist or undying trigger. Seen by resolving it in
///   a copy of the game (<see cref="Majik.Core.Simulation.StackDryRun"/>), not
///   from its wording;</item>
///   <item>a card in an opponent's graveyard with an ability that works there:
///   flashback (printed or granted, CR 702.34), escape (CR 702.138), a granted
///   graveyard cast, an ability activated from the graveyard (unearth,
///   embalm, scavenge: CR 602.1, 113.6), or a triggered ability that triggers
///   from the graveyard (Bloodghast, Arclight Phoenix, Vengevine, Narcomoeba);</item>
///   <item>a creature card in an opponent's graveyard worth reanimating
///   (mana value or power 5 or more).</item>
/// </list>
/// </summary>
public static class GraveyardHateActivationPolicy
{
    /// <summary>The smallest mana value or power of a creature card treated as a reanimation target.</summary>
    public const int ReanimationTargetSize = 5;

    /// <summary>Whether <paramref name="ability"/> is graveyard hate (its only effect exiles graveyard cards).</summary>
    public static bool IsGraveyardHate(IActivatedAbility ability) =>
        ability is ActivatedAbility { ExilesGraveyardCards: true };

    /// <summary>Whether <paramref name="self"/> should activate <paramref name="ability"/>
    /// now. Abilities that are not graveyard hate are not judged here and return true.</summary>
    public static bool WorthActivating(IActivatedAbility ability, Player self, IReadOnlyList<Player> players, Majik.Core.Stack.Stack stack) =>
        !IsGraveyardHate(ability) || ThreatExists(self, players, stack);

    /// <summary>Whether a graveyard threat to <paramref name="self"/> exists (see the type's rules).</summary>
    public static bool ThreatExists(Player self, IReadOnlyList<Player> players, Majik.Core.Stack.Stack stack)
    {
        ArgumentNullException.ThrowIfNull(self);
        foreach (var p in players)
        {
            if (ReferenceEquals(p, self)) continue;
            foreach (var card in p.Zones.Graveyard.GetCards())
                if (UsableFromGraveyard(card)) return true;
        }
        foreach (var entry in stack.GetAll())
        {
            if (ReferenceEquals(entry.Controller, self)) continue;
            if (Majik.Core.Simulation.StackDryRun.MovesACardOutOfAGraveyard(entry, players)) return true;
        }
        return false;
    }

    /// <summary>Whether <paramref name="card"/> has an ability that works from
    /// the graveyard, or is a creature worth reanimating.</summary>
    public static bool UsableFromGraveyard(ICard card)
    {
        if (card is Card c)
        {
            if (c.PrintedFlashback is not null || c.RuntimeFlashbackCost is not null) return true;
            if (c.RuntimeGraveyardCastCost is not null || c.RuntimeGraveyardNonOwnerCastAllowedCaster is not null) return true;
            if (EscapeAltCostProbe.DefaultLookup(card) is not null) return true;
            foreach (var ability in c.Abilities)
            {
                if (ability is IActivatedAbility activated && ActivationZone.Of(activated) == ZoneType.Graveyard) return true;
                if (ability is TriggeredAbility triggered && triggered.ActiveZones.Contains(ZoneType.Graveyard)) return true;
            }
        }
        if (Majik.Core.Cards.CurrentTypes.HasType(card, Majik.Core.Cards.Types.CardType.Creature)
            && (Majik.Core.Rules.SpellManaValue.Of(card) >= ReanimationTargetSize
                || (card is Permanent printed && printed.CardPowerAndToughness()?.Power >= ReanimationTargetSize)))
            return true;
        return false;
    }
}
