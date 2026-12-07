using FluentAssertions;
using Xunit;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Cards;
using Majik.Core.Keywords;
using Majik.Core.StateMachine;
using Majik.Core.Zones;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4485 — crew is an activated ability (CR 702.122a), offered at a priority
/// prompt in a real game; the player chooses which creatures are tapped
/// (CR 602.2b), and a creature that just arrived may crew (CR 302.6 limits only
/// {T} and {Q} costs).
/// </summary>
public sealed class CrewInAGameTests
{
    private static AbilityRefDto? Offered(PromptDto p, ICard source) =>
        p.LegalActions?.ActivatableAbilities.FirstOrDefault(a => a.PermanentInstanceId == source.InstanceId && a.Kind == "Activated");

    private static Permanent On(LiveTable t, string name) => (Permanent)t.In(t.Alice, ZoneType.Battlefield, name);

    /// <summary>One step per full priority prompt of Alice's main phase with an empty stack.</summary>
    private static Func<PromptDto, GameCommand?> InMain(LiveTable t, params Func<PromptDto, GameCommand?>[] steps)
    {
        var next = 0;
        return p =>
        {
            if (next >= steps.Length || !t.AliceTurn || !t.IsMain || t.StackCount > 0
                || t.Facade.LiveStack.BeingCast.Count > 0) return null;
            return steps[next++](p);
        };
    }

    private static GameCommand? Activate(PromptDto p, Permanent source)
    {
        var offered = Offered(p, source);
        return offered is null ? null : new ActivateAbilityCommand(source.InstanceId, offered.AbilityId);
    }

    [Fact]
    [ProvesKeywordMechanism(KeywordEnforcement.CrewOrSaddleAbility, "Smuggler's Copter", "Crew")]
    public async Task Rule702_122_SmugglersCopter_IsCrewedAtPriority_AttacksAndLoots()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Smuggler's Copter", "Grizzly Bears"]), new Seat());
        var copter = On(t, "Smuggler's Copter");
        var bears = On(t, "Grizzly Bears");
        t.Attack.Add(copter.InstanceId);
        var offered = false;
        bool? bearsTapped = null;
        List<string>? types = null;
        var library = 0;

        await t.RunAsync(InMain(t,
            p =>
            {
                offered = Offered(p, copter) is not null;
                library = t.Alice.Zones.Library.GetCards().Count();
                return Activate(p, copter);
            },
            _ =>
            {
                bearsTapped = bears.IsTapped;
                types = t.Facade.ContinuousEffects.EffectiveTypes(copter).Select(x => x.ToString()).ToList();
                return null;
            }));

