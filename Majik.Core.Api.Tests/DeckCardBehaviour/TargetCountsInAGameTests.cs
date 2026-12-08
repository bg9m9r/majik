using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Zones;
using Xunit;
using static Majik.Core.Api.Tests.IndependentReprove.ReproveKit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4349 — in a real game, every targets prompt says how many targets its
/// requirement takes and which requirement it is (<see cref="PromptDto.TargetsView"/>).
/// Found in a hand game: Yawgmoth's "-1/-1 counter on up to one target
/// creature and draw a card", granted to another creature by Agatha's Soul
/// Cauldron, could not be answered with no target because the prompt did not
/// say the minimum is 0 (CR 115.1b, 601.2c, 602.2b).
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class TargetCountsInAGameTests
{
    private static List<PromptDto> TargetPrompts(LiveTable t)
    {
        lock (t.Prompts) return t.Prompts.Where(p => p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand))).ToList();
    }

    [Fact]
    public async Task YawgmothsAbility_GrantedByTheCauldron_PromptsUpToOneTarget_AndWithNoneChosenStillDraws()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Agatha's Soul Cauldron", "Young Wolf", "Delighted Halfling"]),
            new Seat(Graveyard: ["Yawgmoth, Thran Physician"], Battlefield: ["Goblin Guide"]));
        var cauldron = t.Bf(t.Alice, "Agatha's Soul Cauldron");
        var wolf = t.Bf(t.Alice, "Young Wolf");
        var guide = t.Bf(t.Bob, "Goblin Guide");
        var yawg = t.In(t.Bob, ZoneType.Graveyard, "Yawgmoth, Thran Physician");
        t.PreferTargets.AddRange([yawg.InstanceId, wolf.InstanceId]);
        t.PreferNames.Add("Delighted Halfling");
        int handBefore = -1, promptsBefore = -1;
        var offered = false;
        await t.RunAsync(t.InMain(
            () => Act(cauldron),
            () =>
            {
                var o = Offered(t.Prompts.Last(), wolf).FirstOrDefault();
                offered = o is not null;
                if (o is null) return null;
                handBefore = t.Alice.Count(ZoneType.Hand);
                promptsBefore = TargetPrompts(t).Count;
                t.DeclineTargets = true;
                return new ActivateAbilityCommand(wolf.InstanceId, o.AbilityId);
            }));
        NoProblems(t);
        offered.Should().BeTrue("the countered creature has Yawgmoth's activated ability");

        var prompt = TargetPrompts(t).Skip(promptsBefore).First();
        prompt.TargetsView.Should().NotBeNull("a targets prompt says how many targets it takes");
        prompt.TargetsView!.MinTargets.Should().Be(0, "CR 115.1b — \"up to one target creature\" allows none");
        prompt.TargetsView.MaxTargets.Should().Be(1);
        prompt.TargetsView.RequirementCount.Should().Be(1);

        t.Alice.LifeTotal.Should().Be(19, "the 1 life is paid");
        t.Alice.Has(ZoneType.Graveyard, "Delighted Halfling").Should().BeTrue("another creature was sacrificed");
        Minus(guide).Should().Be(0, "no target was chosen, so no -1/-1 counter");
        Minus(wolf).Should().Be(0);
        t.Alice.Count(ZoneType.Hand).Should().Be(handBefore + 1, "the rest of the ability resolves: Alice draws");
    }

    [Fact]
    public async Task ASpellWithTwoRequirements_PromptsEachWithItsPositionAndCounts()
    {
        // Arc Trail: "2 damage to any target and 1 damage to any other target".
        var t = LiveTable.Create(
            new Seat(Hand: ["Arc Trail"], Battlefield: ["Mountain", "Mountain"]),
            new Seat(Battlefield: ["Goblin Guide"]));
        var arc = t.In(t.Alice, ZoneType.Hand, "Arc Trail");
        var guide = t.Bf(t.Bob, "Goblin Guide");
        t.TargetOrder.Enqueue(guide.InstanceId);
        t.TargetOrder.Enqueue(t.Bob.Id);
        await t.RunAsync(t.InMain(() => LiveTable.Cast(arc)));
        NoProblems(t);

        var views = TargetPrompts(t).Where(p => p.PlayerId == t.Alice.Id).Select(p => p.TargetsView).ToList();
        views.Should().HaveCount(2);
        views.Should().OnlyContain(v => v != null && v.MinTargets == 1 && v.MaxTargets == 1 && v.RequirementCount == 2);
        views.Select(v => v!.RequirementIndex).Should().Equal(0, 1);
        t.Bob.LifeTotal.Should().Be(19);
    }
}
