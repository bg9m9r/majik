using System.Text.Json;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4391 — a "look at" tells the looking player what they saw and no one else
/// (CR 401.7; a reveal, CR 701.20, is public). Real games: the effect publishes
/// a <see cref="CardRevealedEvent"/> whose viewers are the looker alone, and the
/// event a client receives is masked for the other seat.
/// </summary>
public sealed class LookAtInAGameTests
{
    private static bool HiddenFor(CardRevealedEvent e, Majik.Core.Players.Player viewer)
    {
        var json = EventPayloadBuilder.Build(e, viewer, null);
        return json.TryGetProperty("hidden", out var h) && h.ValueKind == JsonValueKind.True
            || json.TryGetProperty("Hidden", out var h2) && h2.ValueKind == JsonValueKind.True;
    }

    [Fact]
    public async Task MishrasBauble_ShowsTheTopCardToItsControllerOnly()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Mishra's Bauble"]), new Seat());
        var bauble = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Mishra's Bauble");
        var seen = new List<CardRevealedEvent>();
        t.Facade.EventBus.Subscribe<CardRevealedEvent>(e => { lock (seen) seen.Add(e); });
        ICard? top = null;
        var step = 0;
        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0 || step > 0) return null;
            step++;
            top = t.Alice.Zones.Library.GetCards().First();
            return new ActivateAbilityCommand(bauble.InstanceId, bauble.Abilities.OfType<ActivatedAbility>().First().Id);
        }, maxTurns: 1);

        t.Problems.Should().BeEmpty();
        var looks = seen.Where(e => e.Reason == "Mishra's Bauble").ToList();
        looks.Should().ContainSingle("one look at the top card");
        var look = looks[0];
        look.Card.Should().BeSameAs(top);
        look.From.Should().Be(ZoneType.Library);
        look.Viewers.Should().NotBeNull().And.ContainSingle().Which.Should().BeSameAs(t.Alice);
        HiddenFor(look, t.Bob).Should().BeTrue("Bob is not told Alice's top card");
        HiddenFor(look, t.Alice).Should().BeFalse("Alice sees what she looked at");
    }

    [Fact]
    public async Task MishrasBauble_WithAnEmptyLibrary_PublishesNothing()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Mishra's Bauble"], Wastes: 0), new Seat());
        var bauble = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Mishra's Bauble");
        var seen = new List<CardRevealedEvent>();
        t.Facade.EventBus.Subscribe<CardRevealedEvent>(e => { lock (seen) seen.Add(e); });
        var step = 0;
        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0 || step > 0) return null;
            step++;
            foreach (var c in t.Alice.Zones.Library.GetCards().ToList()) t.Alice.Zones.Library.RemoveCard(c);
            return new ActivateAbilityCommand(bauble.InstanceId, bauble.Abilities.OfType<ActivatedAbility>().First().Id);
        }, maxTurns: 1);

        seen.Where(e => e.Reason == "Mishra's Bauble").Should().BeEmpty("there was no card to look at");
    }

    [Fact]
    public async Task Peek_ShowsTheTargetsHandToTheCasterOnly()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Peek"], Battlefield: ["Island"]),
            new Seat(Hand: ["Grizzly Bears"]));
        var peek = t.In(t.Alice, ZoneType.Hand, "Peek");
        t.PreferTargets.Add(t.Bob.Id);
        var seen = new List<CardRevealedEvent>();
        t.Facade.EventBus.Subscribe<CardRevealedEvent>(e => { lock (seen) seen.Add(e); });
        var step = 0;
        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0 || step > 0) return null;
            step++;
            return LiveTable.Cast(peek);
        }, maxTurns: 1);

        t.Problems.Should().BeEmpty();
        var looks = seen.Where(e => e.Reason == "Peek").ToList();
        looks.Should().Contain(e => e.Card.Name == "Grizzly Bears", "Bob's hand holds it");
        looks.Should().OnlyContain(e => e.From == ZoneType.Hand && ReferenceEquals(e.Player, t.Bob));
        looks.Should().OnlyContain(e => e.Viewers != null && e.Viewers.Count == 1 && ReferenceEquals(e.Viewers[0], t.Alice));
    }

    [Fact]
    public void ALookAtAnOpponentsLibraryCard_IsHiddenFromThatLibrarysOwner()
    {
        var t = LiveTable.Create(new Seat(), new Seat());
        var top = t.Bob.Zones.Library.GetCards().First();
        var look = new CardRevealedEvent(top, t.Bob, ZoneType.Library, "test", new[] { t.Alice });

        HiddenFor(look, t.Alice).Should().BeFalse();
        HiddenFor(look, t.Bob).Should().BeTrue("Bob does not know his own top card (CR 401.7)");
    }
}
