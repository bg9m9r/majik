using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4286 — CR 601.2, 108.4: a spell's untargeted effects (draw, scry,
/// surveil) act for the player who cast it. A spell built from its card
/// definition read the first seat as the caster, so when the second seat cast
/// Preordain the first seat scried and drew. Each test has Bob, the second
/// seat, cast the spell on his turn: Bob draws and is asked to scry or
/// surveil; Alice draws nothing and is asked nothing.
/// </summary>
public sealed class SecondSeatCasterInAGameTests
{
    private sealed record Outcome(int AliceDrew, int BobDrew, List<string> AliceAsked, List<string> BobAsked, ICard Spell, LiveTable Table);

    private static async Task<Outcome> BobCasts(string spell, string[] lands)
    {
        var t = LiveTable.Create(
            new Seat(),
            new Seat(Hand: [spell], Battlefield: lands, Library: ["Memnite", "Ornithopter", "Signal Pest"]));
        var card = t.In(t.Bob, ZoneType.Hand, spell);
        var cast = false;
        int aliceDrew = 0, bobDrew = 0;
        var aliceAsked = new List<string>();
        var bobAsked = new List<string>();
        t.Facade.EventBus.Subscribe<CardDrawnEvent>(e =>
        {
            if (!cast) return;
            if (e.Player.Id == t.Alice.Id) Interlocked.Increment(ref aliceDrew);
            else if (e.Player.Id == t.Bob.Id) Interlocked.Increment(ref bobDrew);
        });
        t.Facade.SubscribePrompts(p =>
        {
            if (!cast || p.ExpectedKinds.Contains(nameof(PassPriorityCommand))
                || p.ExpectedKinds.Contains(nameof(ChooseManaCommand))) return;
            (p.PlayerId == t.Alice.Id ? aliceAsked : bobAsked).Add(string.Join("/", p.ExpectedKinds));
        });

        await t.RunAsync(
            _ => null,
            _ =>
            {
                if (cast || t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
                cast = true;
                return LiveTable.Cast(card);
            },
            maxTurns: 2);

        t.Problems.Should().BeEmpty();
        cast.Should().BeTrue($"Bob cast {spell} on his turn");
        card.Zone.Should().Be(ZoneType.Graveyard, $"{spell} resolved");
        return new Outcome(aliceDrew, bobDrew, aliceAsked, bobAsked, card, t);
    }

    // Opt: "Scry 1. Draw a card."
    [Fact]
    public async Task Opt_CastByTheSecondSeat_ScriesAndDrawsForTheCaster()
    {
        var o = await BobCasts("Opt", ["Island"]);
        o.BobDrew.Should().Be(1, "Opt's caster draws (CR 601.2, 108.4)");
        o.AliceDrew.Should().Be(0);
        o.BobAsked.Should().NotBeEmpty("Bob scries");
        o.AliceAsked.Should().BeEmpty("Alice did not cast Opt");
    }

    // Preordain: "Scry 2, then draw a card." (the card in #4286's evidence)
    [Fact]
    public async Task Preordain_CastByTheSecondSeat_ScriesAndDrawsForTheCaster()
    {
        var o = await BobCasts("Preordain", ["Island"]);
        o.BobDrew.Should().Be(1, "Preordain's caster draws");
        o.AliceDrew.Should().Be(0);
        o.BobAsked.Should().NotBeEmpty("Bob scries 2");
        o.AliceAsked.Should().BeEmpty("Alice did not cast Preordain");
    }

    // Consider: "Surveil 1. Draw a card."
    [Fact]
    public async Task Consider_CastByTheSecondSeat_SurveilsAndDrawsForTheCaster()
    {
        var o = await BobCasts("Consider", ["Island"]);
        o.BobDrew.Should().Be(1, "Consider's caster draws");
        o.AliceDrew.Should().Be(0);
        o.BobAsked.Should().NotBeEmpty("Bob surveils");
        o.AliceAsked.Should().BeEmpty("Alice did not cast Consider");
    }

    // Serum Visions: "Draw a card. Scry 2."
    [Fact]
    public async Task SerumVisions_CastByTheSecondSeat_DrawsAndScriesForTheCaster()
    {
        var o = await BobCasts("Serum Visions", ["Island"]);
        o.BobDrew.Should().Be(1, "Serum Visions' caster draws");
        o.AliceDrew.Should().Be(0);
        o.BobAsked.Should().NotBeEmpty("Bob scries 2");
        o.AliceAsked.Should().BeEmpty("Alice did not cast Serum Visions");
    }
}
