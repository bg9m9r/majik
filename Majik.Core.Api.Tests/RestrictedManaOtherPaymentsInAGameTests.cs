using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4600 — the payments that are not a cast go through the same
/// <see cref="Majik.Core.Payments.Payment"/> as a cast: an attack tax (CR
/// 508.1g to 508.1j), ward (CR 702.21a), a "pay or else" on resolution and an
/// activation cost (CR 602.2b). Ancient Ziggurat's mana may be spent only on a
/// creature spell (CR 106.6), so it pays none of them.
/// </summary>
public sealed class RestrictedManaOtherPaymentsInAGameTests
{
    private static (LiveTable Table, Permanent Ziggurat) WithZiggurat(Seat alice, Seat bob)
    {
        var t = LiveTable.Create(alice, bob);
        var ziggurat = AncientZigguratFactory.Create(t.Alice);
        t.PlaceBuilt(t.Alice, ziggurat);
        return (t, ziggurat);
    }

    private static List<PromptDto> Questions(LiveTable t) =>
        t.Prompts.Where(p => p.YesNoView is not null).ToList();

    private static int TappedLands(LiveTable t) =>
        t.Alice.Zones.Battlefield.GetCards().OfType<Land>().Count(l => l.IsTapped);

    [Fact]
    public async Task AnAttack_IsRefusedWhenOnlyRestrictedManaWouldCompleteItsTax()
    {
        var (t, ziggurat) = WithZiggurat(
            new Seat(Battlefield: ["Grizzly Bears", "Wastes"]),
            new Seat(Battlefield: ["Propaganda"]));
        t.Attack.Add(t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears").InstanceId);

        await t.RunAsync(_ => null);

        t.Problems.Should().ContainSingle("the attack cannot be paid for, so the declaration is refused (CR 508.1h)")
            .Which.Should().StartWith("DeclareAttackersCommand rejected").And.Contain("can't pay {2}");
        Questions(t).Should().BeEmpty("one Wastes cannot pay {2}, and the Ziggurat's mana cannot pay a tax");
        t.Bob.LifeTotal.Should().Be(20);
        ziggurat.IsTapped.Should().BeFalse();
        TappedLands(t).Should().Be(0, "nothing is tapped for a payment that cannot be made (CR 118.3)");
    }

    [Fact]
    public async Task AnAttackTax_RefusesTheRestrictedSource_AndIsPaidWithTheOthers()
    {
        var (t, ziggurat) = WithZiggurat(
            new Seat(Battlefield: ["Grizzly Bears", "Wastes", "Wastes"]),
            new Seat(Battlefield: ["Propaganda"]));
        t.Attack.Add(t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears").InstanceId);
        var asked = 0;
        t.ManaAnswer = _ => asked++ == 0 ? new ChooseManaCommand(new[] { ziggurat.InstanceId }) : null;

        await t.RunAsync(_ => null);

        t.Problems.Should().ContainSingle("the answer naming the Ziggurat is refused and the prompt stays open (CR 106.6)")
            .Which.Should().StartWith("ChooseManaCommand rejected");
        Questions(t).Should().ContainSingle().Which.YesNoView!.Question.Should().Contain("{2}");
        t.Bob.LifeTotal.Should().Be(18, "the tax was paid, so Grizzly Bears attacked (CR 508.1j)");
        ziggurat.IsTapped.Should().BeFalse();
        TappedLands(t).Should().Be(2, "the two Wastes paid (CR 508.1i)");
    }

    private static async Task<(LiveTable Table, Permanent Ziggurat)> ShockAWardedCreature(params string[] lands)
    {
        var (t, ziggurat) = WithZiggurat(
            new Seat(Hand: ["Shock"], Battlefield: lands),
            new Seat(Battlefield: ["Patchwork Automaton"]));
        t.PreferTargets.Add(t.In(t.Bob, ZoneType.Battlefield, "Patchwork Automaton").InstanceId);
        await t.RunAsync(t.InMain(() => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Shock"))));
        t.Problems.Should().BeEmpty();
        return (t, ziggurat);
    }

    [Fact]
    public async Task Ward_CannotBePaidWithRestrictedMana()
    {
        var (t, ziggurat) = await ShockAWardedCreature("Mountain", "Wastes");

        Questions(t).Should().BeEmpty("ward {2} has one Wastes and a Ziggurat that cannot pay it (CR 106.6, 118.3)");
        t.Bob.Zones.Battlefield.GetCards().Should().Contain(c => c.Name == "Patchwork Automaton", "Shock was countered");
        ziggurat.IsTapped.Should().BeFalse();
        TappedLands(t).Should().Be(1, "only the Mountain, for Shock");
    }

    [Fact]
    public async Task Ward_IsPaidWithTheUnrestrictedSources()
    {
        var (t, ziggurat) = await ShockAWardedCreature("Mountain", "Wastes", "Wastes");

        Questions(t).Should().ContainSingle().Which.YesNoView!.Question.Should().Contain("{2}");
        t.Bob.Zones.Graveyard.GetCards().Should().Contain(c => c.Name == "Patchwork Automaton", "ward was paid (CR 702.21a)");
        ziggurat.IsTapped.Should().BeFalse();
        TappedLands(t).Should().Be(3);
    }

    private static async Task<(LiveTable Table, Permanent Ziggurat)> ShockIntoManaLeak(params string[] lands)
    {
        var (t, ziggurat) = WithZiggurat(
            new Seat(Hand: ["Shock"], Battlefield: lands),
            new Seat(Hand: ["Mana Leak"], Battlefield: ["Island", "Island"]));
        t.PreferTargets.Add(t.Bob.Id);
        var cast = false;
        var countered = false;
        await t.RunAsync(
            alice: _ =>
            {
                if (cast || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
                cast = true;
                return LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Shock"));
            },
            bob: _ =>
            {
                if (countered || !t.AliceTurn || t.StackCount != 1) return null;
                countered = true;
                t.PreferTargets.Clear();
                if (t.Facade.LiveStack.TopEntryId is { } top) t.PreferTargets.Add(top);
                return LiveTable.Cast(t.In(t.Bob, ZoneType.Hand, "Mana Leak"));
            });
        t.Problems.Should().BeEmpty();
        countered.Should().BeTrue();
        return (t, ziggurat);
    }

    [Fact]
    public async Task PayOrElseOnResolution_CannotBePaidWithRestrictedMana()
    {
        var (t, ziggurat) = await ShockIntoManaLeak("Mountain", "Wastes", "Wastes");

        Questions(t).Should().BeEmpty("Mana Leak's {3} has two Wastes and a Ziggurat that cannot pay it");
        t.Bob.LifeTotal.Should().Be(20, "Shock was countered");
        ziggurat.IsTapped.Should().BeFalse();
        TappedLands(t).Should().Be(1);
    }

    [Fact]
    public async Task PayOrElseOnResolution_IsPaidWithTheUnrestrictedSources()
    {
        var (t, ziggurat) = await ShockIntoManaLeak("Mountain", "Wastes", "Wastes", "Wastes");

        Questions(t).Should().ContainSingle().Which.YesNoView!.Question.Should().Contain("{3}");
        t.Bob.LifeTotal.Should().Be(18, "she paid, so Shock resolved (CR 605.3a)");
        ziggurat.IsTapped.Should().BeFalse();
        TappedLands(t).Should().Be(4);
    }

    /// <summary>
    /// Pteramander's adapt costs {1} less for each instant and sorcery card in
    /// the graveyard (CR 601.2f, 602.2b). With seven there it costs {U}, which
    /// one untapped Island pays. Before #4600 a game charged the printed
    /// {7}{U}: the reduced cost was only in payment methods that an activation
    /// never called.
    /// </summary>
    [Fact]
    public async Task AReducedActivationCost_IsOfferedAndPaidFromAnUntappedSource()
    {
        var (t, ziggurat) = WithZiggurat(
            new Seat(Battlefield: ["Pteramander", "Island"], Graveyard: Enumerable.Repeat("Lightning Bolt", 7).ToArray()),
            new Seat());
        var pteramander = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Pteramander");
        var adapt = pteramander.Abilities.OfType<IActivatedAbility>().First(a => a is not IManaAbility);
        bool? offered = null;
        var sent = false;

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0 || sent) return null;
            sent = true;
            offered = p.LegalActions?.ActivatableAbilities.Any(a => a.AbilityId == adapt.Id) == true;
            return new ActivateAbilityCommand(pteramander.InstanceId, adapt.Id);
        });

        t.Problems.Should().BeEmpty();
        offered.Should().BeTrue("one Island pays the reduced {U}");
        pteramander.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(4, "adapt 4 resolved (CR 701.46a)");
        ziggurat.IsTapped.Should().BeFalse("its mana cannot pay an activation cost (CR 106.6)");
        TappedLands(t).Should().Be(1);
    }

    [Fact]
    public async Task TheSameLand_DoesNotPayTheUnreducedCost()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Pteramander", "Island"]), new Seat());
        var pteramander = t.In(t.Alice, ZoneType.Battlefield, "Pteramander");
        var adapt = pteramander.Abilities.OfType<IActivatedAbility>().First(a => a is not IManaAbility);
        bool? offered = null;

        await t.RunAsync(p =>
        {
            if (t.AliceTurn && t.IsMain) offered ??= p.LegalActions?.ActivatableAbilities.Any(a => a.AbilityId == adapt.Id) == true;
            return null;
        });

        t.Problems.Should().BeEmpty();
        offered.Should().BeFalse("one Island does not pay {7}{U}");
    }
}
