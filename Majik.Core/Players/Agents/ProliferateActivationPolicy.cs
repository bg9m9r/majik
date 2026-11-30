using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Counters;

namespace Majik.Core.Players.Agents;

/// <summary>
/// The bots' one rule for whether an ability that only proliferates
/// (CR 701.34; every effect a <see cref="Majik.Core.Primitives.ProliferateEffect"/>)
/// is worth activating, weighed against its cost. Used where the bot's
/// activations are offered and scored, so the two cannot disagree.
/// <list type="bullet">
///   <item>Nothing the proliferate policy would choose: never.</item>
///   <item>No card cost (Karn's Bastion's {4}, {T}): whenever it chooses something.</item>
///   <item>A card cost ("Discard a card": Yawgmoth, Thran Physician) only when
///   the proliferate does real harm or real good:
///   <list type="bullet">
///     <item>it adds a -1/-1 counter to an opposing creature (kills or shrinks it);</item>
///     <item>it adds poison to an opponent who has poison;</item>
///     <item>it adds loyalty to its controller's planeswalker;</item>
///   </list>
///   or the card <see cref="DiscardCostPolicy"/> would discard is a surplus
///   land. A spell is never discarded for +1/+1 counters alone.</item>
/// </list>
/// </summary>
public static class ProliferateActivationPolicy
{
    /// <summary>Whether <paramref name="ability"/> only proliferates.</summary>
    public static bool OnlyProliferates(IActivatedAbility ability) =>
        ability is ActivatedAbility a && a.Effects.Count > 0
        && a.Effects.All(e => e is Majik.Core.Primitives.ProliferateEffect);

    /// <summary>
    /// Whether <paramref name="self"/> should activate <paramref name="ability"/>
    /// (one that <see cref="OnlyProliferates"/>) now. Abilities that do more
    /// than proliferate are not judged here and return true.
    /// </summary>
    public static bool WorthActivating(IActivatedAbility ability, Player self, IReadOnlyList<Player> players)
    {
        ArgumentNullException.ThrowIfNull(ability);
        ArgumentNullException.ThrowIfNull(self);
        if (!OnlyProliferates(ability)) return true;
        var chosen = ProliferatePolicy.Choose(self, Majik.Core.Primitives.Proliferate.Candidates(players));
        if (chosen.Count == 0) return false;
        if (!ability.Costs.Any(c => c is DiscardACardCost)) return true;
        if (chosen.Any(c => DoesRealWork(self, c))) return true;
        var hand = self.Zones.Hand.GetCards().ToList();
        return hand.Count > 0 && IsSurplusLand(self, DiscardCostPolicy.Choose(self, hand), hand);
    }

    private static bool DoesRealWork(Player self, object candidate) => candidate switch
    {
        Permanent p when !ReferenceEquals(p.Controller ?? p.Owner, self)
            => p.HasType(CardType.Creature) && p.Counters.Count(CounterType.MinusOneMinusOne) > 0,
        Permanent p => p.HasType(CardType.Planeswalker) && p.Counters.Count(CounterType.Loyalty) > 0,
        Player opponent when !ReferenceEquals(opponent, self) => opponent.GetCounters(CounterType.Poison) > 0,
        _ => false,
    };

    private static bool IsSurplusLand(Player self, ICard discard, IReadOnlyList<ICard> hand)
    {
        if (!discard.HasType(CardType.Land)) return false;
        var landsInPlay = self.Zones.Battlefield.GetCards().Count(c => c.HasType(CardType.Land));
        return landsInPlay >= 4 || hand.Count(c => c.HasType(CardType.Land)) >= 2;
    }
}
