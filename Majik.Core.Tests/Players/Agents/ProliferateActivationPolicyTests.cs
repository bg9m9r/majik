using Majik.Core.Zones;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Counters;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Players.Agents;

/// <summary>
/// The bots' rule for activating an ability that only proliferates
/// (<see cref="ProliferateActivationPolicy"/>, CR 701.34): Yawgmoth's
/// "{B}{B}, Discard a card: Proliferate" is worth a card only when the
/// proliferate shrinks or kills an opposing creature, adds poison or
/// loyalty, or the discard is a surplus land; never a spell for a lone +1/+1.
/// </summary>
public sealed class ProliferateActivationPolicyTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;
    private Player[] Players => new[] { _alice, _bob };

    private ActivatedAbility YawgmothsProliferate()
    {
        var yawg = YawgmothFactory.Create(_alice);
        yawg.SetController(_alice);
        _game.Place(_alice, yawg);
        return yawg.Abilities.OfType<ActivatedAbility>().Single(a => a.Costs.Any(c => c is DiscardACardCost));
    }

    private Creature Creature(Player controller, string name, CounterType? kind = null)
    {
        var c = new Creature(name, "1G", 3, 3);
        c.SetOwner(controller);
        c.SetController(controller);
        _game.Place(controller, c);
        if (kind != null) c.Counters.Add(kind, 1);
        return c;
    }

    private void Hand(params ICard[] cards)
    {
        foreach (var c in cards) _game.Place(_alice, c, ZoneType.Hand);
    }

    private void LandsInPlay(int n)
    {
        for (var i = 0; i < n; i++) _game.Place(_alice, new Land("Swamp"));
    }

    [Fact]
    public void ALonePlusOneCounter_IsNotWorthASpell()
    {
        var ability = YawgmothsProliferate();
        Creature(_alice, "Grown", CounterType.PlusOnePlusOne);
        LandsInPlay(2);
        Hand(new Card("Lightning Bolt", "{R}"), new Card("Duress", "{B}"));

        ProliferateActivationPolicy.WorthActivating(ability, _alice, Players).Should().BeFalse(
            "a spell is never discarded for a lone +1/+1 counter");
    }

    [Fact]
    public void ALonePlusOneCounter_IsWorthASurplusLand()
    {
        var ability = YawgmothsProliferate();
        Creature(_alice, "Grown", CounterType.PlusOnePlusOne);
        LandsInPlay(2);
        Hand(new Land("Swamp"), new Land("Swamp"), new Card("Lightning Bolt", "{R}"));

        ProliferateActivationPolicy.WorthActivating(ability, _alice, Players).Should().BeTrue(
            "the discard policy gives up a second land in hand");
    }

    [Fact]
    public void AMinusOneCounterOnAnOpposingCreature_IsWorthASpell()
    {
        var ability = YawgmothsProliferate();
        Creature(_bob, "Withered", CounterType.MinusOneMinusOne);
        LandsInPlay(2);
        Hand(new Card("Lightning Bolt", "{R}"), new Card("Duress", "{B}"));

        ProliferateActivationPolicy.WorthActivating(ability, _alice, Players).Should().BeTrue(
            "it shrinks or kills an opposing creature");
    }

    [Fact]
    public void PoisonOnTheOpponent_IsWorthASpell()
    {
        var ability = YawgmothsProliferate();
        _bob.AddPoisonCounters(3);
        Hand(new Card("Lightning Bolt", "{R}"), new Card("Duress", "{B}"));

        ProliferateActivationPolicy.WorthActivating(ability, _alice, Players).Should().BeTrue();
    }

    [Fact]
    public void NothingToChoose_IsNeverWorthIt()
    {
        var ability = YawgmothsProliferate();
        Creature(_alice, "Plain");
        Hand(new Land("Swamp"), new Land("Swamp"));

        ProliferateActivationPolicy.WorthActivating(ability, _alice, Players).Should().BeFalse();
    }

    [Fact]
    public void WithoutACardCost_AnyChoiceIsWorthIt()
    {
        var bastion = KarnsBastionFactory.Create(_alice);
        _game.Place(_alice, bastion);
        var ability = bastion.Abilities.OfType<ActivatedAbility>().Single(ProliferateActivationPolicy.OnlyProliferates);
        Creature(_alice, "Grown", CounterType.PlusOnePlusOne);

        ProliferateActivationPolicy.WorthActivating(ability, _alice, Players).Should().BeTrue(
            "Karn's Bastion pays mana and a tap, not a card");
    }
}
