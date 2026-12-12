using System.Threading.Channels;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Simulation;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using Spell = Majik.Core.Spells.Spell;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

[Trait("Category", "DeckCardBehaviour")]
public sealed class AuraLifecycleInAGameTests
{
    [Theory]
    [InlineData("Pacifism")]
    [InlineData("Rancor")]
    public void PlacedAuraFollowsItsBearerAndLeavesNoEffect(string name)
    {
        using var game = new TestGame(carol: new());
        var first = (Permanent)game.Place(game.Bob, "Grizzly Bears");
        var second = (Permanent)game.Place(game.Carol!, "Runeclaw Bear");
        var baselineEffects = game.Services.Effects.EffectCount;
        var aura = (Permanent)game.Enter(game.Alice, name);
        aura.AttachTo(first);
        AssertBearer(first, second);

        aura.AttachTo(second);
        AssertBearer(second, first);
        game.Services.Zones.MoveCard(aura, ZoneType.Battlefield, ZoneType.Exile);
        AssertUnenchanted(first);
        AssertUnenchanted(second);
        game.Services.Effects.EffectCount.Should().Be(baselineEffects);

        void AssertBearer(Permanent enchanted, Permanent other)
        {
            if (name == "Pacifism")
            {
                game.Services.Effects.HasRestriction(enchanted, CombatRestriction.CannotAttack).Should().BeTrue();
                game.Services.Effects.HasRestriction(enchanted, CombatRestriction.CannotBlock).Should().BeTrue();
                game.Services.Effects.HasActivationRestriction(enchanted).Should().BeFalse();
            }
            else
            {
                enchanted.GetEffectivePower().Should().Be(4);
                enchanted.GetEffectiveToughness().Should().Be(2);
                CombatAbilities.HasTrample(enchanted).Should().BeTrue();
            }
            AssertUnenchanted(other);
        }

        void AssertUnenchanted(Permanent creature)
        {
            game.Services.Effects.HasRestriction(creature, CombatRestriction.CannotAttack).Should().BeFalse();
            game.Services.Effects.HasRestriction(creature, CombatRestriction.CannotBlock).Should().BeFalse();
            creature.GetEffectivePower().Should().Be(2);
            CombatAbilities.HasTrample(creature).Should().BeFalse();
        }
    }

    [Fact]
    public void Pacifism_ForkFollowsOnlyTheForksAttachment()
    {
        using var game = new TestGame();
        var first = (Permanent)game.Place(game.Bob, "Grizzly Bears");
        var second = (Permanent)game.Place(game.Bob, "Runeclaw Bear");
        var aura = (Permanent)game.Enter(game.Alice, "Pacifism");
        aura.AttachTo(first);

        var fork = GameStateCloner.Clone(game.Game.Players);
        var forkGame = fork.Players[0].Game!;
        var forkAura = (Permanent)fork.CardMap[aura.InstanceId];
        var forkFirst = (Permanent)fork.CardMap[first.InstanceId];
        var forkSecond = (Permanent)fork.CardMap[second.InstanceId];
        var effects = forkGame.Services.Effects;
        using var scope = forkGame.EnterScope();
        effects.HasRestriction(forkFirst, CombatRestriction.CannotBlock).Should().BeTrue();
        forkAura.AttachTo(forkSecond);
        effects.HasRestriction(forkFirst, CombatRestriction.CannotBlock).Should().BeFalse();
        effects.HasRestriction(forkSecond, CombatRestriction.CannotBlock).Should().BeTrue();
        forkGame.Services.Zones.MoveCard(forkAura, ZoneType.Battlefield, ZoneType.Exile);
        effects.HasRestriction(forkSecond, CombatRestriction.CannotBlock).Should().BeFalse();
        game.Services.Effects.HasRestriction(first, CombatRestriction.CannotBlock).Should().BeTrue();
        aura.AttachedTo.Should().BeSameAs(first);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(10)]
    [InlineData(100)]
    public void AuraBattlefieldRegistrationsScaleWithTheNumberOfSources(int copies)
    {
        using var game = new TestGame();
        game.Place(game.Alice, "Grizzly Bears");
        game.Place(game.Bob, "Forest");
        var auras = Enumerable.Range(0, copies).SelectMany(_ => new[] { "Pacifism", "Rancor", "Utopia Sprawl" })
            .Select(name => game.Place(game.Alice, name, ZoneType.Hand)).ToArray();
        var services = game.Services;
        var effects = services.Effects.EffectCount;
        var triggers = services.Triggers.RegisteredCount;
        var handlers = ((EventBus)services.EventBus).HandlerCount;

        foreach (var aura in auras)
        {
            services.Zones.MoveCard(aura, ZoneType.Hand, ZoneType.Battlefield, game.Alice);
            aura.Zone.Should().Be(ZoneType.Battlefield);
        }
        services.Effects.EffectCount.Should().Be(effects + 3 * copies);
        services.Triggers.RegisteredCount.Should().Be(triggers + 2 * copies);

        foreach (var aura in auras)
            services.Zones.MoveCard(aura, ZoneType.Battlefield, ZoneType.Exile);
        services.Effects.EffectCount.Should().Be(effects);
        services.Triggers.RegisteredCount.Should().Be(triggers);
        ((EventBus)services.EventBus).HandlerCount.Should().Be(handlers);
    }

