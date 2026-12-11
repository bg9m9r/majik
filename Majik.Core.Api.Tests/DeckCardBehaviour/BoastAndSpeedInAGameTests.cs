using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Definitions;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Keywords;
using Majik.Core.Layers;
using Majik.Core.Primitives;
using Majik.Core.Players.Agents;
using Majik.Core.Rules;
using Majik.Core.StateMachine;
using Majik.Core.Targeting;
using Majik.Core.Tokens;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

[Trait("NotAGuard", "plays Boast and Start your engines! in real games")]
public sealed class BoastAndSpeedInAGameTests
{
    [Fact]
    public async Task ABoastGainedAfterAttackingWorksAndEachAbilityHasItsOwnLimit()
    {
        using var game = new TestGame(carol: new());
        var source = game.Place(game.Alice, new Creature("Runner", "", 1, 3));
        LiveAttack.Declare(game.Alice, game.Bob, source);
        var first = AddBoast();
        var second = AddBoast();
        var watcher = new TriggeredAbility("Game test watcher", game.Alice, BoastAbility.OnYouBoast(),
            effects: [Effect.WithContext("Gain 1 life after boasting", rc => Fx.GainLife(rc.Controller, 1))]);
        game.Services.Triggers.RegisterTriggeredAbility(watcher);

        Offered(game.Alice, first).Should().BeFalse("the player lacks the mana for an undiscounted boast");
        source.AddAbility(new BoastAbility.CostReduction(1, ObjectFilter.Is(CardType.Creature)));
        Offered(game.Alice, first).Should().BeTrue();
        (await game.ActivateAsync(game.Alice, first)).Should().BeTrue();
        await game.ResolveAsync();
        game.Alice.LifeTotal.Should().Be(21);
        Offered(game.Alice, first).Should().BeFalse();
        Offered(game.Alice, second).Should().BeTrue();

        game.Services.Effects.Register(ControlEffects.Gain(source, game.Carol));
        Offered(game.Carol, first).Should().BeFalse("the same object has used that ability");
        Offered(game.Carol, second).Should().BeTrue("the same object attacked earlier this turn");
        (await game.ActivateAsync(game.Carol, second)).Should().BeTrue();
        await game.ResolveAsync();
        game.Alice.LifeTotal.Should().Be(21, "another player activated the second boast");

        ActivatedAbility AddBoast()
        {
            var ability = new ActivatedAbility(source, game.Alice, costs: [new ManaCostCost("{1}")], effects: [Fx.Inline("No effect", () => { })])
            { KeywordName = BoastAbility.Keyword, Label = "Same printed label" };
            source.AddAbility(ability);
            return ability;
        }
        bool Offered(Majik.Core.Players.Player player, ActivatedAbility ability) =>
            PriorityLegalActions.Build(game.Context(player), game.Services.Effects).ActivatableAbilities
                .Any(entry => entry.AbilityId == ability.Id);
    }

    [Fact]
    public async Task BoastHistoryBelongsToTheObjectAndAbilityLossStopsActivation()
    {
        using var game = new TestGame();
        var original = game.Place(game.Alice, "Usher of the Fallen");
        var source = (Permanent)original;
        var boast = source.Abilities.OfType<ActivatedAbility>().Single(a => a.KeywordName == BoastAbility.Keyword);
        game.AddMana(game.Alice, "{5}{W}{W}");
        (await game.ActivateAsync(game.Alice, boast)).Should().BeFalse();
        LiveAttack.Declare(game.Alice, game.Bob, source);

        var copy = TokenFactory.CreateCopies(source, game.Alice, 1, game.Services.Zones).Single();
        var copiedBoast = copy.Abilities.OfType<ActivatedAbility>().Single(a => a.KeywordName == BoastAbility.Keyword);
        (await game.ActivateAsync(game.Alice, copiedBoast)).Should().BeFalse();
        source.RemoveAbility(boast).Should().BeTrue();
        (await game.ActivateAsync(game.Alice, boast)).Should().BeFalse("the source no longer has the retained ability");
        source.AddAbility(boast);

        var loss = AbilityEffects.LoseAll(source);
        game.Services.Effects.Register(loss);
        (await game.ActivateAsync(game.Alice, boast)).Should().BeFalse();
        game.Services.Effects.Unregister(loss);
        (await game.ActivateAsync(game.Alice, boast)).Should().BeTrue();
        await game.ResolveAsync();

        game.Services.Zones.MoveCardTo(source, ZoneType.Exile);
        game.Services.Zones.MoveCardTo(source, ZoneType.Battlefield);
        (await game.ActivateAsync(game.Alice, boast)).Should().BeFalse("the returned creature has not attacked");
        source.ClearSummoningSickness();
        LiveAttack.End(game.Alice);
        LiveAttack.Declare(game.Alice, game.Bob, source);
        (await game.ActivateAsync(game.Alice, boast)).Should().BeTrue("a new object hasn't used the ability");
        await game.ResolveAsync();
    }

