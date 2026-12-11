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
            AddBoost(player.Game!, player, source);
            source.AddAbility(new ActivatedAbility(source, player,
                effects: [new Effect("Untap this creature", () => Fx.Untap(source))],
                canActivateCheck: () => source.IsTapped));
            return facade;
        }

        using var game = Position();
        var prompts = Channel.CreateUnbounded<PromptDto>();
        using var subscription = game.SubscribePrompts(p => prompts.Writer.TryWrite(p));
        await game.StartFullGameAsync(firstPlayerSlot: 0, rng: new GameRandom(19)).WaitAsync(HangGuard.Bound);
        var source = game.Seats[0].Zones.Battlefield.GetCards().OfType<Permanent>().Single();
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
        var restoredSource = restored.Seats[0].Zones.Battlefield.GetCards().OfType<Permanent>().Single();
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
