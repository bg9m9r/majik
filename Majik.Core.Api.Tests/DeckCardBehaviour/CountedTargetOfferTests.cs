using FluentAssertions;
using Majik.Bot.Heuristic;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Definitions;
using Majik.Core.Layers;
using Majik.Core.Targeting;
using Majik.Core.Zones;
using Xunit;
using static Majik.Core.Api.Tests.IndependentReprove.ReproveKit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

public sealed class CountedTargetOfferTests
{
    [Fact]
    public async Task ReplayRestoresBothArcTrailsWithTheirOwnTargetOrder()
    {
        static LiveTable Position() => LiveTable.Create(
            new Seat(Hand: ["Arc Trail", "Reverberate"], Battlefield: ["Mountain", "Mountain", "Mountain", "Mountain"]),
            new Seat(Battlefield: ["Grizzly Bears"]));

        var table = Position();
        using var live = table.Facade;
        var arc = table.In(table.Alice, ZoneType.Hand, "Arc Trail");
        var reverberate = table.In(table.Alice, ZoneType.Hand, "Reverberate");
        var bears = table.Bf(table.Bob, "Grizzly Bears");
        foreach (var target in new[] { bears.InstanceId, table.Bob.Id, table.Bob.Id, bears.InstanceId })
            table.TargetOrder.Enqueue(target);
        GameSnapshot? saved = null;
        await table.RunAsync(_ =>
        {
            if (!table.IsMain || !table.AliceTurn) return null;
            if (arc.Zone == ZoneType.Hand) return LiveTable.Cast(arc);
            if (arc.Zone == ZoneType.Stack && reverberate.Zone == ZoneType.Hand) return LiveTable.Cast(reverberate);
            if (live.LiveStack.Top is Majik.Core.Spells.Spell { IsCopy: true }) saved ??= live.SaveSnapshot();
            return null;
        });
        NoProblems(table);
        Assert.NotNull(saved);
        Assert.Equal(17, live.Bob.LifeTotal);

        using var replay = await GameFacade.FromSnapshot(saved, () => Position().Facade);
        var replayBears = Assert.Single(replay.Bob.Zones.Battlefield.GetCards());
        var spells = replay.LiveStack.GetAll().Cast<Majik.Core.Spells.Spell>().ToArray();
        Assert.Equal(2, spells.Length);
        Assert.False(spells[0].IsCopy);
        Assert.True(spells[1].IsCopy);
        spells[0].ChosenTargets.Should().Equal(replayBears, replay.Bob);
        spells[1].ChosenTargets.Should().Equal(replay.Bob, replayBears);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheFacadeOffersAnActivationOnlyWithACompleteLegalSet(bool enough)
    {
        var table = LiveTable.Create(new Seat(Battlefield: ["Grizzly Bears"]), new Seat(Battlefield: ["Slippery Bogle"]));
        using var facade = table.Facade;
        var target = table.Bf(table.Alice, "Grizzly Bears");
        var source = (Creature)DefinitionBuild.Build(CardDefinition.Creature("Source", "", 2, 2)
            .WithAbility(new ActivatedAbilityDef(Seq.Of<CostDef>(new CostDef.TapSelf()),
                Seq.Of(TargetSpec.Creature().Another().Exactly(2)),
                new EffectDef.ModifyPt(new Affected.Target(0, Distributive: true),
                    new QuantityDef.Fixed(2), new QuantityDef.Fixed(2), DurationDef.UntilEndOfTurn),
                TimingDef.AnyTime)).Build(), table.Alice);
        facade.Place(table.Alice, source, ZoneType.Battlefield);
        source.ClearSummoningSickness();
        if (enough)
            facade.Place(table.Alice, new Creature("Second target", "", 2, 2), ZoneType.Battlefield);
        bool? offered = null;
        PromptDto? used = null;
        table.TargetAnswer = prompt =>
        {
            used = prompt;
            var request = source.Abilities.OfType<ActivatedAbility>().Single().TargetRequests.Single()
                .WithCandidates(table.Alice.Zones.Battlefield.GetCards()
                    .Where(card => prompt.Candidates!.Any(c => c.InstanceId == card.InstanceId)).Cast<object>().ToList());
            var ctx = new Majik.Core.Game.GameContext(table.Alice, facade.Seats, table.Alice, 1, facade.CurrentPhase, table.Alice.Game!.Services.Stack);
            var picks = TargetPolicy.Pick(ctx, table.Alice, request).Cast<ICard>().ToArray();
            picks.Should().HaveCount(2).And.OnlyHaveUniqueItems();
            return new ChooseTargetsCommand(picks.Select(card => card.InstanceId).ToArray());
        };

        await table.RunAsync(table.InMain(() =>
        {
            var offer = Offered(table.Prompts.Last(), source).SingleOrDefault();
            offered = offer is not null;
            return offer is null ? null : new ActivateAbilityCommand(source.InstanceId, offer.AbilityId);
        }));
        NoProblems(table);
        offered.Should().Be(enough);
        if (!enough) { used.Should().BeNull(); return; }

        used!.Candidates!.Select(c => c.InstanceId).Should().BeEquivalentTo(
            table.Alice.Zones.Battlefield.GetCards().Where(c => !ReferenceEquals(c, source) && c.HasType(Majik.Core.Cards.Types.CardType.Creature)).Select(c => c.InstanceId));
        used.TargetsView!.MinTargets.Should().Be(2);
        used.TargetsView.MaxTargets.Should().Be(2);
        used.TargetsView.RequirementCount.Should().Be(1);
        used.Candidates.Should().Contain(c => c.InstanceId == target.InstanceId);
    }
}
