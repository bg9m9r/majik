using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4039 — the zone moves that used to edit the zone lists by hand (mill, the
/// token sacrifice for mana, library to exile) are moves the game sees: each
/// is announced once (<see cref="CardMovedEvent"/>), so a trigger that reads
/// the move fires (CR 603.2, 603.6, 603.10). They go through the zone funnel
/// (#3929: a direct add to a graveyard, exile or battlefield in a live game is
/// committed by the zone service). <see cref="LiveTable"/> also fails any game
/// in which one of those moves is made outside the zone service.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class SilentZoneMovesInAGameTests
{
    private static void OnTop(LiveTable t, string name)
    {
        var card = t.Alice.Zones.Library.GetCards().First(c => c.Name == name);
        t.Alice.Zones.Library.RemoveCard(card);
        t.Alice.Zones.Library.InsertCardAt(0, card);
    }

    private static List<(string Name, ZoneType From, ZoneType To)> Moves(LiveTable t)
    {
        var moves = new List<(string, ZoneType, ZoneType)>();
        t.Facade.EventBus.Subscribe<CardMovedEvent>(e => { lock (moves) moves.Add((e.Card.Name, e.FromZone, e.ToZone)); });
        return moves;
    }

    /// <summary>Mill (CR 701.13, <c>MillAction</c>): Stitcher's Supplier's
    /// enters trigger mills Narcomoeba, whose "put into your graveyard from
    /// your library" trigger puts it onto the battlefield.</summary>
    [Fact]
    public async Task Mill_StitchersSupplier_Narcomoeba_SeesTheMill()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Stitcher's Supplier"], Battlefield: ["Swamp"], Library: ["Narcomoeba"]), new Seat());
        var moves = Moves(t);
        var supplier = t.In(t.Alice, ZoneType.Hand, "Stitcher's Supplier");

        // The library is shuffled as the game starts: Narcomoeba goes on top then.
        await t.RunAsync(t.InMain(() => { OnTop(t, "Narcomoeba"); return LiveTable.Cast(supplier); }));

        t.Problems.Should().BeEmpty();
        moves.Should().Contain(("Narcomoeba", ZoneType.Library, ZoneType.Graveyard));
        t.Alice.Zones.Battlefield.GetCards().Should().Contain(c => c.Name == "Narcomoeba", "its trigger saw the mill");
    }

    /// <summary>Grist, the Hunger Tide's +1 (the Yawgmoth deck) mills through
    /// the same path: the mill is announced, and Narcomoeba sees it.</summary>
    [Fact]
    public async Task Mill_GristPlusOne_PublishesTheMill()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Grist, the Hunger Tide"], Library: ["Narcomoeba"]), new Seat());
        var moves = Moves(t);
        var grist = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Grist, the Hunger Tide");
        var plusOne = grist.Abilities.OfType<Majik.Core.Abilities.LoyaltyAbility>().First(a => a.LoyaltyChange == 1);

        await t.RunAsync(t.InMain(() => { OnTop(t, "Narcomoeba"); return new ActivateLoyaltyAbilityCommand(grist.InstanceId, plusOne.Id); }));

        t.Problems.Should().BeEmpty();
        moves.Should().Contain(("Narcomoeba", ZoneType.Library, ZoneType.Graveyard));
        t.Alice.Zones.Battlefield.GetCards().Should().Contain(c => c.Name == "Narcomoeba");
    }

    /// <summary>Token sacrifice for mana (<c>TokenFactory.SacrificeToken</c>):
    /// an Eldrazi Spawn sacrificed to pay for Expedition Map dies, and Blood
    /// Artist's "another creature dies" trigger drains Bob.</summary>
    [Fact]
    public async Task TokenSacrifice_EldraziSpawnForMana_Dies_BloodArtistTriggers()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Nest Invader", "Expedition Map"], Battlefield: ["Forest", "Forest", "Blood Artist"]), new Seat());
        var moves = Moves(t);
        t.PreferTargets.Add(t.Bob.Id);
        var invader = t.In(t.Alice, ZoneType.Hand, "Nest Invader");
        var ring = t.In(t.Alice, ZoneType.Hand, "Expedition Map");
        t.ManaAnswer = _ =>
            t.Alice.Zones.Battlefield.GetCards().FirstOrDefault(c => c.Name == "Eldrazi Spawn") is { } spawn
                ? new ChooseManaCommand(new[] { spawn.InstanceId })
                : null;

        await t.RunAsync(t.InMain(() => LiveTable.Cast(invader), () => LiveTable.Cast(ring)));

        t.Problems.Should().BeEmpty();
        ring.Zone.Should().Be(ZoneType.Battlefield, "the Spawn paid for it");
        moves.Should().Contain(m => m.Name == "Eldrazi Spawn" && m.From == ZoneType.Battlefield && m.To == ZoneType.Graveyard);
        t.Bob.LifeTotal.Should().Be(19, "Blood Artist saw the Spawn die");
        t.Alice.LifeTotal.Should().Be(21);
    }

    /// <summary>A Treasure sacrificed for mana leaves the battlefield as an
    /// announced move.</summary>
    [Fact]
    public async Task TokenSacrifice_TreasureForMana_IsAnnounced()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Strike It Rich", "Shock"], Battlefield: ["Mountain"]), new Seat());
        var moves = Moves(t);
        t.PreferTargets.Add(t.Bob.Id);
        var strike = t.In(t.Alice, ZoneType.Hand, "Strike It Rich");
        var shock = t.In(t.Alice, ZoneType.Hand, "Shock");
        t.ManaAnswer = _ =>
            t.Alice.Zones.Battlefield.GetCards().FirstOrDefault(c => c.Name == "Treasure") is { } treasure
                ? new ChooseManaCommand(new[] { treasure.InstanceId })
                : null;

        await t.RunAsync(t.InMain(() => LiveTable.Cast(strike), () => LiveTable.Cast(shock)));

        t.Problems.Should().BeEmpty();
        t.Bob.LifeTotal.Should().Be(18, "the Treasure paid for Shock");
        moves.Should().Contain(m => m.Name == "Treasure" && m.From == ZoneType.Battlefield && m.To == ZoneType.Graveyard);
    }

    /// <summary>Library to exile (cascade, CR 702.85): Bloodbraid Elf exiles
    /// the Forest and the Bolt from the top of the library, each an announced
    /// move.</summary>
    [Fact]
    public async Task Cascade_BloodbraidElf_ExilesAreAnnounced()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Bloodbraid Elf"], Battlefield: ["Mountain", "Mountain", "Forest", "Forest"], Library: ["Forest", "Lightning Bolt"]),
            new Seat());
        var moves = Moves(t);
        t.PreferTargets.Add(t.Bob.Id);
        var elf = t.In(t.Alice, ZoneType.Hand, "Bloodbraid Elf");

        await t.RunAsync(t.InMain(() => { OnTop(t, "Lightning Bolt"); OnTop(t, "Forest"); return LiveTable.Cast(elf); }));

        t.Problems.Should().BeEmpty();
        moves.Should().Contain(("Forest", ZoneType.Library, ZoneType.Exile));
        moves.Should().Contain(("Lightning Bolt", ZoneType.Library, ZoneType.Exile));
        t.Bob.LifeTotal.Should().Be(17, "cascade cast the Bolt");
    }
}
