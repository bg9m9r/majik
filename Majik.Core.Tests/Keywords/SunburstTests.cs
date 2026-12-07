using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;
using Creature = Majik.Core.Cards.Creature;
using Majik.TestSupport;

namespace Majik.Core.Tests.Keywords;

/// <summary>
/// Tests for CR 702.44 — Sunburst, implemented via
/// <see cref="SunburstFactory"/>.
///
/// Covers:
///   - Keyword marker attached with the literal "Sunburst" string.
///   - #4050: the counters are an enters replacement (CR 122.6, 614.1c), not an
///     enters trigger — no triggered ability is attached.
///   - +1/+1 counters for a permanent entering as a creature, charge counters
///     otherwise (CR 702.44a).
///   - Count = distinct colours in <see cref="Card.PendingCastColors"/>; zero /
///     null colours, or an entry not from the stack, give none (CR 702.44b).
/// </summary>
public class SunburstTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;

    private static Creature MakeSunburstCreature(string name, Player owner)
    {
        var c = new Creature(name, "{4}", 1, 1);
        c.AddCardType(CardType.Artifact);
        c.SetOwner(owner);
        c.SetController(owner);
        return c;
    }

    private static Artifact MakeSunburstArtifact(string name, Player owner)
    {
        var a = new Artifact(name, "{4}");
        a.SetOwner(owner);
        a.SetController(owner);
        return a;
    }

    /// <summary>The intent the zone service builds for the card's entry, after
    /// the Sunburst replacement.</summary>
    private static ZoneMoveIntent Enter(Permanent p, ZoneType from = ZoneType.Stack)
    {
        var replacement = SunburstFactory.Build(p);
        var intent = new ZoneMoveIntent(p, from, ZoneType.Battlefield);
        replacement.Applies(intent, Array.Empty<object>()).Should().BeTrue();
        return replacement.Replace(intent, Array.Empty<object>())!;
    }

    private static int Charge(ZoneMoveIntent i) =>
        i.CountersOnEnter.TryGetValue(CounterType.Charge, out var n) ? n : 0;

    [Fact]
    public void Build_AttachesKeywordMarker_AndNoTrigger()
    {
        var oracle = MakeSunburstCreature("Test Sunburst Creature", _alice);
        SunburstFactory.Build(oracle);

        var marker = oracle.Abilities.OfType<KeywordAbility>().SingleOrDefault();
        marker.Should().NotBeNull("Sunburst ships a KeywordAbility marker");
        marker!.Keyword.Should().Be("Sunburst");
        oracle.Abilities.OfType<TriggeredAbility>().Should().BeEmpty(
            "#4050: the counters are a replacement, never an enters trigger (CR 614.1c)");
    }

    [Fact]
    public void Creature_CastWithZeroColors_EntersWithZeroCounters()
    {
        var c = MakeSunburstCreature("Sunburst Creature", _alice);
        c.SetPendingCastColors(Array.Empty<ManaColor>());

        var i = Enter(c);

        i.PlusOneCountersOnEnter.Should().Be(0, "CR 702.44b — zero colored mana spent → zero Sunburst counters");
        Charge(i).Should().Be(0);
    }

    [Fact]
    public void Creature_CastWithThreeColors_EntersWithThreePlusOnePlusOneCounters()
    {
        var c = MakeSunburstCreature("Sunburst Creature", _alice);
        c.SetPendingCastColors(new[] { ManaColor.White, ManaColor.Blue, ManaColor.Red });

        var i = Enter(c);

        i.PlusOneCountersOnEnter.Should().Be(3, "CR 702.44a — creature branch lands +1/+1 counters");
        Charge(i).Should().Be(0);
    }

    [Fact]
    public void Creature_CastWithFiveColors_EntersWithFivePlusOnePlusOneCounters()
    {
        var c = MakeSunburstCreature("Sunburst Creature", _alice);
        c.SetPendingCastColors(new[]
        {
            ManaColor.White, ManaColor.Blue, ManaColor.Black,
            ManaColor.Red, ManaColor.Green,
        });

        Enter(c).PlusOneCountersOnEnter.Should().Be(5);
    }

    [Fact]
    public void Creature_NullPendingCastColors_EntersWithZeroCounters()
    {
        var c = MakeSunburstCreature("Sunburst Creature", _alice);

        var i = Enter(c);

        i.PlusOneCountersOnEnter.Should().Be(0, "no cast stamp → no colours spent (CR 702.44b)");
        Charge(i).Should().Be(0);
    }

    [Fact]
    public void Creature_NotEnteringFromTheStack_EntersWithZeroCounters()
    {
        var c = MakeSunburstCreature("Sunburst Creature", _alice);
        c.SetPendingCastColors(new[] { ManaColor.White, ManaColor.Blue });

        Enter(c, from: ZoneType.Graveyard).PlusOneCountersOnEnter.Should().Be(0,
            "CR 702.44b — only a spell cast and resolving counts colours spent to cast it");
    }

    [Fact]
    public void NonCreatureArtifact_CastWithTwoColors_EntersWithTwoChargeCounters()
    {
        var a = MakeSunburstArtifact("Sunburst Artifact", _alice);
        a.SetPendingCastColors(new[] { ManaColor.Green, ManaColor.White });

        var i = Enter(a);

        Charge(i).Should().Be(2, "CR 702.44a — non-creature branch lands charge counters");
        i.PlusOneCountersOnEnter.Should().Be(0);
    }

    [Fact]
    public void NonCreatureArtifact_CastWithZeroColors_EntersWithZeroCharge()
    {
        var a = MakeSunburstArtifact("Sunburst Artifact", _alice);
        a.SetPendingCastColors(Array.Empty<ManaColor>());

        Charge(Enter(a)).Should().Be(0, "no colored mana spent → no charge counters per CR 702.44b");
    }
}
