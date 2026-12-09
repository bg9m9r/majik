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
/// Each Spellbomb's <c>{T}/{cost}, Sacrifice ~</c> ability carries an
/// <see cref="AdditionalCost.Sacrifice"/> on the spellbomb itself. In a game the
/// zone service announces that sacrifice with its move
/// (<see cref="PermanentSacrificedEvent"/>, CR 701.16a, #5315), so "whenever a/an
/// [opponent] sacrifices …" aristocrat payoffs fire on the activation path. With
/// no game nothing announces it.
/// </summary>
public class SpellbombSacrificeBusTests
{
    private static AdditionalCost SacCost(Artifact bomb) =>
        bomb.Abilities.OfType<ActivatedAbility>()
            .SelectMany(a => a.Costs)
            .OfType<AdditionalCost>()
            .First(c => c.CostType == AdditionalCostType.Sacrifice);

    public static IEnumerable<object[]> SpellbombFactories => new[]
    {
        new object[] { "Pyrite Spellbomb" },
        new object[] { "Aether Spellbomb" },
        new object[] { "Nihil Spellbomb" },
        new object[] { "Necrogen Spellbomb" },
        new object[] { "Sunbeam Spellbomb" },
    };

    [Theory]
    [MemberData(nameof(SpellbombFactories))]
    public void PayingTheSacCost_IsAnnouncedByTheGame(string name)
    {
        var game = new TestGame();
        var alice = game.Alice;
        var seen = game.Record<PermanentSacrificedEvent>();

        var bomb = (Artifact)game.Place(alice, name);

        // Pay only the sacrifice cost in isolation.
        SacCost(bomb).Pay(alice);

        bomb.Zone.Should().Be(ZoneType.Graveyard);
        seen.Should().ContainSingle().Which.Should().Match<PermanentSacrificedEvent>(
            ev => ev.SacrificedCard == bomb
                && ev.SacrificingPlayer == alice
                && !ev.WasToken);
    }

    [Theory]
    [MemberData(nameof(SpellbombFactories))]
    public void WithNoGame_TheMoveStillHappens_AndNothingIsAnnounced(string name)
    {
        var alice = new Player("Alice", 20);
        var bus = new EventBus();
        var seen = new List<PermanentSacrificedEvent>();
        bus.Subscribe<PermanentSacrificedEvent>(seen.Add);

        var bomb = (Artifact)Majik.Core.CardData.NamedCardFactory.Create(name, alice);
        alice.Zones.Battlefield.AddCard(bomb);
        bomb.SetZone(ZoneType.Battlefield);

        SacCost(bomb).Pay(alice);

        bomb.Zone.Should().Be(ZoneType.Graveyard, "the move still happens");
        seen.Should().BeEmpty("with no game there is no zone service to announce it");
    }
}
