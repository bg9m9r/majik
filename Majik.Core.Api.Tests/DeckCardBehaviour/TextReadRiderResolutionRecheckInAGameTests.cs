using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4403 — CR 608.2b / 115.1: a target request whose pool is read from its
/// description is rechecked against that same pool as its spell or ability
/// resolves. A rider that stops holding between the choice and the resolution
/// (the target untaps, its power and toughness rise past the bound) makes the
/// target illegal, without any per-card recheck. Deck-built cards, real games.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class TextReadRiderResolutionRecheckInAGameTests
{
    private static string[] Lands(string name, int n) => Enumerable.Repeat(name, n).ToArray();

    private static ActivateAbilityCommand Activate(ICard card)
    {
        var ability = ((Permanent)card).EffectiveAbilities.OfType<IActivatedAbility>().First(a => a is not IManaAbility);
        return new ActivateAbilityCommand(card.InstanceId, ability.Id);
    }

    // ── Warping Wail: "exile target creature with power or toughness 1 or less" ──

    [Fact]
    public async Task WarpingWail_TargetPumpedPastOneBeforeResolution_IsNotExiled()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Warping Wail"], Battlefield: Lands("Wastes", 2)),
            new Seat(Hand: ["Groundswell"], Battlefield: ["Memnite", "Forest"]));
        var wail = t.In(t.Alice, ZoneType.Hand, "Warping Wail");
        var groundswell = t.In(t.Bob, ZoneType.Hand, "Groundswell");
        var memnite = t.In(t.Bob, ZoneType.Battlefield, "Memnite");
        t.ModeAnswer = 0;
        t.PreferTargets.Add(memnite.InstanceId);
        var responded = false;
        // Bob answers the Wail on the stack: Groundswell makes Memnite 3/3.
        GameCommand? Bob(Majik.Core.Api.Dtos.PromptDto p)
        {
            if (responded || t.StackCount != 1 || wail.Zone != ZoneType.Stack) return null;
            responded = true;
            return LiveTable.Cast(groundswell);
        }
        await t.RunAsync(t.InMain(() => LiveTable.Cast(wail)), Bob);
        t.Problems.Should().BeEmpty();
        responded.Should().BeTrue();
        groundswell.Zone.Should().Be(ZoneType.Graveyard, "Groundswell resolved first");
        memnite.Zone.Should().Be(ZoneType.Battlefield,
            "CR 608.2b: a 3/3 is no longer a creature with power or toughness 1 or less, so Warping Wail's only target is illegal");
        wail.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public async Task WarpingWail_AResponseThatLeavesTheRiderHolding_StillExilesTheTarget()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Warping Wail"], Battlefield: Lands("Wastes", 2)),
            new Seat(Hand: ["Groundswell"], Battlefield: ["Memnite", "Grizzly Bears", "Forest"]));
        var wail = t.In(t.Alice, ZoneType.Hand, "Warping Wail");
        var groundswell = t.In(t.Bob, ZoneType.Hand, "Groundswell");
        var memnite = t.In(t.Bob, ZoneType.Battlefield, "Memnite");
        var bears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        t.ModeAnswer = 0;
        // Alice's Wail takes Memnite; Bob's Groundswell takes the Bears.
        t.TargetOrder.Enqueue(memnite.InstanceId);
        t.TargetOrder.Enqueue(bears.InstanceId);
        var responded = false;
        GameCommand? Bob(Majik.Core.Api.Dtos.PromptDto p)
        {
            if (responded || t.StackCount != 1 || wail.Zone != ZoneType.Stack) return null;
            responded = true;
            return LiveTable.Cast(groundswell);
        }
        await t.RunAsync(t.InMain(() => LiveTable.Cast(wail)), Bob);
        t.Problems.Should().BeEmpty();
        responded.Should().BeTrue();
        t.TargetOrder.Should().BeEmpty("the Wail took Memnite and Groundswell the Bears");
        groundswell.Zone.Should().Be(ZoneType.Graveyard);
        memnite.Zone.Should().Be(ZoneType.Exile, "Memnite is still a 1/1: the rider holds and the target is legal");
    }

    // ── Seal Away: "exile target tapped creature an opponent controls" ──

    [Fact]
    public async Task SealAway_TargetUntapsBeforeTheTriggerResolves_NothingIsExiled()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Seal Away"], Battlefield: Lands("Plains", 2)),
            new Seat(Battlefield: ["Grizzly Bears", "Quirion Ranger", "Forest"]));
        var seal = t.In(t.Alice, ZoneType.Hand, "Seal Away");
        var bears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        var ranger = t.In(t.Bob, ZoneType.Battlefield, "Quirion Ranger");
        t.PreferTargets.Add(bears.InstanceId);
        var responded = false;
        // Bob answers the enters trigger: Quirion Ranger untaps the Bears.
        GameCommand? Bob(Majik.Core.Api.Dtos.PromptDto p)
        {
            if (responded || t.StackCount != 1 || seal.Zone != ZoneType.Battlefield) return null;
            responded = true;
            return Activate(ranger);
        }
        await t.RunAsync(t.InMain(() => { ((Permanent)bears).Tap(); return LiveTable.Cast(seal); }), Bob);
        t.Problems.Should().BeEmpty();
        responded.Should().BeTrue();
        ((Permanent)bears).IsTapped.Should().BeFalse("Quirion Ranger untapped it");
        bears.Zone.Should().Be(ZoneType.Battlefield,
            "CR 608.2b: an untapped creature is no longer a legal target for \"target tapped creature\"");
        seal.Zone.Should().Be(ZoneType.Battlefield);
    }

    // CR 603.3d / 109.5 — "an opponent" is read for the trigger's controller,
    // not for the active player the trigger drain's context is built for.
    [Fact]
    public async Task SealAway_FlashedInOnTheOpponentsTurn_TargetsTheirCreatureNotItsControllers()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Grizzly Bears"]),
            new Seat(Hand: ["Seal Away"], Battlefield: ["Hill Giant", "Plains", "Plains"]));
        var seal = t.In(t.Bob, ZoneType.Hand, "Seal Away");
        var bears = t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var giant = t.In(t.Bob, ZoneType.Battlefield, "Hill Giant");
        var cast = false;
        GameCommand? Bob(Majik.Core.Api.Dtos.PromptDto p)
        {
            if (cast || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            cast = true;
            ((Permanent)bears).Tap();
            ((Permanent)giant).Tap();
            return LiveTable.Cast(seal);
        }
        await t.RunAsync(_ => null, Bob);
        t.Problems.Should().BeEmpty();
        cast.Should().BeTrue();
        giant.Zone.Should().Be(ZoneType.Battlefield, "it is Seal Away's controller's own creature");
        bears.Zone.Should().Be(ZoneType.Exile, "the Bears are a tapped creature an opponent of Seal Away's controller controls");
    }

    [Fact]
    public async Task SealAway_TheTargetStaysTapped_ItIsExiled()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Seal Away"], Battlefield: Lands("Plains", 2)),
            new Seat(Battlefield: ["Grizzly Bears", "Hill Giant", "Quirion Ranger", "Forest"]));
        var seal = t.In(t.Alice, ZoneType.Hand, "Seal Away");
        var bears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        var giant = t.In(t.Bob, ZoneType.Battlefield, "Hill Giant");
        var ranger = t.In(t.Bob, ZoneType.Battlefield, "Quirion Ranger");
        // Seal Away's trigger takes the Bears; the Ranger untaps the Giant.
        t.TargetOrder.Enqueue(bears.InstanceId);
        t.TargetOrder.Enqueue(giant.InstanceId);
        var responded = false;
        GameCommand? Bob(Majik.Core.Api.Dtos.PromptDto p)
        {
            if (responded || t.StackCount != 1 || seal.Zone != ZoneType.Battlefield) return null;
            responded = true;
            return Activate(ranger);
        }
        await t.RunAsync(t.InMain(() =>
        {
            ((Permanent)bears).Tap();
            ((Permanent)giant).Tap();
            return LiveTable.Cast(seal);
        }), Bob);
        t.Problems.Should().BeEmpty();
        responded.Should().BeTrue();
        ((Permanent)giant).IsTapped.Should().BeFalse("the Ranger untapped the Giant");
        bears.Zone.Should().Be(ZoneType.Exile, "the Bears are still tapped: the rider holds");
    }
}
