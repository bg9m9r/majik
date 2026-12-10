using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData.MDFCs;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Definitions;
using Majik.Core.Events;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Definitions;

public sealed class FaceFrameGameTests
{
    [Fact]
    public async Task DiscardPaysAtActivation_ThenTheControllerPlaysTheExiledCardsUntilCleanup()
    {
        using var game = new TestGame();
        var controller = game.Bob;
        var definition = CardDefinition.Artifact("Fixture Horn", "{4}{R}")
            .Activated(cost => cost.Discard(), _ => { }, new EffectDef.ExileTopForPlay(2));
        var horn = (Artifact)DefinitionBuild.Build(definition, game.Alice);
        game.Place(controller, horn);
        var ability = horn.Abilities.OfType<ActivatedAbility>().Single();
        game.SetTurn(game.Alice);
        (await game.ActivateAsync(controller, ability)).Should().BeFalse();
        var spare = game.Place(controller, "Forest", ZoneType.Hand);
        var first = game.Place(controller, "Mountain", ZoneType.Library);
        var second = game.Place(controller, "Lightning Bolt", ZoneType.Library);
        var moved = new List<CardMovedEvent>();
        game.Services.EventBus.Subscribe<CardMovedEvent>(moved.Add);
        (await game.ActivateAsync(controller, ability)).Should().BeTrue();
        spare.Zone.Should().Be(ZoneType.Graveyard);
        game.Services.Zones.MoveCard(horn, ZoneType.Battlefield, ZoneType.Graveyard);
        await game.ResolveAsync();
        moved.Where(e => e.FromZone == ZoneType.Library && e.ToZone == ZoneType.Exile)
            .Select(e => e.Card).Should().BeEquivalentTo([first, second]);
        first.RuntimeExileLandPlayAllowedPlayer.Should().BeSameAs(controller);
        second.RuntimeExileCastAllowedCaster.Should().BeSameAs(controller);
        await game.BeginStepAsync(StepStateType.Cleanup);
        first.RuntimeExileLandPlayAllowedPlayer.Should().BeNull();
        second.RuntimeExileCastAllowedCaster.Should().BeNull();
    }

    [Theory]
    [InlineData("Lightning Bolt", false, false)]
    [InlineData("Forest", true, false)]
    [InlineData("Lightning Bolt", true, true)]
    [InlineData("Lightning Bolt", true, true, true)]
    [InlineData("Llanowar Elves", true, false, false, 6)]
    [InlineData("Colossal Dreadmaw", true, true, false, 6)]
    public async Task ControllerLooksAtTheirOwnUpkeep_AndMayRevealAnyCard(
        string topName, bool reveal, bool transforms, bool twice = false, int minimumCreatureManaValue = 0)
    {
        using var game = new TestGame();
        var types = minimumCreatureManaValue > 0
            ? Seq.Of(CardType.Creature) : Seq.Of(CardType.Instant, CardType.Sorcery);
        var trigger = new ControllerStepDef(StepStateType.Upkeep, new EffectDef.RevealTopIf(
            types, new EffectDef.TransformSelf(), minimumCreatureManaValue));
        var definition = CardDefinition.Creature("Fixture Researcher", "{U}", 1, 1).WithAbility(trigger);
        if (twice) definition.WithAbility(trigger);
        var source = (Creature)DefinitionBuild.Build(definition, game.Alice);
        source.MdfcState = new MdfcState(source.Name, "Fixture Insect",
            BackFaceCharacteristics.Creature("Fixture Insect", 3, 2, keywords: ["Flying"]));
        game.Place(game.Bob, source);
        var top = game.Place(game.Bob, topName, ZoneType.Library);
        var events = new List<CardRevealedEvent>();
        game.Services.EventBus.Subscribe<CardRevealedEvent>(events.Add);
        game.SetTurn(game.Alice);
        await game.BeginStepAsync(StepStateType.Upkeep);
        source.MdfcState.IsBackFace.Should().BeFalse();
        events.Should().BeEmpty();
        game.SetTurn(game.Bob);
        game.Script(game.Bob).QueueYesNo(reveal);
        if (twice) game.Script(game.Bob).QueueYesNo(reveal);
        await game.BeginStepAsync(StepStateType.Upkeep);
        top.Zone.Should().Be(ZoneType.Library);
        events.Select(e => e.Card).Should().Equal(Enumerable.Repeat(top, reveal ? (twice ? 2 : 1) : 0));
        source.MdfcState.IsBackFace.Should().Be(transforms);
        source.MdfcState.TransformCount.Should().Be(transforms ? 1 : 0);
        source.HasEffectiveKeyword("Flying").Should().Be(transforms);
    }
}