    [Fact]
    public async Task SpeedStartsAtTheStateBasedCheckAndAdvancesOnceOnEachOfYourTurns()
    {
        using var game = new TestGame(carol: new());
        var source = (Permanent)game.Place(game.Alice, "Amonkhet Raceway");
        game.Alice.Speed.Should().Be(0);
        game.Bob.LoseLife(1);
        await game.ResolveAsync();
        game.Alice.Speed.Should().Be(1);
        game.Bob.Speed.Should().Be(0);
        var target = game.Place(game.Alice, new Creature("Sprinter", "", 2, 2));
        var activation = source.AbilitiesOfEveryFace.OfType<ActivatedAbility>().Single();
        Offered().Should().BeFalse();
        (await game.ActivateAsync(game.Alice, activation, target)).Should().BeFalse();
        game.Script(game.Alice).DiscardQueuedAnswers();

        // Both opponents lose life before priority; the one trigger waits on the stack.
        game.Bob.LoseLife(1);
        game.Carol.LoseLife(1);
        game.Alice.Speed.Should().Be(1);
        await game.ResolveAsync();
        game.Alice.Speed.Should().Be(2);
        game.Carol.LoseLife(1);
        await game.ResolveAsync();
        game.Alice.Speed.Should().Be(2);
        game.SetTurn(game.Bob, turn: 2);
        game.Carol.LoseLife(1);
        await game.ResolveAsync();
        game.Alice.Speed.Should().Be(2);
        foreach (var turn in new[] { 4, 7, 10 })
        {
            game.SetTurn(game.Alice, turn: turn);
            game.Carol.LoseLife(1);
            await game.ResolveAsync();
        }

        game.Alice.Speed.Should().Be(4);
        Offered().Should().BeTrue();
        (await game.ActivateAsync(game.Alice, activation, target)).Should().BeTrue();
        await game.ResolveAsync();
        target.HasEffectiveKeyword("Haste").Should().BeTrue();

        game.Services.Effects.Register(ControlEffects.Gain(source, game.Bob));
        source.Abilities.Should().NotContain(activation);
        game.Alice.Speed.Should().Be(4, "the player's speed stays with the player");

        bool Offered() => PriorityLegalActions.Build(game.Context(game.Alice), game.Services.Effects)
            .ActivatableAbilities.Any(a => a.AbilityId == activation.Id);
    }

