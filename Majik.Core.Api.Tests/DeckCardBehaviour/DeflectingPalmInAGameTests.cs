using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3991 — Deflecting Palm's return damage is dealt by Deflecting Palm (CR
/// 609.7): "... Deflecting Palm deals that much damage to that source's
/// controller." In Bob's turn he casts Lightning Bolt at Alice; she answers
/// with Deflecting Palm. The Bolt's 3 damage to her is prevented, and Bob is
/// dealt 3 by the Palm: one damage event, whose source is the Palm card.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class DeflectingPalmInAGameTests
{
    [Fact]
    public async Task ThePrevention_AndTheReturnDamage_FromThePalm()
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Deflecting Palm" }, Battlefield: new[] { "Mountain", "Plains" }),
            new Seat(Hand: new[] { "Lightning Bolt" }, Battlefield: new[] { "Mountain" }));
        var palm = t.In(t.Alice, ZoneType.Hand, "Deflecting Palm");
        var bolt = t.In(t.Bob, ZoneType.Hand, "Lightning Bolt");
        t.PreferTargets.Add(t.Alice.Id);
        var events = new List<DamageDealtEvent>();
        t.Facade.EventBus.Subscribe<DamageDealtEvent>(e => { lock (events) events.Add(e); });

        GameCommand? Bob(PromptDto p) =>
            bolt.Zone == ZoneType.Hand && !t.AliceTurn && t.IsMain && t.StackCount == 0 ? LiveTable.Cast(bolt) : null;
        GameCommand? Alice(PromptDto p) =>
            palm.Zone == ZoneType.Hand && !t.AliceTurn && t.StackCount == 1 ? LiveTable.Cast(palm) : null;

        await t.RunAsync(Alice, Bob, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        palm.Zone.Should().Be(ZoneType.Graveyard, "Alice cast Deflecting Palm in response");
        bolt.Zone.Should().Be(ZoneType.Graveyard);
        t.Alice.LifeTotal.Should().Be(20, "the Bolt's damage to Alice is prevented");
        t.Bob.LifeTotal.Should().Be(17, "Deflecting Palm deals that much damage to the Bolt's controller");
        List<DamageDealtEvent> seen;
        lock (events) seen = events.ToList();
        var toBob = seen.Where(e => ReferenceEquals(e.TargetPlayer, t.Bob)).Should().ContainSingle("one damage event for the Palm's damage").Subject;
        toBob.SourceCard.Should().BeSameAs(palm, "Deflecting Palm deals the damage, not its caster (CR 609.7)");
        toBob.Amount.Should().Be(3);
        seen.Where(e => ReferenceEquals(e.TargetPlayer, t.Alice)).Should().BeEmpty("the Bolt's damage was prevented");
    }
}
