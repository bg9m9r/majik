using System.Collections.Generic;
using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.Costs;

/// <summary>
/// #4014 review — a sacrifice paid as a cost publishes a
/// <see cref="PermanentSacrificedEvent"/> (CR 701.16a) even when the cost was
/// built without a bus (a factory's <c>new Sacrifice…Cost()</c>, Reshape,
/// Bone Shards): the one sacrifice helper falls back to the paying game's bus,
/// and the "sacrifice … or discard a card" costs go through it.
/// </summary>
public class SacrificeCostBusFallbackTests
{
    private static (Player alice, List<PermanentSacrificedEvent> seen, System.IDisposable scope) Game()
    {
        var scope = EventBusRegistry.PushScope();
        var alice = new Player("Alice", 20);
        var bus = new EventBus();
        var seen = new List<PermanentSacrificedEvent>();
        bus.Subscribe<PermanentSacrificedEvent>(seen.Add);
        EventBusRegistry.Set(alice, bus);
        return (alice, seen, scope);
    }

    private static T OnBattlefield<T>(Player owner, T card) where T : ICard
    {
        card.SetOwner(owner);
        if (card is Permanent p) p.SetController(owner);
        owner.Zones.Battlefield.AddCard(card);
        card.SetZone(ZoneType.Battlefield);
        return card;
    }

    [Fact]
    public void ABuslessArtifactSacrifice_PublishesOnThePayersBus()
    {
        var (alice, seen, scope) = Game();
        using (scope)
        {
            var stone = OnBattlefield(alice, new Artifact("Mind Stone", manaCost: "2"));

            new SacrificeAnArtifactAdditionalCost().Pay(alice).Should().BeTrue();

            seen.Should().ContainSingle().Which.SacrificedCard.Should().BeSameAs(stone);
        }
    }

    [Fact]
    public void ABuslessSacrificeOrDiscard_PublishesWhenItSacrifices()
    {
        var (alice, seen, scope) = Game();
        using (scope)
        {
            var bears = OnBattlefield(alice, new Creature("Grizzly Bears", "{1}{G}", 2, 2));

            new SacrificeCreatureOrDiscardCardAdditionalCost().Pay(alice).Should().BeTrue();

            bears.Zone.Should().Be(ZoneType.Graveyard);
            seen.Should().ContainSingle().Which.SacrificedCard.Should().BeSameAs(bears);
        }
    }
}