    [Fact]
    [Validates("Pacifism", 1)]
    [Validates("Pacifism", 2)]
    public async Task Pacifism_FollowsTheCurrentBearerAndEndsWhenRemoved()
    {
        var table = LiveTable.Create(
            new Seat(Hand: ["Pacifism"], Battlefield: ["Hill Giant", "Plains", "Plains"]),
            new(Battlefield: ["Grizzly Bears", "Runeclaw Bear"]), new());
        var aura = (Permanent)table.In(table.Alice, ZoneType.Hand, "Pacifism");
        var giant = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Hill Giant");
        var bears = (Permanent)table.In(table.Bob, ZoneType.Battlefield, "Grizzly Bears");
        var second = (Permanent)table.In(table.Bob, ZoneType.Battlefield, "Runeclaw Bear");
        table.PreferTargets.Add(bears.InstanceId);
        table.Attack.Add(giant.InstanceId);
        var checkedAttachment = false;
        var checkedReattachment = false;

        await table.RunAsync(table.InMain(() => LiveTable.Cast(aura), () =>
        {
            aura.AttachedTo.Should().BeSameAs(bears);
            AssertRestrictions(bears, second);
            checkedAttachment = true;
            return null;
        }), prompt =>
        {
            if (checkedReattachment || table.Facade.ActivePlayerId != table.Bob.Id
                || table.Facade.CurrentPhase != Majik.Core.StateMachine.StepStateType.PostCombatMain
                || table.StackCount != 0) return null;
            using var scope = table.Facade.Game.EnterScope();
            aura.ChangeController(table.Carol);
            aura.AttachTo(second);
            AssertRestrictions(second, bears);
            table.Facade.Zones.MoveCard(aura, ZoneType.Battlefield, ZoneType.Exile);
            foreach (var creature in new[] { bears, second })
            {
                BlockLegality.CanAttack(creature, out _).Should().BeTrue();
                BlockLegality.CanBlock(creature, giant, out _).Should().BeTrue();
            }
            checkedReattachment = true;
            return null;
        }, maxTurns: 3);

        table.Problems.Should().BeEmpty();
        checkedAttachment.Should().BeTrue();
        checkedReattachment.Should().BeTrue();
        var blocks = table.Prompts.Single(p => p.PlayerId == table.Bob.Id && p.EligibleBlockerIds is not null);
        blocks.EligibleBlockerIds.Should().NotContain(bears.InstanceId);
        blocks.EligibleBlockerIds.Should().Contain(second.InstanceId);
        var attacks = table.Prompts.Single(p => p.PlayerId == table.Bob.Id && p.EligibleAttackerIds is not null);
        attacks.EligibleAttackerIds.Should().NotContain(bears.InstanceId);
        attacks.EligibleAttackerIds.Should().Contain(second.InstanceId);

        void AssertRestrictions(Permanent restricted, Permanent free)
        {
            var effects = table.Facade.Game.Services.Effects;
            effects.HasRestriction(restricted, CombatRestriction.CannotAttack).Should().BeTrue();
            BlockLegality.CanBlock(restricted, giant, out _).Should().BeFalse();
            effects.HasRestriction(free, CombatRestriction.CannotAttack).Should().BeFalse();
            BlockLegality.CanBlock(free, giant, out _).Should().BeTrue();
        }
    }

