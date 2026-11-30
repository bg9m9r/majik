using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4120 — "exile … until this leaves the battlefield" in one ability, in real
/// games. The exile happens only while the source is the object its ability
/// triggered for (CR 610.3c, 400.7: a source flickered in response is a new
/// object, so the old ability exiles nothing); the card returns at once when
/// the source leaves (CR 610.3). The two-ability form (Oblivion Ring,
/// Tidehollow Sculler) is a different rule: its exile is for good when the
/// source has already left. (Source destroyed in response, one-ability form:
/// <see cref="AbilityResolvesWithoutItsSourceInAGameTests"/>.)
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class ExileUntilSourceLeavesInAGameTests
{
    private static readonly string[] Lands =
    [
        "Plains", "Plains", "Plains", "Plains", "Island", "Island", "Island", "Island",
        "Swamp", "Swamp", "Swamp", "Swamp", "Mountain", "Mountain", "Mountain", "Mountain",
        "Forest", "Forest", "Forest", "Forest",
    ];

    private static bool TopIsAbilityOf(LiveTable t, ICard source) =>
        t.Facade.LiveStack.Top is ITriggeredAbility { Source: var s } && ReferenceEquals(s, source);

    [Fact]
    public async Task BanishingLight_LeavingLater_ReturnsTheCardAtOnce_UnderItsOwnersControl()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Banishing Light"], Battlefield: Lands),
            new Seat(Hand: ["Disenchant"], Battlefield: [.. Lands, "Grizzly Bears"]));
        var light = t.In(t.Alice, ZoneType.Hand, "Banishing Light");
        var cast = false;
        var answered = false;
        int? promptsWhenItLeft = null, promptsWhenTheyReturned = null;

        GameCommand? Alice(PromptDto p)
        {
            if (cast || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            cast = true;
            return LiveTable.Cast(light);
        }
        GameCommand? Bob(PromptDto p)
        {
            // Once the Bears are exiled and the stack is empty, destroy the Light.
            if (answered || t.StackCount > 0 || light.Zone != ZoneType.Battlefield) return null;
            if (!t.Bob.Zones.Exile.GetCards().Any(c => c.Name == "Grizzly Bears")) return null;
            answered = true;
            t.PreferTargets.Clear();
            t.PreferTargets.Add(light.InstanceId);
            return LiveTable.Cast(t.In(t.Bob, ZoneType.Hand, "Disenchant"));
        }
        t.Facade.EventBus.Subscribe<Majik.Core.Events.CardMovedEvent>(e =>
        {
            lock (t.Prompts)
            {
                if (ReferenceEquals(e.Card, light) && e.FromZone == ZoneType.Battlefield) promptsWhenItLeft = t.Prompts.Count;
                if (e.Card.Name == "Grizzly Bears" && e.FromZone == ZoneType.Exile) promptsWhenTheyReturned = t.Prompts.Count;
            }
        });

        await t.RunAsync(Alice, Bob);

        t.Problems.Should().BeEmpty();
        answered.Should().BeTrue("the Bears were exiled while the Light stayed");
        t.Alice.Zones.Graveyard.GetCards().Should().Contain(light);
        t.Bob.Zones.Exile.GetCards().Should().BeEmpty();
        var bears = t.Bob.Zones.Battlefield.GetCards().Single(c => c.Name == "Grizzly Bears");
        ((Permanent)bears).Controller.Should().BeSameAs(t.Bob);
        promptsWhenItLeft.Should().NotBeNull();
        promptsWhenTheyReturned.Should().Be(promptsWhenItLeft,
            "the return happens at once, not as a triggered ability no one gets priority over (CR 610.3)");
    }

    /// <summary>CR 400.7 — Alice flickers Brain Maggot with Ephemerate while its
    /// enters ability waits. The old ability's source is gone (the Maggot that
    /// came back is a new object), so it exiles nothing; the new Maggot's own
    /// ability takes one card. Bob ends with one card exiled, not two.</summary>
    [Fact]
    public async Task BrainMaggot_FlickeredInResponse_ItsOldAbilityExilesNothing()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Brain Maggot", "Ephemerate"], Battlefield: Lands),
            new Seat(Hand: ["Grizzly Bears", "Shock"], Battlefield: Lands));
        var maggot = t.In(t.Alice, ZoneType.Hand, "Brain Maggot");
        var ephemerate = t.In(t.Alice, ZoneType.Hand, "Ephemerate");
        var cast = false;
        var flickered = false;

        GameCommand? Alice(PromptDto p)
        {
            if (!cast)
            {
                if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
                cast = true;
                return LiveTable.Cast(maggot);
            }
            if (flickered || maggot.Zone != ZoneType.Battlefield || !TopIsAbilityOf(t, maggot)) return null;
            flickered = true;
            t.PreferTargets.Clear();
            t.PreferTargets.Add(maggot.InstanceId);
            return LiveTable.Cast(ephemerate);
        }

        await t.RunAsync(Alice);

        t.Problems.Should().BeEmpty();
        flickered.Should().BeTrue();
        maggot.Zone.Should().Be(ZoneType.Battlefield, "Ephemerate returned it");
        t.Bob.Zones.Exile.GetCards().Should().ContainSingle(
            "only the returned Maggot's ability exiles; the first one's source left (CR 610.3c, 400.7)");
        t.Bob.Zones.Hand.GetCards().Should().ContainSingle();
    }

    /// <summary>The two-ability form exiles for good when its source has left
    /// before the enters ability resolves: the leaves ability has already
    /// resolved with nothing to return.</summary>
    [Theory]
    [InlineData("Oblivion Ring", "Disenchant", null)]
    [InlineData("Tidehollow Sculler", "Lightning Bolt", "Grizzly Bears")]
    public async Task TheTwoAbilityForm_StillExilesForGood_WhenItsSourceLeftInResponse(string name, string response, string? held)
    {
        var t = LiveTable.Create(
            new Seat(Hand: [name], Battlefield: Lands),
            new Seat(Hand: [response, .. held is null ? [] : new[] { held }], Battlefield: [.. Lands, "Grizzly Bears"]));
        var card = t.In(t.Alice, ZoneType.Hand, name);
        var cast = false;
        var responded = false;

        GameCommand? Alice(PromptDto p)
        {
            if (cast || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            cast = true;
            return LiveTable.Cast(card);
        }
        GameCommand? Bob(PromptDto p)
        {
            if (responded || card.Zone != ZoneType.Battlefield || !TopIsAbilityOf(t, card)) return null;
            responded = true;
            t.PreferTargets.Clear();
            t.PreferTargets.Add(card.InstanceId);
            return LiveTable.Cast(t.In(t.Bob, ZoneType.Hand, response));
        }

        await t.RunAsync(Alice, Bob);

        t.Problems.Should().BeEmpty();
        responded.Should().BeTrue();
        t.Alice.Zones.Graveyard.GetCards().Should().Contain(card);
        t.Bob.Zones.Exile.GetCards().Select(c => c.Name).Should().ContainSingle()
            .Which.Should().Be("Grizzly Bears", "the enters ability exiles for good (two abilities, not CR 610.3c)");
    }
}
