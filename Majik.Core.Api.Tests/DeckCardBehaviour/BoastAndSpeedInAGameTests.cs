using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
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
        game.Game.Combat!.PutAttacking(copy, Majik.Core.Combat.AttackTarget.Player(game.Bob));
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
        var activation = DeclaredMaxSpeedActivations(source).Single();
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
    public async Task ACopyWithStartYourEnginesStartsItsControllersSpeed()
    {
        using var game = new TestGame();
        var source = (Permanent)game.Place(game.Alice, "Amonkhet Raceway");
        var copy = game.Place(game.Bob, new Creature("Copier", "", 1, 2));
        CopyEffects.RegisterCopy(game.Services.Effects, copy, source);
        copy.HasEffectiveKeyword(SpeedRules.Start).Should().BeTrue();
        game.Bob.Speed.Should().Be(0);

        await game.ResolveAsync();
        game.Bob.Speed.Should().Be(1);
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
        var ability = DeclaredMaxSpeedActivations(source).Single();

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

    [Theory]
    [InlineData(3, 1, true)]
    [InlineData(4, -1, false)]
    public void GraveyardGrantFollowsSpeedInAForkWithAnEmptyBattlefield(int initial, int change, bool expected)
    {
        using var game = new TestGame();
        var surveyor = game.Place(game.Alice, "Goblin Surveyor", ZoneType.Graveyard);
        SpeedRules.Change(game.Alice, initial);
        var fork = Majik.Core.Simulation.SandboxGame.From(game.Players, new Majik.Core.Random.GameRandom(1),
            _ => new ScriptedAgent(), game.Services.Stack, game.Services.TurnState);
        using (fork.Game.EnterScope())
        {
            var owner = fork.State.PlayerFor(game.Alice);
            var copied = owner.Zones.Graveyard.CardsView.Single(c => c.InstanceId == surveyor.InstanceId);
            SpeedRules.Change(owner, change);
            copied.Abilities.OfType<ActivatedAbility>().Any().Should().Be(expected);
        }
        surveyor.Abilities.OfType<ActivatedAbility>().Any().Should().Be(!expected);
    }

    [Fact]
    public void BecomingACopyHidesTheOriginalMaxSpeedParagraph()
    {
        using var game = new TestGame();
        var raceway = (Permanent)game.Place(game.Alice, "Amonkhet Raceway");
        var bears = (Permanent)game.Place(game.Bob, "Grizzly Bears");
        var printed = raceway.Abilities.OfType<ConditionalSelfGrant>().Single();
        CopyEffects.RegisterCopy(game.Services.Effects, raceway, bears);
        raceway.Abilities.Should().NotContain(printed);
    }

    [Fact]
    public void RestoredMaxSpeedTriggerSeesTheNextEventBeforePriority()
    {
        using var game = new TestGame();
        var source = game.Place(game.Alice, new Creature("Trigger bearer", "", 1, 2));
        var trigger = new TriggeredAbility(source, game.Alice, Triggers.OnStepBegin(game.Alice, StepStateType.Upkeep));
        source.AddAbility(SpeedRules.Grant(trigger));
        SpeedRules.Change(game.Alice, 4);
        var loss = AbilityEffects.LoseAll(source);
        game.Services.Effects.Register(loss);
        source.Abilities.Contains(trigger).Should().BeFalse();
        game.Services.Effects.Unregister(loss);
        game.Services.Triggers.EvaluateTriggers(new Majik.Core.Events.StepStartedEvent(StepStateType.Upkeep, game.Alice));
        game.Services.Triggers.PendingCount.Should().Be(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AMaxSpeedFiringSurvivesTheEndOfTheGrant(bool onStack)
    {
        using var game = new TestGame();
        var source = game.Place(game.Alice, new Creature("Trigger bearer", "", 1, 2));
        var context = new FrameBuildContext(source, new Majik.Core.CardData.CardBuildContext(game.Alice, null, game.Services), 0);
        new MaxSpeedDef(new ControllerStepDef(StepStateType.Upkeep, new EffectDef.ModifyPt(new Affected.ThisObject(),
            new QuantityDef.Fixed(2), new QuantityDef.Fixed(0), DurationDef.UntilEndOfTurn))).Materialize(context);
        SpeedRules.Change(game.Alice, 4);
        game.Services.Triggers.EvaluateTriggers(new Majik.Core.Events.StepStartedEvent(StepStateType.Upkeep, game.Alice));
        game.Services.Triggers.PendingCount.Should().Be(1);
        if (onStack) game.Services.Triggers.PutPendingTriggersOnStack(game.Alice);
        SpeedRules.Change(game.Alice, -1);
        source.Abilities.OfType<TriggeredAbility>().Should().BeEmpty();

        // #5533 covers reconstructing card abilities already on the stack.
        if (!onStack)
        {
            var fork = Majik.Core.Simulation.SandboxGame.From(game.Players, new Majik.Core.Random.GameRandom(1),
                _ => new ScriptedAgent(), game.Services.Stack, game.Services.TurnState);
            using (fork.Game.EnterScope())
            {
                var alice = fork.State.PlayerFor(game.Alice);
                var copiedSource = (Creature)fork.State.CardMap[source.InstanceId];
                copiedSource.Abilities.OfType<TriggeredAbility>().Should().BeEmpty();
                fork.Game.Services.Triggers.PutPendingTriggersOnStack(alice);
                var firing = fork.Game.Services.Stack.GetAll().Should().ContainSingle().Which
                    .Should().BeOfType<TriggeredAbility>().Which;
                firing.Controller.Should().BeSameAs(alice);
                firing.Source.Should().BeSameAs(copiedSource);
                firing.SourceObject.Should().Be(source.Ref);
                await fork.Game.Services.Resolver.ResolveTopAsync(fork.Game.Services.Stack);
                copiedSource.GetEffectivePower().Should().Be(3);
            }
        }
        source.GetEffectivePower().Should().Be(1);
        await game.ResolveAsync();
        source.GetEffectivePower().Should().Be(3);
    }

    [Fact]
    public void AnExpiredCopyCanNoLongerActivateItsGrantedManaAbility()
    {
        using var game = new TestGame();
        var land = (Permanent)game.Place(game.Alice, "Muraganda Raceway");
        var copy = (Permanent)game.Place(game.Alice, "Forest");
        var effect = CopyEffects.RegisterCopy(game.Services.Effects, copy, land);
        SpeedRules.Change(game.Alice, 4);
        var mana = copy.Abilities.OfType<ConditionalSelfGrant>().Select(grant => grant.Ability).OfType<IManaAbility>().Single();
        mana.CanActivate().Should().BeTrue();
        game.Services.Effects.Unregister(effect);
        mana.CanActivate().Should().BeFalse();
    }

    [Fact]
    public void CopyingBearsRemovesMaxSpeedFromBothKeywordViews()
    {
        using var game = new TestGame();
        var source = (Permanent)game.Place(game.Alice, "Amonkhet Raceway");
        var bears = (Permanent)game.Place(game.Bob, "Grizzly Bears");
        source.HasEffectiveKeyword(SpeedRules.MaxSpeed).Should().BeTrue();
        source.Abilities.Select(KeywordAbility.NameOf).Should().Contain(SpeedRules.MaxSpeed);
        CopyEffects.RegisterCopy(game.Services.Effects, source, bears);
        source.HasEffectiveKeyword(SpeedRules.MaxSpeed).Should().BeFalse();
        source.Abilities.Select(KeywordAbility.NameOf).Should().NotContain(SpeedRules.MaxSpeed);
    }

    [Fact]
    public void RacewayHasOnePrintedMaxSpeedAbility()
    {
        using var game = new TestGame();
        var source = (Permanent)game.Place(game.Alice, "Amonkhet Raceway");
        var copy = (Permanent)game.Place(game.Bob, "Grizzly Bears");
        Check(source);
        CopyEffects.RegisterCopy(game.Services.Effects, copy, source);
        Check(copy);

        static void Check(Permanent bearer)
        {
            bearer.Abilities.Where(a => KeywordAbility.NameOf(a) == SpeedRules.MaxSpeed)
                .Should().ContainSingle("the printed line is one static ability")
                .Which.Should().BeOfType<ConditionalSelfGrant>();
            bearer.HasEffectiveKeyword(SpeedRules.MaxSpeed).Should().BeTrue();
        }
    }

    [Theory]
    [InlineData("Endrider Catalyzer", ZoneType.Battlefield, "{T}: Add {R}{R}.")]
    [InlineData("Lightwheel Enhancements", ZoneType.Graveyard, "You may cast this card from your graveyard.")]
    public void SnapshotShowsTheChildsRulesTextWhenGranted(string name, ZoneType zone, string text)
    {
        using var game = new TestGame();
        var source = game.Place(game.Alice, name, zone);
        bool Shown() => StateSnapshotter.SnapshotCard(source, game.Alice).Abilities.Any(a => a.Description == text);
        Shown().Should().BeFalse();
        SpeedRules.Change(game.Alice, 4);
        Shown().Should().BeTrue();
        SpeedRules.Change(game.Alice, -1);
        Shown().Should().BeFalse();
    }

    [Fact]
    public void SnapshotDescribesThePrintedGrantAtBothSpeeds()
    {
        using var game = new TestGame();
        var raceway = game.Place(game.Alice, "Amonkhet Raceway");
        const string text = "Max speed — {T}: Target creature gains haste until end of turn.";
        Check(false);
        SpeedRules.Change(game.Alice, 4);
        Check(true);

        void Check(bool active)
        {
            var snapshot = StateSnapshotter.SnapshotCard(raceway, game.Alice);
            snapshot.Abilities.Should().ContainSingle(a => a.Kind == "Static" && a.Description == text);
            snapshot.Abilities.Should().Match(abilities => abilities.Any(a =>
                a.Kind == "Activated" && a.Description == "{T}: Target creature gains haste until end of turn.") == active);
        }
    }

    [Fact]
    public async Task ReversingLifePaidForAnIllegalActivationRestoresTheSpeedTrigger()
    {
        using var game = new TestGame();
        game.Place(game.Alice, "Amonkhet Raceway");
        await game.ResolveAsync();
        var bearer = game.Place(game.Bob, new Creature("Bearer", "", 2, 2));
        var payment = game.Place(game.Bob, new Creature("Payment", "", 1, 1));
        payment.ClearSummoningSickness();
        var ability = new ActivatedAbility(bearer, game.Bob,
            costs: [AdditionalCost.PayLife(1), AdditionalCost.Sacrifice(payment), AdditionalCost.Tap(payment)]);
        bearer.AddAbility(ability);
        (await game.ActivateAsync(game.Bob, ability)).Should().BeFalse();
        game.Bob.LifeTotal.Should().Be(20);
        game.Services.Triggers.PendingCount.Should().Be(0);
        game.Bob.LoseLife(1);
        await game.ResolveAsync();
        game.Alice.Speed.Should().Be(2, "the reversed life payment cannot use up the turn's trigger");
    }

    [Theory]
    [InlineData("Glitch Ghost Surveyor")]
    [InlineData("Goblin Surveyor")]
    [InlineData("Leonin Surveyor")]
    [InlineData("Loxodon Surveyor")]
    [InlineData("Mutant Surveyor")]
    public async Task SurveyorExilesItselfAtMaxSpeedAndDrawsEvenIfSpeedFalls(string name)
    {
        using var game = new TestGame();
        var surveyor = game.Place(game.Alice, name, ZoneType.Graveyard);
        var draw = game.Place(game.Alice, "Forest", ZoneType.Library);
        game.AddMana(game.Alice, "{3}");
        var ability = DeclaredMaxSpeedActivations(surveyor)
            .Should().ContainSingle(a => a.ActivatedFrom == ZoneType.Graveyard).Which;
        surveyor.Abilities.Should().NotContain(ability);
        (await game.ActivateAsync(game.Alice, ability)).Should().BeFalse();

        SpeedRules.Change(game.Alice, 4);
        surveyor.Abilities.Should().Contain(ability);
        (await game.ActivateAsync(game.Alice, ability)).Should().BeTrue();
        surveyor.Zone.Should().Be(ZoneType.Exile);
        SpeedRules.Change(game.Alice, -1);
        await game.ResolveAsync();
        draw.Zone.Should().Be(ZoneType.Hand, "an activation on the stack is independent of its source (CR 113.7a)");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ForkRetainsTheSpeedIncreaseThatAlreadyTriggered(bool onStack)
    {
        using var game = new TestGame();
        game.Place(game.Alice, "Amonkhet Raceway");
        await game.ResolveAsync();
        game.Bob.LoseLife(1);
        game.Services.Triggers.PendingCount.Should().Be(1);
        if (onStack) game.Services.Triggers.PutPendingTriggersOnStack(game.Alice);

        var fork = Majik.Core.Simulation.SandboxGame.From(game.Players, new Majik.Core.Random.GameRandom(1),
            _ => new ScriptedAgent(), game.Services.Stack, game.Services.TurnState);
        var copy = fork.State.PlayerFor(game.Alice);
        copy.Speed.Should().Be(game.Alice.Speed);
        copy.LastSpeedTriggerTurn.Should().Be(game.Game.TurnNumber);
        fork.Game.Services.Triggers.PendingCount.Should().Be(game.Services.Triggers.PendingCount);
        fork.Game.Services.Stack.GetAll().Should().HaveCount(game.Services.Stack.GetAll().Count());
        fork.State.Stack!.GetEntryIds().Should().Equal(game.Services.Stack.GetEntryIds());
        using (fork.Game.EnterScope())
        {
            fork.Game.Services.Triggers.PutPendingTriggersOnStack(copy);
            await fork.Game.Services.Resolver.ResolveTopAsync(fork.Game.Services.Stack);
        }
        copy.Speed.Should().Be(2);
        game.Alice.Speed.Should().Be(1);
        await game.ResolveAsync();
        game.Alice.Speed.Should().Be(2);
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

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public Task CauldronCannotGrantTheBattlefieldOnlyManaAbilityOfAnExiledCatalyzer(int speed) =>
        CauldronOmitsAConditionalManaAbilityInExile("Endrider Catalyzer", speed);

    [Fact]
    public Task CauldronCannotGrantTheManaAbilityFromAnExiledTreespeakersLevelBand() =>
        CauldronOmitsAConditionalManaAbilityInExile("Joraga Treespeaker", speed: 0);

    private static async Task CauldronOmitsAConditionalManaAbilityInExile(string name, int speed)
    {
        var table = LiveTable.Create(new Seat(Battlefield: ["Agatha's Soul Cauldron", "Grizzly Bears"],
            Graveyard: [name]), new Seat());
        using var facade = table.Facade;
        SpeedRules.Change(table.Alice, speed);
        var cauldron = table.In(table.Alice, ZoneType.Battlefield, "Agatha's Soul Cauldron");
        var exiled = table.In(table.Alice, ZoneType.Graveyard, name);
        var bears = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Grizzly Bears");
        table.TargetOrder.Enqueue(exiled.InstanceId);
        table.PreferTargets.Add(bears.InstanceId);
        var ability = cauldron.Abilities.OfType<ActivatedAbility>().Single();
        await table.RunAsync(table.InMain(() => new ActivateAbilityCommand(cauldron.InstanceId, ability.Id)));
        table.Problems.Should().BeEmpty();
        exiled.Zone.Should().Be(ZoneType.Exile);
        bears.Counters.Count(Majik.Core.Counters.CounterType.PlusOnePlusOne).Should().Be(1);
        bears.Abilities.OfType<IManaAbility>().Should().BeEmpty("the printed static grant only functions on the battlefield (CR 113.6, 702.178b)");
    }

    [Fact]
    public async Task RefreshingACauldronGrantKeepsItsBoastLimit()
    {
        using var game = new TestGame();
        var pup = game.Place(game.Alice, "Fearless Pup", ZoneType.Exile);
        var bearer = game.Place(game.Alice, new Creature("Bearer", "", 1, 3));
        var cauldron = game.Place(game.Alice, "Agatha's Soul Cauldron");
        LiveAttack.Declare(game.Alice, game.Bob, bearer);
        game.AddMana(game.Alice, "{4}{R}{R}");
        var first = Grant();
        (await game.ActivateAsync(game.Alice, first)).Should().BeTrue();
        await game.ResolveAsync();
        bearer.RemoveAbility(first);
        (await game.ActivateAsync(game.Alice, Grant())).Should().BeFalse("refreshing the same grant keeps the same activation limit");

        ActivatedAbility Grant()
        {
            var ability = Majik.Core.CardData.GrantedActivatedAbilities.For([pup], bearer, game.Alice,
                cauldron, Majik.Core.CardData.EmbeddedCardRepository.Shared.GetByName)
                .OfType<ActivatedAbility>().Single(a => a.IsBoast);
            bearer.AddAbility(ability);
            return ability;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SaveRestoresPlayerSpeedAndTheUsedTriggerForThisTurn(bool orderWithAnotherTrigger)
    {
        List<string> battlefield = ["Mountain", "Amonkhet Raceway", "Muraganda Raceway"];
        if (orderWithAnotherTrigger) battlefield.Add("Exquisite Blood");
        LiveTable Position() => LiveTable.Create(new Seat(Hand: ["Lava Spike"], Battlefield: battlefield.ToArray()), new Seat());
        var table = Position();
        using var facade = table.Facade;
        var spike = table.In(table.Alice, ZoneType.Hand, "Lava Spike");
        table.PreferTargets.Add(table.Bob.Id);
        GameSnapshot? saved = null;
        await table.RunAsync(_ =>
        {
            if (!table.AliceTurn || !table.IsMain) return null;
            if (spike.Zone == ZoneType.Hand) return LiveTable.Cast(spike);
            if (table.Alice.Speed == 2 && table.StackCount == 0) saved ??= facade.SaveSnapshot();
            return null;
        });
        table.Problems.Should().BeEmpty();
        saved.Should().NotBeNull();
        saved!.Log.Any(entry => entry.Command is OrderTriggersCommand).Should().Be(orderWithAnotherTrigger);
        using var restored = await GameFacade.FromSnapshot(saved!, () => Position().Facade).WaitAsync(HangGuard.Bound);
        restored.Alice.Speed.Should().Be(2);
        restored.Alice.LastSpeedTriggerTurn.Should().Be(restored.Alice.Game!.TurnNumber);
        restored.Bob.Speed.Should().Be(0);
    }

    [Fact]
    public void CopyReadsItsOwnControllersSpeedForTheKeywordInBothAbilityViews()
    {
        using var game = new TestGame();
        var source = new Creature("Original", "", 1, 2) { Owner = game.Alice };
        var context = new FrameBuildContext(source, new Majik.Core.CardData.CardBuildContext(game.Alice, null, game.Services), 0);
        new MaxSpeedDef(new PrintedTransformCreatureFaces.PrintedMarker(new("Lifelink", null, null))).Materialize(context);
        game.Place(game.Alice, source);
        var copy = game.Place(game.Bob, new Creature("Copier", "", 1, 2));
        CopyEffects.RegisterCopy(game.Services.Effects, copy, source);
        source.HasEffectiveKeyword("Lifelink").Should().BeFalse();
        Check(false);
        SpeedRules.Change(game.Bob, 4);
        Check(true);
        var loss = AbilityEffects.LoseAll(copy);
        game.Services.Effects.Register(loss);
        Check(false);
        game.Services.Effects.Unregister(loss);
        Check(true);
        SpeedRules.Change(game.Bob, -1);
        Check(false);
        SpeedRules.Change(game.Alice, 4);
        var copyOfCopy = game.Place(game.Bob, new Creature("Second copier", "", 1, 2));
        CopyEffects.RegisterCopy(game.Services.Effects, copyOfCopy, copy);
        source.HasEffectiveKeyword("Lifelink").Should().BeTrue();
        copyOfCopy.HasEffectiveKeyword("Lifelink").Should().BeFalse();
        copy.ChangeController(game.Alice);
        Check(true);
        copy.ChangeController(game.Bob);
        Check(false);

        var token = TokenFactory.CreateCopies(source, game.Alice).Single();
        token.Abilities.OfType<KeywordAbility>().Should().ContainSingle(a => a.Keyword == "Lifelink");
        token.HasEffectiveKeyword("Lifelink").Should().BeTrue();
        token.ChangeController(game.Bob);
        token.HasEffectiveKeyword("Lifelink").Should().BeFalse();

        var fork = Majik.Core.Simulation.SandboxGame.From(game.Players, new Majik.Core.Random.GameRandom(1),
            _ => new ScriptedAgent(), game.Services.Stack, game.Services.TurnState);
        using (fork.Game.EnterScope())
        {
            SpeedRules.Change(fork.State.PlayerFor(game.Bob), 1);
            var forkedCopy = fork.State.PlayerFor(game.Bob).Zones.Battlefield.CardsView
                .OfType<Permanent>().Single(c => c.InstanceId == copy.InstanceId);
            forkedCopy.Abilities.OfType<KeywordAbility>().Should().ContainSingle(a => a.Keyword == "Lifelink");
            forkedCopy.HasEffectiveKeyword("Lifelink").Should().BeTrue();
        }
        Check(false);

        void Check(bool expected)
        {
            copy.Abilities.OfType<KeywordAbility>().Any(a => a.Keyword == "Lifelink").Should().Be(expected);
            copy.HasEffectiveKeyword("Lifelink").Should().Be(expected);
        }
    }

    [Fact]
    public void RemovingOneKeywordChangesBothViewsOfTheSelfGrant()
    {
        using var game = new TestGame();
        var source = game.Place(game.Alice, new Creature("Keyword bearer", "", 2, 2));
        source.AddAbility(SpeedRules.Grant(new KeywordAbility("Lifelink", source, game.Alice)));
        SpeedRules.Change(game.Alice, 4);
        source.Abilities.OfType<KeywordAbility>().Should().ContainSingle();

        var removal = new DefinedEffect(ContinuousEffectDef.Of(Selector.Source,
            new LayerPart.Abilities(AbilityChange.RemoveKeyword("Lifelink"))), Layer.Abilities, source);
        game.Services.Effects.Register(removal);
        source.HasEffectiveKeyword("Lifelink").Should().BeFalse();
        source.Abilities.OfType<KeywordAbility>().Should().BeEmpty();
        game.Services.Effects.Unregister(removal);
        source.Abilities.OfType<KeywordAbility>().Should().ContainSingle();
    }

    [Fact]
    public void ALevelBandSelfGrantChangesTheAbilityListBeforeACharacteristicRead()
    {
        using var game = new TestGame();
        var source = (Permanent)game.Place(game.Alice, "Joraga Treespeaker");
        source.Abilities.OfType<IManaAbility>().Should().BeEmpty();
        source.Counters.Add(Majik.Core.Counters.CounterType.Level, 1);
        source.Abilities.OfType<IManaAbility>().Should().ContainSingle();
        source.Counters.Remove(Majik.Core.Counters.CounterType.Level, 1);
        source.Abilities.OfType<IManaAbility>().Should().BeEmpty();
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

    // Keep the child identity to exercise the validator before the grant gives it to the source.
    private static IEnumerable<ActivatedAbility> DeclaredMaxSpeedActivations(Card source) =>
        source.AbilitiesOfEveryFace.OfType<ConditionalSelfGrant>()
            .Select(grant => grant.Ability).OfType<ActivatedAbility>();
}