        t.Problems.Should().BeEmpty();
        offered.Should().BeTrue("crew 1 is payable with an untapped Grizzly Bears");
        bearsTapped.Should().BeTrue("tapping the crew is the cost");
        types.Should().Contain(["Artifact", "Creature"]);
        t.Bob.LifeTotal.Should().Be(17, "the crewed Copter attacked");
        t.Alice.Zones.Graveyard.GetCards().Should().HaveCount(1, "the attack trigger loots");
        t.Alice.Zones.Library.GetCards().Count().Should().Be(library - 1);
    }

    [Fact]
    public async Task Rule302_6_ACreatureThatJustArrivedCanCrew()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Grizzly Bears"], Battlefield: ["Smuggler's Copter", "Forest", "Forest"]), new Seat());
        var copter = On(t, "Smuggler's Copter");
        var bears = (Permanent)t.In(t.Alice, ZoneType.Hand, "Grizzly Bears");
        var offeredBefore = true;
        bool? sick = null;

        await t.RunAsync(InMain(t,
            p => { offeredBefore = Offered(p, copter) is not null; return LiveTable.Cast(bears); },
            p => { sick = ((Creature)bears).HasSummoningSickness; return Activate(p, copter); }));

        t.Problems.Should().BeEmpty();
        offeredBefore.Should().BeFalse("there is no creature to tap");
        sick.Should().BeTrue();
        bears.IsTapped.Should().BeTrue();
    }

    [Fact]
    public async Task Rule702_122a_CrewIsNotOfferedWithoutEnoughPower()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Heart of Kiran", "Grizzly Bears"]), new Seat());
        var heart = On(t, "Heart of Kiran");
        PromptDto? seen = null;

        await t.RunAsync(InMain(t, p => { seen = p; return null; }));

        t.Problems.Should().BeEmpty();
        Offered(seen!, heart).Should().BeNull("2 power does not pay crew 3");
        seen!.LegalActions!.UnavailableAbilities.Should().Contain(a => a.PermanentInstanceId == heart.InstanceId);
    }

    [Fact]
    public async Task Rule602_2b_ThePlayerChoosesTheCrew_AndTooLittlePowerIsRefused()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Heart of Kiran", "Hill Giant", "Memnite", "Memnite", "Memnite"]), new Seat());
        var heart = On(t, "Heart of Kiran");
        var memnites = t.Alice.Zones.Battlefield.GetCards().Where(c => c.Name == "Memnite").Cast<Permanent>().ToList();
        var giant = On(t, "Hill Giant");
        PromptDto? asked = null;
        string? refusal = null;
        t.ChoiceAnswer = p =>
        {
            asked = p;
            // Two 1/1s are 2 power: refused, the prompt stays open.
            try
            {
                t.Facade.SubmitAsync(new ChoiceCommand(p.ChoiceView!.Kind, memnites.Take(2).Select(c => c.InstanceId).ToList())
                    { PlayerId = p.PlayerId }).GetAwaiter().GetResult();
            }
            catch (InvalidOperationException ex) { refusal = ex.Message; }
            return new ChoiceCommand(p.ChoiceView!.Kind, memnites.Select(c => c.InstanceId).ToList());
        };

        await t.RunAsync(InMain(t, p => Activate(p, heart)));

        t.Problems.Should().BeEmpty();
        asked.Should().NotBeNull();
        asked!.ExpectedKinds.Should().Contain(nameof(CancelCastCommand), "nothing is paid yet (CR 732.1)");
        asked.Candidates!.Select(c => c.InstanceId).Should().BeEquivalentTo(
            memnites.Select(c => c.InstanceId).Append(giant.InstanceId), "the Vehicle itself can't crew");
        asked.ChoiceView!.Min.Should().Be(1);
        asked.ChoiceView.Max.Should().Be(4);
        asked.Label.Should().Contain("3");
        refusal.Should().Contain("power");
        memnites.Should().OnlyContain(c => c.IsTapped);
        giant.IsTapped.Should().BeFalse();
    }

    [Fact]
    public async Task Rule732_1_CancellingTheCrewChoiceTapsNothing()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Smuggler's Copter", "Grizzly Bears", "Hill Giant"]), new Seat());
        var copter = On(t, "Smuggler's Copter");
        t.CancelAt = p => p.ExpectedKinds.Contains(nameof(ChoiceCommand));

        await t.RunAsync(InMain(t, p => Activate(p, copter)));

        t.Problems.Should().BeEmpty();
        On(t, "Grizzly Bears").IsTapped.Should().BeFalse();
        On(t, "Hill Giant").IsTapped.Should().BeFalse();
    }

    [Fact]
    public async Task Rule301_7a_AVehicleWithNoFactoryIsCrewedWithItsPrintedPowerAndAttacks()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Sky Skiff", "Grizzly Bears"]), new Seat());
        var skiff = On(t, "Sky Skiff");
        t.Attack.Add(skiff.InstanceId);
        var creatureBefore = true;

        await t.RunAsync(InMain(t, p =>
        {
            creatureBefore = skiff.IsEffectivelyCreature();
            return Activate(p, skiff);
        }));

        t.Problems.Should().BeEmpty();
        creatureBefore.Should().BeFalse("an uncrewed Vehicle is not a creature (CR 301.7)");
        t.Bob.LifeTotal.Should().Be(18, "the crewed 2/3 attacked");
        skiff.IsEffectivelyCreature().Should().BeFalse("crewing lasts until end of turn (CR 514.2)");
    }

    [Fact]
    public async Task HeartOfKiran_MayBeCrewedByRemovingALoyaltyCounterInstead()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Heart of Kiran", "Liliana of the Veil"]), new Seat());
        var heart = On(t, "Heart of Kiran");
        var liliana = (Planeswalker)t.In(t.Alice, ZoneType.Battlefield, "Liliana of the Veil");
        var loyalty = liliana.Loyalty;
        t.Attack.Add(heart.InstanceId);

        await t.RunAsync(InMain(t, p => Activate(p, heart)));

        t.Problems.Should().BeEmpty();
        liliana.Loyalty.Should().Be(loyalty - 1);
        t.Bob.LifeTotal.Should().Be(16);
    }

    [Fact]
    [ProvesKeywordMechanism(KeywordEnforcement.CrewOrSaddleAbility, "Quilled Charger", "Saddle")]
    public async Task Rule702_171a_SaddleIsActivatedOnlyAsASorcery_AndSaddlesUntilEndOfTurn()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Quilled Charger", "Grizzly Bears", "Hill Giant"]), new Seat());
        var mount = On(t, "Quilled Charger");
        var offeredOutsideMain = false;
        bool? saddled = null;
        var main = InMain(t,
            p => Activate(p, mount),
            _ => { saddled = CrewAndSaddle.IsSaddled(mount); return null; });

        await t.RunAsync(p =>
        {
            if (!(t.AliceTurn && t.IsMain)) offeredOutsideMain |= Offered(p, mount) is not null;
            return main(p);
        });

        t.Problems.Should().BeEmpty();
        saddled.Should().BeTrue();
        offeredOutsideMain.Should().BeFalse();
        CrewAndSaddle.IsSaddled(mount).Should().BeFalse("saddled ends with the turn (CR 702.171b)");
    }

    [Fact]
    public async Task Rule602_2b_ThePlayerChoosesWhichArtifactsATapCostTaps()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Whirler Rogue", "Memnite", "Ornithopter", "Springleaf Drum", "Grizzly Bears"]), new Seat());
        var rogue = On(t, "Whirler Rogue");
        var drum = On(t, "Springleaf Drum");
        var ornithopter = On(t, "Ornithopter");
        t.PreferTargets.Add(On(t, "Grizzly Bears").InstanceId);
        t.ChoiceTake = 2;
        t.ChoiceAnswer = p => new ChoiceCommand(p.ChoiceView!.Kind, [drum.InstanceId, ornithopter.InstanceId]);

        await t.RunAsync(InMain(t, p => Activate(p, rogue)));

        t.Problems.Should().BeEmpty();
        drum.IsTapped.Should().BeTrue();
        ornithopter.IsTapped.Should().BeTrue();
        On(t, "Memnite").IsTapped.Should().BeFalse();
    }

    [Fact]
    public async Task Rule302_6_ACreatureThatJustArrivedCanPayATapAnotherCreatureCost()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Grizzly Bears"], Battlefield: ["Tyvar, the Pummeler", "Forest", "Forest"]), new Seat());
        var tyvar = On(t, "Tyvar, the Pummeler");
        var bears = (Permanent)t.In(t.Alice, ZoneType.Hand, "Grizzly Bears");

        await t.RunAsync(InMain(t, _ => LiveTable.Cast(bears), p => Activate(p, tyvar)));

        t.Problems.Should().BeEmpty();
        bears.IsTapped.Should().BeTrue();
    }
    [Fact]
    public async Task Rule702_122a_ATappedCreatureCantCrew()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Sky Skiff", "Grizzly Bears"]), new Seat());
        var skiff = On(t, "Sky Skiff");
        var bears = On(t, "Grizzly Bears");
        PromptDto? seen = null;

        await t.RunAsync(InMain(t,
            _ => { bears.Tap(); return null; },
            p => { seen = p; return null; }));

        t.Problems.Should().BeEmpty();
        Offered(seen!, skiff).Should().BeNull("the only creature is tapped");
    }

    [Fact]
    public async Task Rule702_122a_ACrewedVehicleCanCrewAnotherVehicle()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Sky Skiff", "Sky Skiff", "Grizzly Bears"]), new Seat());
        var skiffs = t.Alice.Zones.Battlefield.GetCards().Where(c => c.Name == "Sky Skiff").Cast<Permanent>().ToList();
        bool? secondIsCreature = null;

        await t.RunAsync(InMain(t,
            p => Activate(p, skiffs[0]),
            p => Activate(p, skiffs[1]),
            _ => { secondIsCreature = skiffs[1].IsEffectivelyCreature(); return null; }));

        t.Problems.Should().BeEmpty();
        skiffs[0].IsTapped.Should().BeTrue("the crewed Skiff is a creature that crewed the other");
        secondIsCreature.Should().BeTrue();
    }
}