    [Fact]
    public async Task MaxSpeedWorksForAbilitiesInTheGraveyard()
    {
        using var game = new TestGame();
        var enchantment = game.Place(game.Alice, "Lightwheel Enhancements", ZoneType.Graveyard);
        game.AddMana(game.Alice, "{W}");
        var source = new Creature("Graveyard ability test", "{W}", 1, 2) { Owner = game.Alice };
        var context = new FrameBuildContext(source, new Majik.Core.CardData.CardBuildContext(game.Alice, null, game.Services), 0);
        var frame = new ActivatedAbilityDef(default, default,
            new EffectDef.ModifyPt(new Affected.ThisObject(), new QuantityDef.Fixed(0), new QuantityDef.Fixed(0),
                DurationDef.UntilEndOfTurn), TimingDef.AnyTime) { ActivatedFrom = ZoneType.Graveyard };
        new MaxSpeedDef(frame).Materialize(context);
        new MaxSpeedDef(new GraveyardCastPermissionDef()).Materialize(context);
        game.Place(game.Alice, source, ZoneType.Graveyard);
        var ability = source.AbilitiesOfEveryFace.OfType<ActivatedAbility>().Single();

        var before = PriorityLegalActions.Build(game.Context(game.Alice), game.Services.Effects);
        before.CastableCardIds.Should().NotContain(source.InstanceId);
        Permissions().Should().NotContain(option => option.Card == enchantment);
        before.ActivatableAbilities.Should().NotContain(a => a.AbilityId == ability.Id);
        SpeedRules.Change(game.Alice, 4);
        var after = PriorityLegalActions.Build(game.Context(game.Alice), game.Services.Effects);
        after.CastableCardIds.Should().Contain(source.InstanceId);
        Permissions().Should().Contain(option => option.Card == enchantment);
        after.ActivatableAbilities.Should().Contain(a => a.AbilityId == ability.Id);
        (await game.ActivateAsync(game.Alice, ability)).Should().BeTrue();
        await game.ResolveAsync();
        var permission = Permissions().Single(option => option.Card == source);
        (await game.ActAsync(game.Alice, new PriorityAction.CastSpell(source, [], AlternativeCost: permission.Cost))).Should().BeTrue();
        await game.ResolveAsync();
        source.Zone.Should().Be(ZoneType.Battlefield);

        IEnumerable<PermittedCast> Permissions() => PlayPermissions.Casts(game.Alice, game.Players, game.Alice, 1);
    }

    [Fact]
    public async Task ThePrintedManaAbilityAppearsAtMaxSpeed()
    {
        using var game = new TestGame();
        var land = game.Place(game.Alice, "Muraganda Raceway");
        var abilities = land.Abilities.OfType<ManaAbility>().ToList();
        abilities.Should().ContainSingle("the ordinary single-mana ability is always present");

        SpeedRules.Change(game.Alice, 4);
        var additional = land.Abilities.OfType<ManaAbility>().Except(abilities).Should().ContainSingle().Which;
        (await game.ActAsync(game.Alice, new PriorityAction.ActivateManaAbility(land, additional))).Should().BeTrue();
        game.Alice.ManaPool.Counts.Total.Should().Be(2);
    }

    [Fact]
    public async Task MaxSpeedGrantsStaticTriggeredAndManaAbilities()
    {
        using var game = new TestGame();
        var source = new Creature("Speed test", "", 1, 2);
        source.Owner = game.Alice;
        var context = new FrameBuildContext(source, new Majik.Core.CardData.CardBuildContext(game.Alice, null, game.Services), 0);
        new MaxSpeedDef(new PrintedTransformCreatureFaces.PrintedMarker(new("Lifelink", null, null))).Materialize(context);
        new MaxSpeedDef(new ControllerStepDef(StepStateType.Upkeep, new EffectDef.ModifyPt(new Affected.ThisObject(),
            new QuantityDef.Speed(), new QuantityDef.Fixed(0), DurationDef.UntilEndOfTurn))).Materialize(context);
        new MaxSpeedDef(new PrintedTransformCreatureFaces.TapMana(Seq.Of("{R}{R}"))).Materialize(context);
        new MaxSpeedDef(new LevelBandActivation(new PtEffects.Band(0, int.MaxValue, 3, 3), default)).Materialize(context);
        game.Place(game.Alice, source);

        source.HasEffectiveKeyword("Lifelink").Should().BeFalse();
        await game.BeginStepAsync(StepStateType.Upkeep);
        source.GetEffectivePower().Should().Be(1);
        source.Abilities.OfType<IManaAbility>().Should().BeEmpty();

        SpeedRules.Change(game.Alice, 4);
        source.HasEffectiveKeyword("Lifelink").Should().BeTrue();
        game.SetTurn(game.Alice, turn: 4);
        await game.BeginStepAsync(StepStateType.Upkeep);
        source.GetEffectivePower().Should().Be(7);
        source.Abilities.OfType<IManaAbility>().Should().ContainSingle();
    }
}
