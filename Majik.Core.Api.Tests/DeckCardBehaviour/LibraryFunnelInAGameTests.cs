using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3933 — a card a card definition puts into a library by adding it directly
/// is moved by the zone service: replacements consulted (CR 614), one zone
/// change, announced once, at the position asked for; and a token comes from
/// no zone, not from a library (CR 111.1-2, 111.6). Real games, deck-built
/// cards, spells cast. (Endurance with Dredger's Insight is
/// <c>IndependentReprove/YawgmothDeckReproveTests</c>.)
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class LibraryFunnelInAGameTests
{
    private static List<CardMovedEvent> Moves(LiveTable t)
    {
        var moves = new List<CardMovedEvent>();
        t.Facade.EventBus.Subscribe<CardMovedEvent>(e => { lock (moves) moves.Add(e); });
        return moves;
    }

    [Fact]
    public async Task AetherGust_OnGoblinGuide_ItsOwnerPutsItIntoTheirLibrary_AnnouncedOnce_OnTopOrBottom()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Aether Gust"], Battlefield: ["Island", "Island"]),
            new Seat(Battlefield: ["Goblin Guide"]));
        var gust = t.In(t.Alice, ZoneType.Hand, "Aether Gust");
        var guide = t.In(t.Bob, ZoneType.Battlefield, "Goblin Guide");
        t.PreferTargets.Add(guide.InstanceId);
        var moves = Moves(t);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(gust)));

        t.Problems.Should().BeEmpty();
        guide.Zone.Should().Be(ZoneType.Library);
        lock (moves)
        {
            moves.Where(m => ReferenceEquals(m.Card, guide)).Should().ContainSingle()
                .Which.Should().Match<CardMovedEvent>(m => m.FromZone == ZoneType.Battlefield && m.ToZone == ZoneType.Library);
        }
        var library = t.Bob.Zones.Library.GetCards().ToList();
        (ReferenceEquals(library[0], guide) || ReferenceEquals(library[^1], guide)).Should().BeTrue(
            "its owner puts it on the top or the bottom, where the effect asked (CR 401.7: index 0 is the top)");
    }

    [Fact]
    public async Task GrafdiggersCage_DoesNotStopCreatureTokens_RaiseTheAlarmMakesTwo()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Raise the Alarm"], Battlefield: ["Plains", "Plains", "Grafdigger's Cage"]), new Seat());
        var alarm = t.In(t.Alice, ZoneType.Hand, "Raise the Alarm");
        var moves = Moves(t);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(alarm)));

        t.Problems.Should().BeEmpty();
        var soldiers = t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Where(p => p.IsToken).ToList();
        soldiers.Should().HaveCount(2, "CR 111.6: a token is not a card, and it does not come from a library");
        lock (moves)
        {
            moves.Where(m => soldiers.Contains(m.Card)).Should().HaveCount(2)
                .And.OnlyContain(m => m.FromZone == ZoneType.None && m.ToZone == ZoneType.Battlefield);
        }
        t.Alice.Zones.Library.GetCards().OfType<Permanent>().Should().NotContain(p => p.IsToken);
    }
}
