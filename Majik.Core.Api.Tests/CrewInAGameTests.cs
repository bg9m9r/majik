using FluentAssertions;
using Xunit;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Cards;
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
}
