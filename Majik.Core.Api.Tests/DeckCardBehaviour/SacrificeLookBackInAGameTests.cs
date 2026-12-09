using FluentAssertions;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #5344, #5315 — a sacrifice trigger looks back across a simultaneous move
/// (CR 603.10a), and every sacrifice announces itself (CR 701.21a). Mayhem
/// Devil ("Whenever a player sacrifices a permanent, Mayhem Devil deals 1 damage
/// to any target.") is sacrificed with the other permanents of an "each player
/// sacrifices" effect, of Living End and of a state-based action, and triggers
/// for each, itself included. Real games through <see cref="GameFacade"/>.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class SacrificeLookBackInAGameTests
{
    /// <summary>What the game published about the sacrifices, in order.</summary>
    private sealed class Announced
    {
        public List<string> Order { get; } = new();
        public List<PermanentSacrificedEvent> Sacrifices { get; } = new();

        public Announced(GameFacade facade)
        {
            facade.EventBus.Subscribe<CardMovedEvent>(e =>
            {
                if (e.FromZone == ZoneType.Battlefield && e.ToZone != ZoneType.Battlefield)
                    lock (Order) Order.Add("moved:" + e.Card.Name);
            });
            facade.EventBus.Subscribe<PermanentSacrificedEvent>(e =>
            {
                lock (Order)
                {
                    Order.Add("sacrificed:" + e.SacrificedCard.Name);
                    Sacrifices.Add(e);
                }
            });
            facade.EventBus.Subscribe<CardsMovedTogetherEvent>(_ => { lock (Order) Order.Add("together"); });
        }

        /// <summary>CR 603.10a — the moves, then the sacrifices, then the end of the event.</summary>
        public void ShouldBeOneEventOf(params string[] sacrificed)
        {
            var n = sacrificed.Length;
            Order.Should().HaveCount(2 * n + 1, string.Join(", ", Order));
            Order.Take(n).Should().OnlyContain(o => o.StartsWith("moved:"), "each move is announced first");
            Order.Skip(n).Take(n).Should().OnlyContain(o => o.StartsWith("sacrificed:"), "then each sacrifice, inside the event");
            Order.Last().Should().Be("together", "and the event is closed after them");
            Order.Take(n).Select(o => o["moved:".Length..]).Should().BeEquivalentTo(sacrificed);
            Order.Skip(n).Take(n).Select(o => o["sacrificed:".Length..]).Should().BeEquivalentTo(sacrificed);
        }
    }

    private static string[] Lands(string land, int n) => Enumerable.Repeat(land, n).ToArray();

    [Fact]
    public async Task EachPlayerSacrifices_MayhemDevilSacrificedWithAnotherPermanent_TriggersForBoth()
    {
        // Plaguecrafter: "each player sacrifices a creature or planeswalker."
        var t = LiveTable.Create(
            new Seat(Hand: ["Plaguecrafter"], Battlefield: ["Mayhem Devil", .. Lands("Swamp", 3)]),
            new Seat(Battlefield: ["Grizzly Bears"]));
        t.PreferNames.AddRange(["Mayhem Devil", "Grizzly Bears"]);
        var announced = new Announced(t.Facade);
        var plaguecrafter = t.In(t.Alice, ZoneType.Hand, "Plaguecrafter");

        await t.RunAsync(t.InMain(() => LiveTable.Cast(plaguecrafter)), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        t.In(t.Alice, ZoneType.Graveyard, "Mayhem Devil").Zone.Should().Be(ZoneType.Graveyard);
        t.In(t.Bob, ZoneType.Graveyard, "Grizzly Bears").Zone.Should().Be(ZoneType.Graveyard);
        announced.ShouldBeOneEventOf("Mayhem Devil", "Grizzly Bears");
        t.Bob.LifeTotal.Should().Be(18,
            "Mayhem Devil triggers for the sacrifice of Grizzly Bears and for its own: it was on the battlefield "
            + "when they were sacrificed together (CR 603.10a)");
        t.Alice.LifeTotal.Should().Be(20);
    }

    [Fact]
    public async Task LivingEnd_AnnouncesItsSacrifices_AndMayhemDevilTriggersForEach()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Living End"], Battlefield: ["Mayhem Devil", .. Lands("Swamp", 4)], Graveyard: ["Llanowar Elves"]),
            new Seat(Battlefield: ["Memnite", "Grizzly Bears"]));
        var announced = new Announced(t.Facade);
        var livingEnd = t.In(t.Alice, ZoneType.Hand, "Living End");

        // Living End has no mana cost: Alice suspends it (3 time counters) and it is
        // cast, free, at her upkeep three turns later.
        await t.RunAsync(
            t.InMain(() => new Majik.Core.Api.Commands.CastSpellCommand(
                livingEnd.InstanceId, Array.Empty<Guid>(), null, null, CastOptionId: "suspend")),
            maxTurns: 7);

        t.Problems.Should().BeEmpty();
        announced.Sacrifices.Select(e => e.SacrificedCard.Name).Should()
            .BeEquivalentTo(new[] { "Mayhem Devil", "Memnite", "Grizzly Bears" }, "CR 701.21a — Living End's creatures are sacrificed");
        t.In(t.Alice, ZoneType.Battlefield, "Llanowar Elves").Zone.Should().Be(ZoneType.Battlefield,
            "the card exiled from the graveyard returns");
        t.Bob.LifeTotal.Should().Be(17, "Mayhem Devil triggers for each of the three sacrificed creatures");
    }

    [Fact]
    public async Task SagaSacrificedAfterItsLastChapter_TriggersMayhemDevil()
    {
        // CR 714.4: the Saga's controller sacrifices it (a state-based action).
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Mayhem Devil", "Urza's Saga"]),
            new Seat());
        var announced = new Announced(t.Facade);

        await t.RunAsync(_ => null, maxTurns: 5);

        t.Problems.Should().BeEmpty();
        announced.Sacrifices.Should().ContainSingle(e => e.SacrificedCard.Name == "Urza's Saga")
            .Which.SacrificingPlayer.Should().BeSameAs(t.Alice);
        t.Bob.LifeTotal.Should().Be(19, "Mayhem Devil saw the Saga's sacrifice");
    }

    [Fact]
    public async Task AStolenMayhemDevil_SacrificedWithAnotherPermanent_TriggersForItsThief()
    {
        // Alice takes Bob's Mayhem Devil (Sower of Temptation), then Plaguecrafter makes
        // each player sacrifice: she sacrifices the Devil she controls but does not
        // own, Bob his Memnite. The triggers are Alice's, from the Devil as it left
        // (CR 603.10a), and the Devil goes to its owner's graveyard (CR 400.3).
        var t = LiveTable.Create(
            new Seat(Hand: ["Sower of Temptation", "Plaguecrafter"], Battlefield: [.. Lands("Island", 4), .. Lands("Swamp", 3)]),
            new Seat(Battlefield: ["Mayhem Devil", "Memnite"]));
        var devil = t.In(t.Bob, ZoneType.Battlefield, "Mayhem Devil");
        t.PreferTargets.Add(devil.InstanceId);
        t.PreferNames.Add("Mayhem Devil");
        var announced = new Announced(t.Facade);
        var sower = t.In(t.Alice, ZoneType.Hand, "Sower of Temptation");
        var plaguecrafter = t.In(t.Alice, ZoneType.Hand, "Plaguecrafter");

        await t.RunAsync(t.InMain(() => LiveTable.Cast(sower), () => LiveTable.Cast(plaguecrafter)), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        devil.Zone.Should().Be(ZoneType.Graveyard);
        t.Bob.Zones.Graveyard.GetCards().Should().Contain(devil, "a sacrificed card goes to its owner's graveyard");
        announced.Sacrifices.Single(e => e.SacrificedCard == devil).SacrificingPlayer.Should().BeSameAs(t.Alice,
            "the player who controlled it sacrifices it (CR 701.21a)");
        announced.Sacrifices.Should().HaveCount(2);
        t.Bob.LifeTotal.Should().Be(18, "the stolen Devil's triggers are Alice's: they hit Bob twice");
        t.Alice.LifeTotal.Should().Be(20);
    }

    [Fact]
    public async Task AtAThreeSeatTable_MayhemDevilTriggersForEveryPlayersSacrifice()
    {
        var t = LiveTable.CreateThreeSeats(
            new Seat(Hand: ["Plaguecrafter"], Battlefield: ["Mayhem Devil", .. Lands("Swamp", 3)]),
            new Seat(Battlefield: ["Grizzly Bears"]),
            new Seat(Battlefield: ["Memnite"]));
        t.PreferNames.AddRange(["Mayhem Devil", "Grizzly Bears", "Memnite"]);
        var announced = new Announced(t.Facade);
        var plaguecrafter = t.In(t.Alice, ZoneType.Hand, "Plaguecrafter");

        await t.RunAsync(t.InMain(() => LiveTable.Cast(plaguecrafter)), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        announced.ShouldBeOneEventOf(
            announced.Sacrifices.Select(e => e.SacrificedCard.Name).ToArray());
        announced.Sacrifices.Select(e => e.SacrificedCard.Name).Should()
            .BeEquivalentTo("Mayhem Devil", "Grizzly Bears", "Memnite");
        announced.Sacrifices.Select(e => e.SacrificingPlayer).Should().BeEquivalentTo(new Player[] { t.Alice, t.Bob, t.Carol });
        (t.Bob.LifeTotal + t.Carol.LifeTotal).Should().Be(37, "three triggers, 1 damage each, at the opponents");
        t.Alice.LifeTotal.Should().Be(20);
    }
}