    [Fact]
    [Validates("Rancor", 1)]
    [Validates("Rancor", 2)]
    [Validates("Rancor", 3)]
    public async Task Rancor_DeathtouchAndTrampleAssignOneAndThree()
    {
        var table = LiveTable.Create(
            new Seat(Hand: ["Rancor"], Battlefield: ["Plague Engineer", "Forest"]),
            new(Battlefield: ["Grizzly Bears"]), new());
        var aura = (Permanent)table.In(table.Alice, ZoneType.Hand, "Rancor");
        var engineer = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Plague Engineer");
        var bears = (Permanent)table.In(table.Bob, ZoneType.Battlefield, "Grizzly Bears");
        table.PreferTargets.Add(engineer.InstanceId);
        table.Attack.Add(engineer.InstanceId);
        table.Blocks.Add((bears.InstanceId, engineer.InstanceId));
        var divisions = new List<DamageDivisionViewDto>();
        table.DivisionAnswer = prompt =>
        {
            if (prompt.DamageDivisionView is not { Combat: true, SourceCardName: "Plague Engineer" } view) return null;
            divisions.Add(view);
            return new ChooseDamageDivisionCommand([
                new(bears.InstanceId, 1), new(table.Bob.Id, 3),
            ]);
        };
        var damage = new List<CombatDamageDealtEvent>();
        table.Facade.EventBus.Subscribe<CombatDamageDealtEvent>(damage.Add);

        await table.RunAsync(table.InMain(() => LiveTable.Cast(aura), () =>
        {
            aura.AttachedTo.Should().BeSameAs(engineer);
            engineer.GetEffectivePower().Should().Be(4);
            engineer.GetEffectiveToughness().Should().Be(2);
            CombatAbilities.HasTrample(engineer).Should().BeTrue();
            return null;
        }));

        table.Problems.Should().BeEmpty();
        var assignment = divisions.Should().ContainSingle().Which;
        assignment.TotalDamage.Should().Be(4);
        assignment.Trample.Should().BeTrue();
        assignment.Targets.Single(t => t.TargetId == bears.InstanceId).LethalDamage.Should().Be(1);
        damage.Should().ContainSingle(e => e.SourceCard == engineer && e.TargetCard == bears && e.Amount == 1);
        damage.Should().ContainSingle(e => e.SourceCard == engineer && e.TargetPlayer == table.Bob && e.Amount == 3);
        bears.Zone.Should().Be(ZoneType.Graveyard);
        engineer.Zone.Should().Be(ZoneType.Graveyard);
        table.Alice.Zones.Hand.GetCards().Should().ContainSingle(c => c == aura);
        table.Bob.LifeTotal.Should().Be(17);
        table.Carol.LifeTotal.Should().Be(20);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rancor_StolenAuraTriggersOnceAndOnlyReturnsTheSameGraveyardObject(bool changeGraveyardObject)
    {
        var table = LiveTable.Create(
            new Seat(Hand: ["Rancor"], Battlefield: ["Grizzly Bears", "Forest"]), new(), new());
        var aura = (Permanent)table.In(table.Alice, ZoneType.Hand, "Rancor");
        var bears = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Grizzly Bears");
        table.PreferTargets.Add(bears.InstanceId);
        var triggerControllers = new List<Player>();
        table.Facade.EventBus.Subscribe<TriggeredAbilityTriggeredEvent>(e =>
        {
            if (ReferenceEquals(e.Ability.Source, aura)) triggerControllers.Add(e.Ability.Controller);
        });
        var main = table.InMain(() => LiveTable.Cast(aura), () =>
        {
            aura.AttachedTo.Should().BeSameAs(bears);
            using var scope = table.Facade.Game.EnterScope();
            aura.ChangeController(table.Carol);
            using (table.Facade.Zones.Simultaneously())
            {
                table.Facade.Zones.MoveCard(bears, ZoneType.Battlefield, ZoneType.Graveyard);
                table.Facade.Zones.MoveCard(aura, ZoneType.Battlefield, ZoneType.Graveyard);
            }
            return new PassPriorityCommand();
        });
        var moved = false;
        table.Facade.EventBus.Subscribe<StackObjectAddedEvent>(e =>
        {
            if (!changeGraveyardObject || moved
                || e.StackObject is not ITriggeredAbility { Source: var source } || !ReferenceEquals(source, aura))
                return;
            moved = true;
            using var scope = table.Facade.Game.EnterScope();
            table.Facade.Zones.MoveCard(aura, ZoneType.Graveyard, ZoneType.Exile);
            table.Facade.Zones.MoveCard(aura, ZoneType.Exile, ZoneType.Graveyard);
        });
        await table.RunAsync(main);

        table.Problems.Should().BeEmpty();
        triggerControllers.Should().Equal(table.Carol);
        moved.Should().Be(changeGraveyardObject);
        table.Carol.Zones.Hand.GetCards().Should().NotContain(aura);
        if (changeGraveyardObject)
            table.Alice.Zones.Graveyard.GetCards().Should().Contain(aura);
        else
            table.Alice.Zones.Hand.GetCards().Should().Contain(aura);
    }

    [Fact]
    public async Task Rancor_LosingItsOnlyTargetNeverAttachesOrTriggers()
    {
        var table = LiveTable.Create(
            new(Hand: ["Rancor"], Battlefield: ["Forest"]),
            new(Hand: ["Unsummon"], Battlefield: ["Grizzly Bears", "Island"]));
        var aura = (Permanent)table.In(table.Alice, ZoneType.Hand, "Rancor");
        var bears = table.In(table.Bob, ZoneType.Battlefield, "Grizzly Bears");
        table.PreferTargets.Add(bears.InstanceId);
        var triggered = false;
        table.Facade.EventBus.Subscribe<TriggeredAbilityTriggeredEvent>(e => triggered |= ReferenceEquals(e.Ability.Source, aura));
        var responded = false;
        await table.RunAsync(table.InMain(() => LiveTable.Cast(aura)), _ =>
        {
            if (responded || table.Facade.LiveStack.Top is not Spell spell || spell.Card != aura) return null;
            responded = true;
            return LiveTable.Cast(table.In(table.Bob, ZoneType.Hand, "Unsummon"));
        });

        table.Problems.Should().BeEmpty();
        responded.Should().BeTrue();
        bears.Zone.Should().Be(ZoneType.Hand);
        aura.Zone.Should().Be(ZoneType.Graveyard);
        aura.AttachedTo.Should().BeNull();
        triggered.Should().BeFalse();
    }

    [Fact]
    [Validates("Utopia Sprawl", 1)]
    [Validates("Utopia Sprawl", 2)]
    [Validates("Utopia Sprawl", 3)]
    public async Task UtopiaSprawl_ChoosesBlueOnEntryAndAddsItForTheLandsController()
    {
        static LiveTable Position() => LiveTable.Create(
            new Seat(Hand: ["Utopia Sprawl"], Battlefield: ["Forest"]),
            new(Battlefield: ["Forest", "Island"]), new());
        var table = Position();
        var aura = (Permanent)table.In(table.Alice, ZoneType.Hand, "Utopia Sprawl");
        var forest = (Permanent)table.In(table.Bob, ZoneType.Battlefield, "Forest");
        var island = table.In(table.Bob, ZoneType.Battlefield, "Island");
        table.PreferTargets.Add(forest.InstanceId);
        var choices = new List<PromptDto>();
        GameSnapshot? saved = null;
        table.ChoiceAnswer = prompt =>
        {
            if (prompt.ChoiceOptions?.SingleOrDefault(o => o.Label == "Blue") is not { } blue) return null;
            aura.Zone.Should().Be(ZoneType.Stack);
            choices.Add(prompt);
            saved ??= table.Facade.SaveSnapshot();
            return new ChoiceCommand(prompt.ChoiceView!.Kind, [blue.Id]);
        };
        var manaSteps = 0;

        await table.RunAsync(table.InMain(() => LiveTable.Cast(aura)), _ =>
        {
            if (table.AliceTurn || !table.IsMain || table.StackCount > 0 || manaSteps >= 2) return null;
            if (manaSteps++ == 0)
            {
                aura.AttachedTo.Should().BeSameAs(forest);
                forest.Tap();
                table.Bob.ManaPool.IsEmpty.Should().BeTrue();
                forest.Untap();
                return new ActivateManaAbilityCommand(forest.InstanceId, "G");
            }
            table.Bob.ManaPool.Green.Should().Be(1);
            table.Bob.ManaPool.Blue.Should().Be(1);
            table.Alice.ManaPool.IsEmpty.Should().BeTrue();
            table.Carol.ManaPool.IsEmpty.Should().BeTrue();
            return null;
        }, maxTurns: 2);

        table.Problems.Should().BeEmpty();
        choices.Should().ContainSingle().Which.PlayerId.Should().Be(table.Alice.Id);
        manaSteps.Should().Be(2);
        table.Prompts.Single(p => p.Candidates?.Any(c => c.InstanceId == forest.InstanceId) == true)
            .Candidates.Should().NotContain(c => c.InstanceId == island.InstanceId);

        saved.Should().NotBeNull();
        var prompts = Channel.CreateUnbounded<PromptDto>();
        var replay = Position();
        var restoredAura = (Permanent)replay.In(replay.Alice, ZoneType.Hand, "Utopia Sprawl");
        using var restored = await GameFacade.FromSnapshot(saved!, () => replay.Facade,
            onFacadeCreated: facade => facade.SubscribePrompts(p => prompts.Writer.TryWrite(p))).WaitAsync(HangGuard.Bound);
        PromptDto restoredChoice;
        do { restoredChoice = await prompts.Reader.ReadAsync().AsTask().WaitAsync(HangGuard.Bound); }
        while (restoredChoice.ChoiceOptions?.Any(o => o.Label == "Blue") != true);

        restoredChoice.PlayerId.Should().Be(restored.Alice.Id);
        restoredChoice.ChoiceOptions!.Select(o => o.Label).Should().Equal(choices[0].ChoiceOptions!.Select(o => o.Label));
        restoredAura.Zone.Should().Be(ZoneType.Stack);
        var blue = restoredChoice.ChoiceOptions!.Single(o => o.Label == "Blue");
        await restored.SubmitAsync(new ChoiceCommand(restoredChoice.ChoiceView!.Kind, [blue.Id])
            { PlayerId = restored.Alice.Id }).WaitAsync(HangGuard.Bound);
        PromptDto next;
        do
        {
            next = await prompts.Reader.ReadAsync().AsTask().WaitAsync(HangGuard.Bound);
            next.ChoiceOptions?.Select(option => option.Label).Should().NotContain("Blue");
        }
        while (next.LegalActions is null);
        restoredAura.Zone.Should().Be(ZoneType.Battlefield);
        restoredAura.AttachedTo.Should().BeSameAs(replay.In(restored.Bob, ZoneType.Battlefield, "Forest"));
        Majik.Core.CardData.ColorChoice.Of(restoredAura)!.Chosen.Should().Be(Majik.Core.ValueObjects.ManaColor.Blue);
    }

    [Fact]
    public async Task UtopiaSprawl_RedirectedEntryAddsNoMana()
    {
        var table = LiveTable.Create(
            new Seat(Hand: ["Utopia Sprawl"], Battlefield: ["Forest", "Forest", "Forest"]),
            new Seat(Battlefield: ["Forest"]), new());
        var aura = (Permanent)table.In(table.Alice, ZoneType.Hand, "Utopia Sprawl");
        var forest = (Permanent)table.In(table.Bob, ZoneType.Battlefield, "Forest");
        table.PreferTargets.Add(forest.InstanceId);
        var redirect = new ExileOnFirstEntry(aura);
        table.Facade.Game.Services.Replacements.Register(redirect);
        var manaSteps = 0;

        await table.RunAsync(table.InMain(
            () => LiveTable.Cast(aura),
            () =>
            {
                aura.Zone.Should().Be(ZoneType.Exile);
                aura.AttachedTo.Should().BeNull();
                return null;
            }), _ =>
        {
            if (table.Facade.ActivePlayerId != table.Bob.Id || !table.IsMain || manaSteps >= 2)
                return null;
            if (manaSteps++ == 0) return new ActivateManaAbilityCommand(forest.InstanceId, "G");
            table.Bob.ManaPool.Total.Should().Be(1);
            return null;
        }, maxTurns: 2);

        table.Problems.Should().BeEmpty();
        aura.Zone.Should().Be(ZoneType.Exile);
        manaSteps.Should().Be(2);
    }

    [Fact]
    public async Task UtopiaSprawl_ReentryAsksOnceAndUsesTheNewColor()
    {
        var table = LiveTable.Create(new Seat(Hand: ["Utopia Sprawl"], Battlefield: ["Forest", "Forest"]),
            new Seat(Battlefield: ["Forest"]), new());
        var aura = (Permanent)table.In(table.Alice, ZoneType.Hand, "Utopia Sprawl");
        var forest = (Permanent)table.In(table.Bob, ZoneType.Battlefield, "Forest");
        table.PreferTargets.Add(forest.InstanceId);
        var chosen = new List<string>();
        table.ChoiceAnswer = prompt =>
        {
            if (prompt.ChoiceOptions?.Any(o => o.Label == "Blue") != true) return null;
            var color = chosen.Count == 0 ? "Blue" : "Red";
            chosen.Add(color);
            aura.Zone.Should().Be(ZoneType.Stack);
            return new ChoiceCommand(prompt.ChoiceView!.Kind,
                [prompt.ChoiceOptions.Single(o => o.Label == color).Id]);
        };
        var manaSteps = 0;

        await table.RunAsync(table.InMain(
            () => LiveTable.Cast(aura),
            () =>
            {
                aura.AttachedTo.Should().BeSameAs(forest);
                using var scope = table.Facade.Game.EnterScope();
                table.Facade.Zones.MoveCard(aura, ZoneType.Battlefield, ZoneType.Hand);
                return new PassPriorityCommand();
            },
            () => LiveTable.Cast(aura)), _ =>
        {
            if (table.Facade.ActivePlayerId != table.Bob.Id || !table.IsMain || manaSteps >= 2)
                return null;
            if (manaSteps++ == 0) return new ActivateManaAbilityCommand(forest.InstanceId, "G");
            table.Bob.ManaPool.Green.Should().Be(1);
            table.Bob.ManaPool.Red.Should().Be(1);
            table.Bob.ManaPool.Total.Should().Be(2);
            return null;
        }, maxTurns: 2);

        table.Problems.Should().BeEmpty();
        chosen.Should().Equal("Blue", "Red");
        manaSteps.Should().Be(2);
    }

    private sealed class ExileOnFirstEntry(ICard card) : IReplacementEffect<ZoneMoveIntent>
    {
        public bool OneShot => true;
        public object Tag => this;
        public bool Applies(ZoneMoveIntent intent, IReadOnlyList<object> history) =>
            ReferenceEquals(intent.Card, card) && intent.ToZone == ZoneType.Battlefield;

        public ZoneMoveIntent Replace(ZoneMoveIntent intent, IReadOnlyList<object> history) =>
            intent with { ToZone = ZoneType.Exile };
    }
}
