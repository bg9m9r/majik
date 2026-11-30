using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #3708 / #3726 — a spell's mana under its spend context (CR 106.4), in real
/// games through <see cref="GameFacade"/>. Ancient Ziggurat's mana and Cavern of
/// Souls' coloured mana pay only creature spells; Cavern's "{T}: Add {C}" pays
/// anything. The offer, auto-pay and a payment naming its sources all choose,
/// per source, an ability whose mana this spell may spend, whatever order the
/// sources are in.
/// </summary>
public sealed class SpellManaSpendInAGameTests
{
    public static TheoryData<string, string[], bool> Payable()
    {
        var rows = new (string Spell, string[] Lands)[]
        {
            ("Lightning Bolt", new[] { "Cavern of Souls", "Mountain" }),
            ("Shock", new[] { "Ancient Ziggurat", "Mountain" }),
            ("Opt", new[] { "Cavern of Souls", "Island" }),
            ("Mind Stone", new[] { "Cavern of Souls", "Wastes", "Wastes" }),
            ("Talisman of Impulse", new[] { "Cavern of Souls", "Wastes", "Wastes" }),
            ("Mind Stone", new[] { "Cavern of Souls", "Wastes" }), // Cavern's {C} pays a generic pip
        };
        var data = new TheoryData<string, string[], bool>();
        foreach (var (spell, lands) in rows)
        {
            foreach (var order in new[] { lands, lands.Reverse().ToArray() })
            {
                data.Add(spell, order, false);
                data.Add(spell, order, true);
            }
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Payable))]
    public async Task ANoncreatureSpellIsPaidWithTheManaItMaySpend(string spell, string[] lands, bool nameTheSources)
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { spell }, Battlefield: lands, Library: new[] { "Island", "Island", "Island" }),
            new Seat());
        var card = t.In(t.Alice, ZoneType.Hand, spell);
        // Named: the sources the prompt lists (#3916). The Ziggurat makes no mana
        // for a noncreature spell, and Cavern of Souls' {C} pays no part of a
        // one-coloured cost, so neither is listed.
        if (nameTheSources) t.ManaAnswer = p => new ChooseManaCommand(p.ManaPayment!.PayableSources!.Select(s => s.PermanentId).ToList());
        t.PreferTargets.Add(t.Bob.Id);
        bool? offered = null;
        bool? autoPayShown = null;
        var sent = false;

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0 || sent) return null;
            sent = true;
            offered = p.LegalActions?.CastableCardIds.Contains(card.InstanceId);
            return new CastSpellCommand(card.InstanceId, Array.Empty<Guid>(), null, null);
        });
        autoPayShown = t.Prompts.FirstOrDefault(p => p.ManaPayment is not null)?.ManaPayment?.AutoPayAvailable;

        offered.Should().BeTrue();
        autoPayShown.Should().NotBe(false, "the prompt says auto-pay works");
        card.Zone.Should().NotBe(ZoneType.Hand, $"{spell} was cast: {string.Join("; ", t.Problems)}");
        t.Problems.Should().BeEmpty();
    }

    [Theory]
    [InlineData("Shock", "Ancient Ziggurat")]
    [InlineData("Opt", "Cavern of Souls")]
    public async Task ANoncreatureSpellIsNotOffered_OnRestrictedColouredManaAlone(string spell, string land)
    {
        // #3726 — the Ziggurat makes no mana Shock may spend; the Cavern makes
        // only {C} for Opt, which needs {U}. Neither is offered, and a cast sent
        // anyway taps nothing.
        var t = LiveTable.Create(
            new Seat(Hand: new[] { spell }, Battlefield: new[] { land }, Library: new[] { "Island", "Island" }),
            new Seat());
        var card = t.In(t.Alice, ZoneType.Hand, spell);
        var source = (Permanent)t.In(t.Alice, ZoneType.Battlefield, land);
        t.PreferTargets.Add(t.Bob.Id);
        bool? offered = null;
        var sent = false;

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0 || sent) return null;
            sent = true;
            offered = p.LegalActions?.CastableCardIds.Contains(card.InstanceId);
            return new CastSpellCommand(card.InstanceId, Array.Empty<Guid>(), null, null);
        });

        offered.Should().BeFalse();
        t.Problems.Should().NotContain(s => s.Contains("did not finish"));
        card.Zone.Should().Be(ZoneType.Hand);
        source.IsTapped.Should().BeFalse();
    }

    [Fact]
    public async Task NamingASourceWhoseManaTheSpellMayNotSpend_IsRefusedWithAReason()
    {
        // Shock with Ancient Ziggurat and a Mountain named: the Ziggurat makes no
        // mana Shock may spend, so the answer is refused and the prompt stays
        // open (CR 601.2g, 106.4); the table then answers auto-pay, which taps
        // only the Mountain.
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Shock" }, Battlefield: new[] { "Ancient Ziggurat", "Mountain" }),
            new Seat());
        var shock = t.In(t.Alice, ZoneType.Hand, "Shock");
        var ziggurat = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Ancient Ziggurat");
        var mountain = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Mountain");
        var asked = 0;
        t.ManaAnswer = _ => asked++ == 0 ? new ChooseManaCommand(new[] { ziggurat.InstanceId, mountain.InstanceId }) : null;
        t.PreferTargets.Add(t.Bob.Id);
        var sent = false;

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0 || sent) return null;
            sent = true;
            return new CastSpellCommand(shock.InstanceId, Array.Empty<Guid>(), null, null);
        });

        t.Problems.Should().ContainSingle(s => s.StartsWith("ChooseManaCommand rejected") && s.Contains("Ancient Ziggurat's mana can be spent only on a creature spell, not on this"));
        ziggurat.IsTapped.Should().BeFalse();
        mountain.IsTapped.Should().BeTrue();
        t.Bob.LifeTotal.Should().Be(18);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StonySilence_AndASpendRestriction_TogetherLeaveNoSourceForBolt(bool silenced)
    {
        // Talisman of Impulse's {R} would pay Bolt, but Stony Silence stops an
        // artifact's mana ability (CR 605.1a, 602.5c); Ancient Ziggurat's mana
        // pays only creature spells (CR 106.4). Together: Bolt is not offered.
        var t = LiveTable.Create(
            new Seat(Hand: silenced ? new[] { "Lightning Bolt", "Stony Silence" } : new[] { "Lightning Bolt" },
                Battlefield: new[] { "Plains", "Plains", "Talisman of Impulse", "Ancient Ziggurat" },
                Library: new[] { "Island", "Island" }),
            new Seat());
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var silence = silenced ? t.In(t.Alice, ZoneType.Hand, "Stony Silence") : null;
        var talisman = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Talisman of Impulse");
        var ziggurat = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Ancient Ziggurat");
        t.PreferTargets.Add(t.Bob.Id);
        bool? offered = null;
        var sent = false;

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0 || sent) return null;
            if (CastStonySilence(t, silence) is { } first) return first;
            sent = true;
            offered = p.LegalActions?.CastableCardIds.Contains(bolt.InstanceId);
            return new CastSpellCommand(bolt.InstanceId, Array.Empty<Guid>(), null, null);
        });

        t.Problems.Should().NotContain(s => s.Contains("did not finish"));
        if (silenced) silence!.Zone.Should().Be(ZoneType.Battlefield);
        ziggurat.IsTapped.Should().BeFalse("the Ziggurat's mana cannot be spent on Bolt");
        if (silenced)
        {
            offered.Should().BeFalse();
            bolt.Zone.Should().Be(ZoneType.Hand);
            talisman.IsTapped.Should().BeFalse("a silenced Talisman is neither offered nor auto-paid with");
        }
        else
        {
            offered.Should().BeTrue("the Talisman's {R} pays Bolt");
            t.Bob.LifeTotal.Should().Be(17);
        }
    }

    [Fact]
    public async Task NamingASilencedArtifact_IsRefusedWithAReason_AndAutoPayUsesTheMountain()
    {
        // #3792 — a named source whose mana ability cannot be activated (Stony
        // Silence, CR 602.5c) cannot pay: the answer is refused and the prompt
        // stays open instead of the cast being reversed.
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Lightning Bolt", "Stony Silence" }, Battlefield: new[] { "Plains", "Plains", "Talisman of Impulse", "Mountain" }),
            new Seat());
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var silence = t.In(t.Alice, ZoneType.Hand, "Stony Silence");
        var talisman = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Talisman of Impulse");
        var mountain = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Mountain");
        var asked = 0;
        t.ManaAnswer = _ => asked++ == 0 ? new ChooseManaCommand(new[] { talisman.InstanceId }) : null;
        t.PreferTargets.Add(t.Bob.Id);
        var sent = false;

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0 || sent) return null;
            if (CastStonySilence(t, silence) is { } first) return first;
            sent = true;
            return new CastSpellCommand(bolt.InstanceId, Array.Empty<Guid>(), null, null);
        });

        silence.Zone.Should().Be(ZoneType.Battlefield);
        t.Problems.Should().ContainSingle(s => s.StartsWith("ChooseManaCommand rejected") && s.Contains("Talisman of Impulse's mana ability cannot be activated now"));
        talisman.IsTapped.Should().BeFalse();
        mountain.IsTapped.Should().BeTrue();
        t.Bob.LifeTotal.Should().Be(17);
    }

    /// <summary>Casts Stony Silence first, from mana floated off the two
    /// Plains (so no other source is tapped for it); null once it is cast.</summary>
    private static GameCommand? CastStonySilence(LiveTable t, ICard? silence)
    {
        if (silence is null || silence.Zone != ZoneType.Hand) return null;
        if (t.Alice.Zones.Battlefield.GetCards().FirstOrDefault(c => c.Name == "Plains" && !((Permanent)c).IsTapped) is { } plains)
            return new ActivateManaAbilityCommand(plains.InstanceId, "W");
        return LiveTable.Cast(silence);
    }
}