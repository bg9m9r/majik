using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Definitions;
using Majik.Core.Primitives;
using Majik.Core.Effects;
using Majik.Core.Rules;
using Majik.Core.Costs;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Primitives;

public sealed class FaceRegistrationLifecycleTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task RegisteredFaceChangesAndResetsOnBlink(int ordinal)
    {
        using var game = new TestGame();
        using var scope = game.Game.EnterScope();
        var bear = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        var vanilla = CardDefinition.Creature("Other face", "{1}", 2, 2).Build().Faces[0];
        var guard = DauntlessBodyguardFactory.Definition.Faces[0];
        var def = new CardDefinition("Front // Back", Layout.Transform, ordinal == 0 ? Seq.Of(guard, vanilla) : Seq.Of(vanilla, guard));
        var source = (Permanent)DefinitionBuild.Build(def, game.Alice);
        var frames = new FrameBuildContext(source, new CardBuildContext(game.Alice, null, game.Services), ordinal);
        var seen = 0;
        var replaced = 0;
        var standing = 0;
        var mana = new ManaAbility(source, game.Alice, ManaCost.Parse("{U}"));
        frames.Add(mana);
        frames.Add(new TriggeredAbility(source, game.Alice, Triggers.OnStepBegin(game.Alice, StepStateType.Upkeep),
            effects: [new Effect("Count upkeep", () => { seen++; })], activeZones: [ZoneType.Battlefield]));
        frames.Replace(new LambdaReplacement<FaceTurnIntent>((turn, _) => ReferenceEquals(turn.Permanent, source),
            (turn, _) => { replaced++; return turn; }));
        frames.Add(new SpellCostReductionAbility(_ => true, (_, _) => 1, "Spells cost {1} less."));
        var permission = new ZonePlayPermission { From = ZoneType.Graveyard, Lands = _ => true };
        frames.WhileOnBattlefield(() =>
        {
            standing++;
            var token = new object();
            ZonePlayPermissions.Add(token, game.Alice, permission);
            return () =>
            {
                standing--;
                ZonePlayPermissions.Remove(token);
            };
        });
        var spell = game.Place(game.Alice, "Grizzly Bears", ZoneType.Hand);
        var land = game.Place(game.Alice, "Forest", ZoneType.Graveyard);
        game.SetTurn(game.Alice);
        if (ordinal == 0) game.Script(game.Alice).QueueTargets([bear]);
        game.Enter(game.Alice, source);
        source.ChoicesMade?.Creature.Should().Be(ordinal == 0 ? bear.Ref : null);
        await Check(false);
        Turn(true);
        await Check(true);
        Turn(false);
        await Check(false);
        Turn(true);
        var before = source.Ref;
        game.Services.Zones.MoveCardTo(source, ZoneType.Exile);
        standing.Should().Be(0);
        if (ordinal == 0) game.Script(game.Alice).QueueTargets([bear]);
        game.Services.Zones.MoveCardTo(source, ZoneType.Battlefield);
        source.Ref.Should().NotBe(before);
        source.MdfcState!.IsBackFace.Should().BeFalse();
        source.ChoicesMade?.Creature.Should().Be(ordinal == 0 ? bear.Ref : null);
        await Check(false);
        Turn(true);
        await Check(true);

        void Turn(bool back)
        {
            int previous = replaced;
            Transforming.Transform(ResolutionContext.For(game.Alice, null, null, null), source).Should().BeTrue();
            replaced.Should().Be(previous + ((back ? 1 : 0) == ordinal ? 1 : 0));
        }
        async Task Check(bool back)
        {
            bool active = (back ? 1 : 0) == ordinal;
            standing.Should().Be(active ? 1 : 0);
            source.EffectiveAbilities.OfType<ActivatedAbility>().Any().Should().Be(active);
            source.EffectiveAbilities.Contains(mana).Should().Be(active);
            CostReduction.GetEffectiveCost(spell, game.Alice).Should().Be(ManaCost.Parse(active ? "{G}" : "{1}{G}"));
            PlayPermissions.Lands(game.Alice, [game.Alice, game.Bob], game.Alice).Contains(land).Should().Be(active);
            int previous = seen;
            game.SetTurn(game.Alice);
            await game.BeginStepAsync(StepStateType.Upkeep);
            seen.Should().Be(previous + (active ? 1 : 0));
        }
    }
}
