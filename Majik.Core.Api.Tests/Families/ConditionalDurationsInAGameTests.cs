using System.Text.Json;
using System.Threading.Channels;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Definitions;
using Majik.Core.Effects;
using Majik.Core.Layers;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.Random;
using Majik.Core.Simulation;
using Majik.Core.Stack;
using Majik.Core.Targeting;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.Families;

public sealed class ConditionalDurationsInAGameTests
{
    private static DurationCondition Tapped => new(DurationObject.Source, DurationState.Tapped);

    private static DurationDef.Conditional WhileTapped => new(Seq.Of(Tapped));

    private static IActivatedAbility AddBoost(Game.Game game, Player player, Permanent source, bool all = false)
    {
        var who = all ? new Affected.Each(Selector.Permanents(Majik.Core.Targeting.ObjectFilter.Is(Cards.Types.CardType.Creature)))
            : (Affected)new Affected.ThisObject();
        var effects = new EffectDef.Sequence(Seq.Of<EffectDef>(
            new EffectDef.ModifyPt(who, new QuantityDef.Fixed(1), new QuantityDef.Fixed(1), WhileTapped),
            new EffectDef.GrantKeywords(who, Seq.Of(new AbilityDef.Keyword("Flying")), WhileTapped)));
        new ActivatedAbilityDef(Seq.Of<CostDef>(new CostDef.TapSelf()), Seq<TargetSpec>.Empty, effects, TimingDef.AnyTime)
            .Materialize(new FrameBuildContext(source, new CardBuildContext(player, null, game.Services), 0));
        return source.Abilities.OfType<IActivatedAbility>().Single();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UntappedOrReturnedInResponse_TheDurationNeverBegins(bool returned)
    {
        using var game = new TestGame();
        var source = game.Place(game.Alice, new Artifact("Duration source", "{1}"));
        var target = (Permanent)game.Place(game.Bob, "Grizzly Bears");
        (await game.ActivateAsync(game.Alice, AddBoost(game.Game, game.Alice, source, all: true))).Should().BeTrue();

        if (returned)
        {
            game.Leave(source, ZoneType.Exile);
            game.Enter(game.Alice, source);
            Fx.Tap(source, game.Alice);
        }
        else
        {
            game.PushSpell(game.Bob, new Instant("Untap response", "{U}"), new Effect("Untap", () => Fx.Untap(source)));
        }

        await game.ResolveAsync();
        target.GetEffectivePower().Should().Be(2);
        target.HasEffectiveKeyword("Flying").Should().BeFalse();
    }

    [Fact]
    public async Task UntapInResponseThenActivateAgain_OnlyTheSecondTargetGetsThePump()
    {
        using var game = new TestGame();
        var source = game.Place(game.Alice, new Artifact("Duration source", "{1}"));
        var first = (Permanent)game.Place(game.Bob, "Grizzly Bears");
        var second = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        var boost = new EffectDef.ModifyPt(new Affected.Target(0), new QuantityDef.Fixed(1),
            new QuantityDef.Fixed(1), WhileTapped);
        new ActivatedAbilityDef(Seq.Of<CostDef>(new CostDef.TapSelf()), Seq.Of(TargetSpec.Target("target creature")),
            boost, TimingDef.AnyTime).Materialize(new FrameBuildContext(source,
                new CardBuildContext(game.Alice, null, game.Services), 0));
        var ability = source.Abilities.OfType<IActivatedAbility>().Single();

        (await game.ActivateAsync(game.Alice, ability, first)).Should().BeTrue();
        game.PushSpell(game.Bob, new Instant("Untap response", "{U}"), new Effect("Untap", () => Fx.Untap(source)));
        await game.Services.Resolver.ResolveTopAsync(game.Services.Stack);
        source.IsTapped.Should().BeFalse();
        (await game.ActivateAsync(game.Alice, ability, second)).Should().BeTrue();
        await game.ResolveAsync();

        second.GetEffectivePower().Should().Be(3);
        first.GetEffectivePower().Should().Be(2, "the first duration ended before its ability resolved");
        Fx.Untap(source);
        second.GetEffectivePower().Should().Be(2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ATriggerLosesItsControlDurationUnlessItBeginsAgainDuringResolution(bool restart)
    {
        using var game = new TestGame();
        var source = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        var signal = game.Place(game.Bob, new Artifact("Signal", "{1}"));
        var duration = new DurationDef.Conditional(Seq.Of(Tapped,
            new DurationCondition(DurationObject.Source, DurationState.ControlledByYou)));
        var boost = new EffectDef.ModifyPt(new Affected.ThisObject(), new QuantityDef.Fixed(1),
            new QuantityDef.Fixed(1), duration);
        var resolved = false;
        var trigger = new TriggeredAbility(source, game.Alice,
            new EventTriggerCondition<Domain.DomainEvents.PermanentTappedEvent>((e, _) => e.Permanent == signal),
            effects: [new Effect("Boost while tapped and controlled", rc =>
            {
                resolved = true;
                if (restart)
                {
                    Fx.Untap(source);
                    Fx.Tap(source, game.Alice);
                }
                return boost.Resolve(new EffectContext(rc, source));
            })]);
        game.Services.Triggers.RegisterTriggeredAbility(trigger);
        Fx.Tap(source, game.Alice);
        Fx.Tap(signal, game.Bob);
        source.ChangeController(game.Bob);
        source.ChangeController(game.Alice);
        await game.ResolveAsync();

        resolved.Should().BeTrue();
        source.GetEffectivePower().Should().Be(restart ? 3 : 2);
    }

    [Fact]
    public async Task CopiedActivationTracksTheSameObjectEvenAfterAbilityLoss_AndExpiresBeforeSbas()
    {
        using var game = new TestGame(carol: new TestSeat());
        var source = game.Place(game.Alice, new Artifact("Duration source", "{1}"));
        var target = (Permanent)game.Place(game.Bob, "Grizzly Bears");
        (await game.ActivateAsync(game.Alice, AddBoost(game.Game, game.Alice, source, all: true))).Should().BeTrue();
        var witness = (Permanent)game.Place(game.Bob, "Grizzly Bears");
        var activation = (StackActivation)game.Services.Stack.Top!;
        OntoTheStack.CopyActivation(game.Services.Stack, activation, game.Carol, game.Services.EventBus);
        await game.ResolveAsync();
        target.GetEffectivePower().Should().Be(4);

        source.ChangeController(game.Bob);
        game.Services.Effects.Register(AbilityEffects.LoseAllUntilEndOfTurn(source));
        game.Leave(target, ZoneType.Exile);
        game.Enter(game.Bob, target);
        target.GetEffectivePower().Should().Be(2, "a returning affected object has a fresh identity");

        var creature = (Permanent)game.Place(game.Bob, "Grizzly Bears");
        creature.GetEffectivePower().Should().Be(2, "a late entrant is outside the locked group");
        witness.GetEffectiveToughness().Should().Be(4, "changing controller and stripping abilities leave the effect in force");
        Fx.DealDamageFrom(source, witness, 2);
        await game.ResolveAsync();
        witness.Zone.Should().Be(ZoneType.Battlefield);

        Fx.Untap(source);
        witness.GetEffectiveToughness().Should().Be(2, "the duration ends before the next state-based action");
        await game.ResolveAsync();
        witness.Zone.Should().Be(ZoneType.Graveyard);
        Fx.Tap(source, game.Alice);
        target.GetEffectivePower().Should().Be(2);
    }

    [Fact]
    public async Task AControlConditionEndsBeforeTheNextObjectCanAct()
    {
        using var game = new TestGame(carol: new TestSeat());
        var source = game.Place(game.Alice, new Artifact("Duration source", "{1}"));
        var target = (Permanent)game.Place(game.Bob, "Grizzly Bears");
        Fx.Tap(source, game.Alice);
        var duration = new DurationDef.Conditional(Seq.Of(Tapped,
            new DurationCondition(DurationObject.Source, DurationState.ControlledByYou)));
        game.Services.Effects.Register(ControlEffects.GainWhile(target, game.Alice, source, duration));
        target.Controller.Should().BeSameAs(game.Alice);
        source.ChangeController(game.Carol);
        target.Controller.Should().BeSameAs(game.Bob);
        source.ChangeController(game.Alice);
        target.Controller.Should().BeSameAs(game.Bob);

        game.Services.Effects.Register(ControlEffects.GainWhile(target, game.Alice, source, WhileTapped));
        source.ChangeController(game.Carol);
        target.Controller.Should().BeSameAs(game.Alice);
        game.PushSpell(game.Carol, new Instant("Untap source", "{U}"), new Effect("Untap", () => Fx.Untap(source)));
        await game.ResolveAsync();
        target.Controller.Should().BeSameAs(game.Bob);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UntapStepLocksItsSet_AndMayLeaveASourceTapped(bool keepTapped)
    {
        using var game = new TestGame(alice: new TestSeat(Deck: ["Forest", "Forest"]));
        var source = game.Place(game.Alice, new Artifact("Duration source", "{1}"));
        var target = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        source.AddAbility(new MayRemainTappedAbility(source));
        (await game.ActivateAsync(game.Alice, AddBoost(game.Game, game.Alice, source, all: true))).Should().BeTrue();
        await game.ResolveAsync();
        Fx.Tap(target, game.Alice);
        game.Services.Effects.Register(RuleEffects.PreventUntapWhile(target, source, game.Alice, WhileTapped));
        game.Script(game.Alice).QueueYesNo(keepTapped);
        await game.RunTurnAsync(game.Alice);
        source.IsTapped.Should().Be(keepTapped);
        target.IsTapped.Should().BeTrue("untaps for this step were decided while the source was still tapped");
        target.GetEffectivePower().Should().Be(keepTapped ? 3 : 2);
        target.HasEffectiveKeyword("Flying").Should().Be(keepTapped);

        game.Script(game.Alice).QueueYesNo(false);
        await game.RunTurnAsync(game.Alice, turn: 3);
        target.IsTapped.Should().Be(keepTapped);
        target.GetEffectivePower().Should().Be(2);
    }

    [Fact]
    public async Task AStunCounterPreventsTheUntapAndKeepsTheDuration()
    {
        using var game = new TestGame();
        var source = game.Place(game.Alice, new Artifact("Duration source", "{1}"));
        var target = (Permanent)game.Place(game.Bob, "Grizzly Bears");
        (await game.ActivateAsync(game.Alice, AddBoost(game.Game, game.Alice, source, all: true))).Should().BeTrue();
        await game.ResolveAsync();

        source.Counters.Add(CounterType.Stun);
        Fx.Untap(source).Should().BeFalse();
        target.GetEffectivePower().Should().Be(3);
        Fx.Untap(source).Should().BeTrue();
        target.GetEffectivePower().Should().Be(2);
    }

    [Fact]
    public void AffectedObjectCanSupplyTheTappedCondition()
    {
        using var game = new TestGame();
        var source = game.Place(game.Alice, new Artifact("Duration source", "{1}"));
        var target = (Permanent)game.Place(game.Bob, "Grizzly Bears");
        Fx.Tap(target, game.Alice);
        var duration = new DurationDef.Conditional(Seq.Of(new DurationCondition(DurationObject.Affected, DurationState.Tapped)));
        game.Services.Effects.Register(ControlEffects.GainWhile(target, game.Alice, source, duration));
        game.Leave(source, ZoneType.Exile);
        target.Controller.Should().BeSameAs(game.Alice);
        Fx.Untap(target);
        target.Controller.Should().BeSameAs(game.Bob);
    }

    [Fact]
    public void AComparisonUsesLayeredPowerAndEndsTheControlEffectPermanently()
    {
        using var game = new TestGame();
        var source = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        var target = (Permanent)game.Place(game.Bob, "Grizzly Bears");
        Fx.Tap(source, game.Alice);
        var duration = new DurationDef.Conditional(Seq.Of(Tapped,
            new DurationCondition(DurationObject.Affected, DurationState.PowerAtMostOther)));
        game.Services.Effects.Register(ControlEffects.GainWhile(target, game.Alice, source, duration));
        target.Controller.Should().BeSameAs(game.Alice);

        var pump = PtEffects.PumpUntilEndOfTurn(target, 1, 0);
        game.Services.Effects.Register(pump);
        target.Controller.Should().BeSameAs(game.Bob);
        game.Services.Effects.Unregister(pump);
        target.GetEffectivePower().Should().Be(2);
        target.Controller.Should().BeSameAs(game.Bob);

        game.Services.Effects.Register(ControlEffects.GainWhile(target, game.Alice, source, duration));
        game.Leave(source, ZoneType.Exile);
        target.Controller.Should().BeSameAs(game.Bob);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PumpingBothCreaturesTogetherPreservesTheirPowerComparison(bool sourceInFirstSeat)
    {
        using var game = new TestGame(carol: new TestSeat());
        var you = sourceInFirstSeat ? game.Alice : game.Bob;
        var target = (Permanent)game.Place(game.Carol, "Grizzly Bears");
        var source = (Permanent)game.Place(you, "Grizzly Bears");
        var artifact = game.Place(you, new Artifact("Group boost", "{1}"));
        var duration = new DurationDef.Conditional(Seq.Of(
            new DurationCondition(DurationObject.Affected, DurationState.PowerAtMostOther)));
        var receiving = sourceInFirstSeat ? game.Bob : game.Alice;
        game.Services.Effects.Register(ControlEffects.GainWhile(target, receiving, source, duration));
        target.Controller.Should().BeSameAs(receiving);

        (await game.ActivateAsync(you, AddBoost(game.Game, you, artifact, all: true))).Should().BeTrue();
        await game.ResolveAsync();
        source.GetEffectivePower().Should().Be(3);
        target.GetEffectivePower().Should().Be(3);
        target.Controller.Should().BeSameAs(receiving, "both powers increased in the same instruction");
    }

    private static DurationDef.Conditional WhileNoStronger => new(Seq.Of(
        new DurationCondition(DurationObject.Affected, DurationState.PowerAtMostOther)));

    [Fact]
    public async Task EntryTriggerBelongsToTheWardenControllerAfterTheSimultaneousMove()
    {
        using var game = new TestGame();
        var keeper = game.Place(game.Alice, new Artifact("Keeper", "{1}"));
        var warden = (Permanent)game.Place(game.Bob, "Soul Warden");
        var entrant = game.Place(game.Alice, "Grizzly Bears", ZoneType.Hand);
        game.Services.Effects.Register(ControlEffects.GainWhileOnBattlefield(warden, game.Alice, keeper));
        warden.Controller.Should().BeSameAs(game.Alice);

        game.Services.Zones.MoveCardsTo([
            new(keeper, ZoneType.Hand, game.Alice),
            new(entrant, ZoneType.Battlefield, game.Alice),
        ]);
        await game.ResolveAsync();

        warden.Controller.Should().BeSameAs(game.Bob);
        (game.Alice.LifeTotal, game.Bob.LifeTotal).Should().Be((20, 21),
            "the Warden checks for the entrant after the keeper leaves (CR 603.10)");
    }

    [Fact]
    public async Task DeathAndEntryInOneAwaitedMoveUseOppositeSidesOfTheControlExpiry()
    {
        using var game = new TestGame(carol: new TestSeat());
        var keeper = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        var celebrant = (Permanent)game.Place(game.Bob, "Cruel Celebrant");
        var warden = (Permanent)game.Place(game.Carol, "Soul Warden");
        var entrant = game.Place(game.Bob, "Ornithopter", ZoneType.Hand);
        foreach (var watcher in new[] { celebrant, warden })
            game.Services.Effects.Register(ControlEffects.GainWhileOnBattlefield(watcher, game.Alice, keeper));

        await game.Services.Zones.MoveCardsToAsync([
            new(entrant, ZoneType.Battlefield, game.Bob),
            new(keeper, ZoneType.Graveyard),
        ], ResolutionContext.For(game.Alice, null, null, chosenTargets: null));
        celebrant.Controller.Should().BeSameAs(game.Bob);
        warden.Controller.Should().BeSameAs(game.Carol);
        await game.ResolveAsync();

        (game.Alice.LifeTotal, game.Bob.LifeTotal, game.Carol.LifeTotal).Should().Be((21, 19, 20),
            "Alice controls the death trigger (CR 603.10a) and Carol controls the entry trigger (CR 603.3a)");
    }

    [Fact]
    public async Task BothWitherCountersApplyBeforeTheFightCanEndTheToughnessBonus()
    {
        using var game = new TestGame();
        var first = game.Place(game.Alice, new Creature("First", "{2}", 2, 4));
        var second = game.Place(game.Bob, new Creature("Second", "{2}", 2, 4));
        first.AddAbility(new KeywordAbility("Wither", first, game.Alice));
        second.AddAbility(new KeywordAbility("Wither", second, game.Bob));
        game.Services.Effects.Register(PtEffects.Pump(first, 0, 1, WhileNoStronger, second, game.Alice));

        var card = new CardEntity { OracleText = "Choose target creature you control and target creature you don't control. Then those creatures fight each other." };
        var spell = new CardData.SpellTemplates.Templates.Damage.ChooseAndFightTemplate().TryBind(
            new CardData.SpellTemplates.SpellBindContext(card, game.Alice, value => value, game.Services.Effects, game.Services.Stack))!;
        var chosen = new Game.ChosenSpellParams(null, null, [[first], [second]], Payments.PaymentPlan.Empty);
        game.PushSpell(game.Alice, new Sorcery("Fight", "{G}"), spell.EffectFactory(chosen).Single());
        await game.ResolveAsync();

        (first.GetEffectivePower(), second.GetEffectivePower()).Should().Be((0, 0));
        first.GetEffectiveToughness().Should().Be(3, "both creatures dealt their damage together (CR 702.90b)");
    }

    [Theory]
    [InlineData("Char", 8, 7)]
    [InlineData("Arc Trail", 9, 5)]
    public async Task OneDamageInstructionKeepsBothShadowsInTheSameComparison(string name, int life, int finalPower)
    {
        using var game = new TestGame(alice: new TestSeat(Life: life), bob: new TestSeat(Life: 10));
        var source = (Creature)game.Place(game.Alice, "Death's Shadow");
        var target = (Creature)game.Place(game.Bob, "Death's Shadow");
        game.Services.Effects.Register(PtEffects.Pump(target, 0, 1, WhileNoStronger, source, game.Alice));
        target.GetEffectiveToughness().Should().Be(4);

        if (name == "Char")
        {
            var burn = CardData.Factories.CharFactory.Create(game.Alice);
            var spell = CardData.Factories.CharFactory.BuildSpellDefinition(game.Alice, target => target);
            var chosen = new Game.ChosenSpellParams(null, null, [[game.Bob]], Payments.PaymentPlan.Empty);
            game.PushSpell(game.Alice, burn, spell.EffectFactory(chosen).Single());
        }
        else
        {
            var burn = game.Place(game.Alice, name, ZoneType.Hand);
            game.AddMana(game.Alice, "1R");
            (await game.CastAsync(game.Alice, burn, game.Bob, game.Alice)).Should().BeTrue();
        }
        await game.ResolveAsync();

        target.GetEffectivePower().Should().Be(finalPower);
        source.GetEffectivePower().Should().Be(finalPower);
        target.GetEffectiveToughness().Should().Be(finalPower + 1, "the spell deals its two damage amounts simultaneously");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AllComparisonsReadTheSameBoardBeforeAnyPumpEnds(bool pumpFirst)
    {
        using var game = new TestGame();
        var ruler = game.Place(game.Alice, new Creature("Ruler", "{2}", 3, 3));
        var target = (Permanent)game.Place(game.Bob, "Grizzly Bears");
        var pump = PtEffects.Pump(target, 1, 0, WhileNoStronger, ruler, game.Alice);
        var control = ControlEffects.GainWhile(target, game.Alice, ruler, WhileNoStronger);
        var layers = game.Services.Effects;
        layers.Register(pumpFirst ? pump : control);
        layers.Register(pumpFirst ? control : pump);
        target.GetEffectivePower().Should().Be(3);
        target.Controller.Should().BeSameAs(game.Alice);

        layers.Register(PtEffects.PumpUntilEndOfTurn(ruler, -1, 0));
        target.GetEffectivePower().Should().Be(2);
        target.Controller.Should().BeSameAs(game.Bob, "both conditions failed at 3 > 2");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EndingTheSourcesPumpCausesAnotherExpiry(bool simulate)
    {
        using var game = new TestGame();
        var ruler = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        var target = (Permanent)game.Place(game.Bob, "Grizzly Bears");
        var sensor = game.Place(game.Alice, new Creature("Sensor", "{2}", 3, 3));
        var layers = game.Services.Effects;
        layers.Register(PtEffects.Pump(ruler, 1, 0, WhileNoStronger, sensor, game.Alice));
        layers.Register(PtEffects.Pump(target, 1, 0, WhileNoStronger, ruler, game.Alice));
        layers.Register(ControlEffects.GainWhile(target, game.Alice, ruler, WhileNoStronger));
        target.Controller.Should().BeSameAs(game.Alice);
        var copy = simulate ? GameStateCloner.Clone(game.Players) : null;
        if (copy != null)
        {
            layers = copy.Effects!;
            target = (Permanent)copy.CardMap[target.InstanceId];
            ruler = (Permanent)copy.CardMap[ruler.InstanceId];
            sensor = (Creature)copy.CardMap[sensor.InstanceId];
        }
        layers.Register(PtEffects.PumpUntilEndOfTurn(sensor, -1, 0));
        ruler.GetEffectivePower().Should().Be(2);
        target.GetEffectivePower().Should().Be(2);
        target.Controller.Should().BeSameAs(copy?.PlayerFor(game.Bob) ?? game.Bob, "losing the pump caused the second expiry");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ProliferatingBothPermanentsPreservesControl(bool simulate)
    {
        using var game = new TestGame();
        var ruler = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        var target = (Permanent)game.Place(game.Bob, "Grizzly Bears");
        Services.CountersService.Add(ruler, CounterType.PlusOnePlusOne);
        Services.CountersService.Add(target, CounterType.PlusOnePlusOne);
        game.Services.Effects.Register(ControlEffects.GainWhile(target, game.Alice, ruler, WhileNoStronger));
        var copy = simulate ? GameStateCloner.Clone(game.Players) : null;
        var first = copy == null ? target : (Permanent)copy.CardMap[target.InstanceId];
        var second = copy == null ? ruler : (Permanent)copy.CardMap[ruler.InstanceId];
        Proliferate.Apply([first, second], null);
        first.GetEffectivePower().Should().Be(4);
        second.GetEffectivePower().Should().Be(4);
        first.Controller.Should().BeSameAs(second.Controller);
        if (simulate) target.GetEffectivePower().Should().Be(3);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GroupUntapFinishesBothUntapsBeforeTheControlDurationEnds(bool replaceTargetsUntap)
    {
        using var game = new TestGame();
        var source = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        var target = (Permanent)game.Place(game.Bob, "Grizzly Bears");
        Fx.Tap(source, game.Alice);
        Fx.Tap(target, game.Bob);
        if (replaceTargetsUntap) Services.CountersService.Add(target, CounterType.Stun);
        game.Services.Effects.Register(ControlEffects.GainWhile(target, game.Alice, source, WhileTapped));
        // CR 603.3a, 603.10. The trigger sees the controller after this group,
        // including when removing a stun counter replaces one of its untaps.
        ITriggerCondition condition = replaceTargetsUntap
            ? new EventTriggerCondition<Events.CountersRemovedEvent>((e, _) => e.Target == target)
            : new EventTriggerCondition<Domain.DomainEvents.PermanentUntappedEvent>((e, _) => e.Permanent == target);
        Player? triggeredFor = null;
        var trigger = new TriggeredAbility(target, game.Bob, condition,
            effects: [Effect.WithContext("Remember the trigger's controller", rc => triggeredFor = rc.Controller)]);
        game.Services.Triggers.RegisterTriggeredAbility(trigger);
        bool? targetTappedAtExpiry = null;
        game.Services.EventBus.Subscribe<Events.ContinuousEffectRemovedEvent>(_ => targetTappedAtExpiry = target.IsTapped);
        var spell = new CardData.SpellTemplates.Templates.Misc.UntapAllYourCreaturesTemplate().TryBind(
            new CardData.SpellTemplates.SpellBindContext(new CardEntity { OracleText = "Untap all creatures you control." },
                game.Alice, value => value, game.Services.Effects, game.Services.Stack))!;
        var instruction = spell.EffectFactory(new Game.ChosenSpellParams(null, null, [], Payments.PaymentPlan.Empty)).Single();
        game.PushSpell(game.Alice, new Sorcery("Untap creatures", "{G}"), instruction);
        await game.ResolveAsync();
        targetTappedAtExpiry.Should().Be(replaceTargetsUntap);
        target.Controller.Should().BeSameAs(game.Bob);
        triggeredFor.Should().BeSameAs(game.Bob, "the control duration ended in the event that triggered the ability");
    }

    [Fact]
    public async Task SeparatePumpsInOneAbilityDoEndControlBetweenInstructions()
    {
        using var game = new TestGame();
        var source = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        var target = (Permanent)game.Place(game.Bob, "Grizzly Bears");
        game.Services.Effects.Register(ControlEffects.GainWhile(target, game.Alice, source, WhileNoStronger));
        var one = new QuantityDef.Fixed(1);
        var steps = new EffectDef.Sequence(Seq.Of(
            EffectDef.Pump(new Affected.Target(0), one, one),
            EffectDef.Pump(new Affected.ThisObject(), one, one)));
        var activation = new ActivatedAbilityDef(Seq<CostDef>.Empty, Seq.Of(TargetSpec.Target("target creature")),
            steps, TimingDef.AnyTime);
        activation.Materialize(new FrameBuildContext(source, new CardBuildContext(game.Alice, null, game.Services), 0));
        (await game.ActivateAsync(game.Alice, source.Abilities.OfType<IActivatedAbility>().Single(), target)).Should().BeTrue();
        await game.ResolveAsync();
        target.GetEffectivePower().Should().Be(3);
        source.GetEffectivePower().Should().Be(3);
        target.Controller.Should().BeSameAs(game.Bob);
    }

    [Fact]
    public async Task SimulatedGameObservesItsOwnSourceAndAffectedObject()
    {
        using var game = new TestGame();
        var source = game.Place(game.Alice, new Artifact("Duration source", "{1}"));
        var target = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        (await game.ActivateAsync(game.Alice, AddBoost(game.Game, game.Alice, source, all: true))).Should().BeTrue();
        await game.ResolveAsync();

        var copied = GameStateCloner.Clone(game.Players);
        var copiedTarget = (Permanent)copied.CardMap[target.InstanceId];
        copiedTarget.GetEffectivePower().Should().Be(3);
        Fx.Untap((Permanent)copied.CardMap[source.InstanceId]);
        copiedTarget.GetEffectivePower().Should().Be(2);
        target.GetEffectivePower().Should().Be(3);

        Fx.Untap(source);
        var afterExpiry = GameStateCloner.Clone(game.Players);
        Fx.Tap((Permanent)afterExpiry.CardMap[source.InstanceId], afterExpiry.Players[0]);
        var afterTarget = (Permanent)afterExpiry.CardMap[target.InstanceId];
        afterTarget.GetEffectivePower().Should().Be(2);
        afterTarget.HasEffectiveKeyword("Flying").Should().BeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RestoreReplaysTheLiveOrExpiredDuration(bool expireBeforeSave)
    {
        static GameFacade Position()
        {
            var facade = LiveTable.Create(new Seat(), new Seat()).Facade;
            var player = facade.Seats[0];
            var source = new Creature("Duration source", "{1}", 2, 2);
            facade.Place(player, source, ZoneType.Battlefield);
            var other = facade.Seats[1];
            var ruler = new Creature("Comparison source", "{2}", 2, 2);
            var target = new Creature("Borrowed creature", "{2}", 2, 2);
            facade.Place(other, ruler, ZoneType.Battlefield);
            facade.Place(other, target, ZoneType.Battlefield);
            player.Game!.Services.Effects.Register(ControlEffects.GainWhile(target, player, ruler, WhileNoStronger));
            AddBoost(player.Game, player, source, all: true);
            source.AddAbility(new ActivatedAbility(source, player,
                effects: [new Effect("Untap this creature", () => Fx.Untap(source))],
                canActivateCheck: () => source.IsTapped));
            return facade;
        }

        using var game = Position();
        var prompts = Channel.CreateUnbounded<PromptDto>();
        using var subscription = game.SubscribePrompts(p => prompts.Writer.TryWrite(p));
        await game.StartFullGameAsync(firstPlayerSlot: 0, rng: new GameRandom(19)).WaitAsync(HangGuard.Bound);
        var source = game.Seats[0].Zones.Battlefield.GetCards().OfType<Permanent>().Single(c => c.Name == "Duration source");
        var activated = false;
        var untapActivated = false;
        while (true)
        {
            var prompt = await prompts.Reader.ReadAsync().AsTask().WaitAsync(HangGuard.Bound);
            if (expireBeforeSave ? untapActivated && !source.IsTapped : source.GetEffectivePower() == 3) break;
            GameCommand command;
            if (prompt.ExpectedKinds.Contains(nameof(MulliganCommand))) command = new MulliganCommand(true);
            else if (!activated && prompt.LegalActions?.ActivatableAbilities.FirstOrDefault(a => a.PermanentInstanceId == source.InstanceId) is { } offer)
            {
                activated = true;
                command = new ActivateAbilityCommand(offer.PermanentInstanceId, offer.AbilityId);
            }
            else if (expireBeforeSave && !untapActivated && source.GetEffectivePower() == 3
                && prompt.LegalActions?.ActivatableAbilities.FirstOrDefault(a => a.PermanentInstanceId == source.InstanceId) is { } untap)
            {
                untapActivated = true;
                command = new ActivateAbilityCommand(untap.PermanentInstanceId, untap.AbilityId);
            }
            else command = new PassPriorityCommand();
            await game.SubmitAsync(command with { PlayerId = prompt.PlayerId }).WaitAsync(HangGuard.Bound);
        }

        var snapshot = JsonSerializer.Deserialize<GameSnapshot>(JsonSerializer.Serialize(game.SaveSnapshot()))!;
        using var restored = await GameFacade.FromSnapshot(snapshot, Position).WaitAsync(HangGuard.Bound);
        restored.Seats[0].Zones.Battlefield.GetCards().Should().Contain(c => c.Name == "Borrowed creature",
            "replaying the group pump preserves the power comparison, including after the pump expires");
        var restoredSource = restored.Seats[0].Zones.Battlefield.GetCards().OfType<Permanent>().Single(c => c.Name == "Duration source");
        restoredSource.IsTapped.Should().Be(!expireBeforeSave);
        if (expireBeforeSave)
        {
            Fx.Tap(restoredSource, restored.Seats[0]);
        }
        else
        {
            restoredSource.GetEffectivePower().Should().Be(3);
            Fx.Untap(restoredSource);
        }
        restoredSource.GetEffectivePower().Should().Be(2);
        restoredSource.HasEffectiveKeyword("Flying").Should().BeFalse();
    }
}
