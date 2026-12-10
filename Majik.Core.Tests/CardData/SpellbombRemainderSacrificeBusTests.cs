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
/// The rest of the self-sacrifice artifacts (baubles, Implement of Combustion,
/// Codex Shredder, Welding Jar, Hedron Archive, Sojourner's Companion): paying the
/// <see cref="AdditionalCost.Sacrifice"/> on the card itself is announced by the
/// game's zone service (<see cref="PermanentSacrificedEvent"/>, CR 701.16a,
/// #5315). With no game nothing announces it.
/// </summary>
public class SpellbombRemainderSacrificeBusTests
{
    private static AdditionalCost SelfSacCost(Permanent card) =>
        card.Abilities.OfType<ActivatedAbility>()
            .SelectMany(a => a.Costs)
            .OfType<AdditionalCost>()
            .First(c => c.CostType == AdditionalCostType.Sacrifice);

    public static IEnumerable<object[]> RemainderFactories => new[]
    {
        new object[] { "Conjurer's Bauble" },
        new object[] { "Vexing Bauble" },
        new object[] { "Urza's Bauble" },
        new object[] { "Mishra's Bauble" },
        new object[] { "Implement of Combustion" },
        new object[] { "Codex Shredder" },
        new object[] { "Welding Jar" },
        new object[] { "Hedron Archive" },
        new object[] { "Sojourner's Companion" },
    };

    [Theory]
    [MemberData(nameof(RemainderFactories))]
    public void PayingTheSacCost_IsAnnouncedByTheGame(string name)
    {
        var game = new TestGame();
        var alice = game.Alice;
        var seen = game.Record<PermanentSacrificedEvent>();

        var card = (Permanent)game.Place(alice, name);

        // Pay only the sacrifice cost in isolation.
        SelfSacCost(card).Pay(alice);

        card.Zone.Should().Be(ZoneType.Graveyard);
        seen.Should().ContainSingle().Which.Should().Match<PermanentSacrificedEvent>(
            ev => ev.SacrificedCard == card
                && ev.SacrificingPlayer == alice
                && !ev.WasToken);
    }

    [Theory]
    [MemberData(nameof(RemainderFactories))]
    public void WithNoGame_TheMoveStillHappens_AndNothingIsAnnounced(string name)
    {
        var alice = new Player("Alice", 20);
        var bus = new EventBus();
        var seen = new List<PermanentSacrificedEvent>();
        bus.Subscribe<PermanentSacrificedEvent>(seen.Add);

        var card = (Permanent)Majik.Core.CardData.NamedCardFactory.Create(name, alice);
        alice.Zones.Battlefield.AddCard(card);
        card.SetZone(ZoneType.Battlefield);

        SelfSacCost(card).Pay(alice);

        card.Zone.Should().Be(ZoneType.Graveyard, "the move still happens");
        seen.Should().BeEmpty("with no game there is no zone service to announce it");
    }
}
