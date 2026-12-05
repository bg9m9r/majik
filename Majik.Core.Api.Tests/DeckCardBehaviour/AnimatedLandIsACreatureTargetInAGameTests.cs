using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4348: a land animated by an effect is a creature (CR 205.1b, 613.1d layer 4),
/// so it is a legal choice for "target creature you control". Owner hand game:
/// after Badgermole Cub's earthbend, Agatha's Soul Cauldron's reflexive
/// "+1/+1 counter on target creature you control" did not offer the animated land.
/// Proved with two animation sources: earthbend and Mutavault.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class AnimatedLandIsACreatureTargetInAGameTests
{
    private const string CounterTarget = "+1/+1 counter";

    private static ActivateAbilityCommand ActivateNonMana(ICard card)
    {
        var ability = ((Permanent)card).EffectiveAbilities.OfType<IActivatedAbility>().First(a => a is not IManaAbility);
        return new ActivateAbilityCommand(card.InstanceId, ability.Id);
    }

    private static PromptDto CounterTargetPrompt(LiveTable t)
    {
        lock (t.Prompts)
            return t.Prompts.Last(p => p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand))
                                       && (p.Label ?? "").Contains(CounterTarget));
    }

    [Fact]
    public async Task Earthbend_TheAnimatedLand_IsOfferedAndTakesTheCauldronsCounter()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Badgermole Cub"],
                Battlefield: ["Agatha's Soul Cauldron", "Hill Giant", "Forest", "Forest", "Underground Mortuary"]),
            new Seat(Graveyard: ["Grizzly Bears"]));
        var cub = t.In(t.Alice, ZoneType.Hand, "Badgermole Cub");
        var cauldron = t.In(t.Alice, ZoneType.Battlefield, "Agatha's Soul Cauldron");
        var mortuary = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Underground Mortuary");
        var bobBears = t.In(t.Bob, ZoneType.Graveyard, "Grizzly Bears");
        t.PreferTargets.Add(mortuary.InstanceId);
        t.TargetOrder.Enqueue(bobBears.InstanceId);

        var cast = false;
        await t.RunAsync(t.InMain(
            () => { cast = true; return LiveTable.Cast(cub); },
            () => cub.Zone == ZoneType.Battlefield && mortuary.IsEffectivelyCreature() ? ActivateNonMana(cauldron) : null));

        t.Problems.Should().BeEmpty();
        cast.Should().BeTrue();
        mortuary.IsEffectivelyCreature().Should().BeTrue("earthbend made the land a 0/0 creature (CR 701.59a)");
        var prompt = CounterTargetPrompt(t);
        prompt.Candidates!.Select(c => c.InstanceId).Should().Contain(mortuary.InstanceId,
            "an animated land is a creature you control (CR 205.1b, 613.1d)");
        mortuary.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(2, "earthbend's counter and the Cauldron's");
    }

    [Fact]
    public async Task Mutavault_TheAnimatedLand_IsOfferedAndTakesTheCauldronsCounter()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Agatha's Soul Cauldron", "Hill Giant", "Mutavault", "Wastes"]),
            new Seat(Graveyard: ["Grizzly Bears"]));
        var cauldron = t.In(t.Alice, ZoneType.Battlefield, "Agatha's Soul Cauldron");
        var vault = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Mutavault");
        var animate = vault.Abilities.OfType<ActivatedAbility>().First(a => a.TargetRequests.Count == 0
            && a.Effects.Any(e => (e.Description ?? "").Contains("creature", StringComparison.OrdinalIgnoreCase)));
        var bobBears = t.In(t.Bob, ZoneType.Graveyard, "Grizzly Bears");
        t.PreferTargets.Add(vault.InstanceId);
        t.TargetOrder.Enqueue(bobBears.InstanceId);

        var step = 0;
        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (step == 0) { step = 1; return new ActivateAbilityCommand(vault.InstanceId, animate.Id); }
            if (step == 1 && vault.IsEffectivelyCreature()) { step = 2; return ActivateNonMana(cauldron); }
            return null;
        }, maxTurns: 1);

        t.Problems.Should().BeEmpty();
        step.Should().Be(2);
        CounterTargetPrompt(t).Candidates!.Select(c => c.InstanceId).Should().Contain(vault.InstanceId,
            "an animated Mutavault is a creature you control (CR 205.1b, 613.1d)");
        vault.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1);
    }

    // The class beyond the Cauldron: the shared "target creature" pool and its
    // resolution re-check (CR 608.2b) keep an animated land, so removal works on it.

    [Fact]
    public async Task PathToExile_AtAnAnimatedMutavault_ExilesIt()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Path to Exile"], Battlefield: ["Mutavault", "Wastes", "Plains"]),
            new Seat());
        var path = t.In(t.Alice, ZoneType.Hand, "Path to Exile");
        var vault = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Mutavault");
        var animate = vault.Abilities.OfType<ActivatedAbility>().First(a => a.TargetRequests.Count == 0
            && a.Effects.Any(e => (e.Description ?? "").Contains("creature", StringComparison.OrdinalIgnoreCase)));
        t.PreferTargets.Add(vault.InstanceId);

        var step = 0;
        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (step == 0) { step = 1; return new ActivateAbilityCommand(vault.InstanceId, animate.Id); }
            if (step == 1 && vault.IsEffectivelyCreature()) { step = 2; return LiveTable.Cast(path); }
            return null;
        }, maxTurns: 1);

        t.Problems.Should().BeEmpty();
        step.Should().Be(2);
        vault.Zone.Should().Be(ZoneType.Exile, "an animated Mutavault is a creature: Path to Exile exiles it");
    }

    [Fact]
    public async Task FatalPush_AtAnEarthbendedLand_DestroysIt_AndEarthbendReturnsItTapped()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Badgermole Cub", "Fatal Push"],
                Battlefield: ["Forest", "Forest", "Swamp", "Swamp", "Underground Mortuary"]),
            new Seat());
        var cub = t.In(t.Alice, ZoneType.Hand, "Badgermole Cub");
        var push = t.In(t.Alice, ZoneType.Hand, "Fatal Push");
        var mortuary = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Underground Mortuary");
        t.PreferTargets.Add(mortuary.InstanceId);
        var destroyed = false;
        t.Facade.EventBus.Subscribe<Majik.Core.Events.CardMovedEvent>(e =>
        {
            if (ReferenceEquals(e.Card, mortuary) && e.ToZone == ZoneType.Graveyard) destroyed = true;
        });

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(cub),
            () => mortuary.IsEffectivelyCreature() ? LiveTable.Cast(push) : null));

        t.Problems.Should().BeEmpty();
        destroyed.Should().BeTrue("an earthbended land is a creature with mana value 0: Fatal Push destroys it");
        mortuary.Zone.Should().Be(ZoneType.Battlefield, "earthbend: when it dies, it returns to the battlefield (CR 701.59c)");
        mortuary.IsTapped.Should().BeTrue("it returns tapped");
    }
}
