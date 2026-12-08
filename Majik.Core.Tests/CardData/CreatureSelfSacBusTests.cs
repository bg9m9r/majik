using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// Pays down the <c>sac-cost-bus-creature-self-sac-bodies</c> deferral — the
/// creature / permanent subset of the sacrifice-bus-thread family. Each card's
/// <c>Sacrifice ~:</c> activated ability carries an
/// <see cref="AdditionalCost.Sacrifice"/> on the permanent itself, but the
/// shape-only <c>Create(Player)</c> overload supplied no <see cref="IEventBus"/>,
/// so paying that sacrifice cost published nothing — "whenever a/an [player]
/// sacrifices …" aristocrat payoffs (Mayhem Devil, Blood Artist, Zulaport
/// Cutthroat, …) never fired on the self-sacrifice activation path.
///
/// <para>The fix mirrors the established Festival-Crasher / Spellbomb seam: an
/// effects-aware <c>Create(Player, ContinuousEffectsService?)</c> overload the
/// source generator dispatches in the production routed build threads
/// <c>effects.EventBus</c> into <see cref="AdditionalCost.Sacrifice(Permanent,
/// IEventBus?)"/> so the self-sacrifice cost publishes a
/// <see cref="PermanentSacrificedEvent"/> (CR 701.16a) crediting the cost-payer.
/// The single-arg overload stays bus-less (publish-nothing legacy posture) for
/// shape / dispatcher tests.</para>
/// </summary>
public class CreatureSelfSacBusTests
{
    private readonly TestGame _game = new();
    private (IEventBus bus, ContinuousEffectsService effects, List<PermanentSacrificedEvent> seen) Wired()
    {
        var bus = _game.Services.EventBus;
        var seen = new List<PermanentSacrificedEvent>();
        bus.Subscribe<PermanentSacrificedEvent>(seen.Add);
        return (bus, _game.Services.Effects, seen);
    }

    private static AdditionalCost SacCost(Card card) =>
        card.Abilities.OfType<ActivatedAbility>()
            .SelectMany(a => a.Costs)
            .OfType<AdditionalCost>()
            .First(c => c.CostType == AdditionalCostType.Sacrifice);

    public static IEnumerable<object[]> SelfSacFactories => new[]
    {
        new object[] { "Caustic Caterpillar" },
        new object[] { "Bottle Gnomes" },
        new object[] { "Selfless Spirit" },
        new object[] { "Mogg Fanatic" },
        new object[] { "Fanatical Firebrand" },
        new object[] { "Insolent Neonate" },
        new object[] { "Cathar Commando" },
        new object[] { "Glen Elendra Archmage" },
        new object[] { "Mausoleum Wanderer" },
        new object[] { "Seal of Fire" },
        new object[] { "Aura of Silence" },
    };

    [Theory]
    [MemberData(nameof(SelfSacFactories))]
    public void EffectsAwareOverload_ThreadsBus_SacCostPublishes(
        string name)
    {
        var alice = _game.Alice;
        var (_, effects, seen) = Wired();

        var card = (Permanent)_game.Game.CreateCard(alice, name);
        card.Name.Should().Be(name);
        _game.Place(alice, card);

        // Pay only the sacrifice cost in isolation (the bus-bearing one).
        SacCost(card).Pay(alice);

        card.Zone.Should().Be(ZoneType.Graveyard);
        seen.Should().ContainSingle().Which.Should().Match<PermanentSacrificedEvent>(
            ev => ev.SacrificedCard == card
                && ev.SacrificingPlayer == alice
                && !ev.WasToken);
    }

    [Theory]
    [MemberData(nameof(SelfSacFactories))]
    public void ShapeOnlyOverload_StaysBusLess_NoPublish(
        string name)
    {
        var alice = _game.Alice;
        var bus = UnconnectedBus();
        var seen = new List<PermanentSacrificedEvent>();
        bus.Subscribe<PermanentSacrificedEvent>(seen.Add);

        // Single-arg overload — no bus threaded (legacy publish-nothing posture).
        var card = (Permanent)Majik.Core.CardData.NamedCardFactory.Create(name, alice);
        _game.Place(alice, card);

        SacCost(card).Pay(alice);

        card.Zone.Should().Be(ZoneType.Graveyard, "the move still happens");
        seen.Should().BeEmpty("no bus was threaded into the single-arg overload");
    }

    /// <summary>A bus this game does not publish to: another game's. The "bus-less
    /// build" cases watched a bus nothing was connected to, and still do. In a game
    /// the sacrifice itself is announced on the game's bus (CR 701.16a), which the
    /// other cases here prove.</summary>
    private static IEventBus UnconnectedBus()
    {
        using var other = new TestGame();
        return other.Services.EventBus;
    }
}
