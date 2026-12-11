using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Combat;
using Majik.Core.Counters;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.Services;
using Majik.Core.Targeting;
using Majik.Core.Tokens;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Rules;

public sealed class SiegeBattlesTests
{
    private const string Gobakhan = "Invasion of Gobakhan // Lightshield Array";

    [Theory]
    [InlineData(true, 6)]
    [InlineData(false, 1)]
    public async Task LightningBoltTargetsABattleAndGiselaUsesItsController(bool protectsOwnBoard, int defense)
    {
        using var game = new TestGame();
        var siege = (Battle)await game.EnterAsync(game.Alice, "Invasion of Alara // Awaken the Maelstrom");
        await game.EnterAsync(protectsOwnBoard ? game.Alice : game.Bob, "Gisela, Blade of Goldnight");
        var bolt = game.Place(game.Bob, "Lightning Bolt", ZoneType.Hand);
        game.AddMana(game.Bob, "R");

        TargetCandidateService.GatherCandidates("any target", game.Context(), game.Bob).Should().Contain(siege);
        TargetCandidateService.BuildLegalityPredicate("any target")!(siege).Should().BeTrue();
        new TargetTypeFilter("any target").AnyTarget().Matches(siege).Should().BeTrue();
        TargetCandidateService.GatherCandidates("target creature, planeswalker, or battle", game.Context(), game.Bob)
            .Should().Contain(siege);
        TargetCandidateService.GatherCandidates("target battle or opponent", game.Context(), game.Bob)
            .Should().BeEquivalentTo(new object[] { siege, game.Alice });
        (await game.CastAsync(game.Bob, bolt, siege)).Should().BeTrue();
        await game.ResolveAsync();
        siege.Counters.Count(CounterType.Defense).Should().Be(defense);
    }

    [Fact]
    public async Task CopyEntersAtPrintedDefenseAndChoosesItsOwnProtector()
    {
        using var game = new TestGame(carol: new(), dave: new());
        game.Script(game.Alice).QueueChoice(_ => [game.Bob]);
        var source = (Battle)await game.EnterAsync(game.Alice, Gobakhan);
        CountersService.Remove(source, CounterType.Defense);
        game.Script(game.Carol).QueueChoice(_ => [game.Alice]);
        var context = new ResolutionContext(game.Carol, null, game.Context(), []);
        var copy = (await TokenFactory.CreateCopiesAsync(source, game.Carol, context)).Single();
        copy.IsBattle.Should().BeTrue();
        copy.Counters.Count(CounterType.Defense).Should().Be(3);
        copy.BattleProtectorId.Should().Be(game.Alice.Id);

        CopyEffects.RegisterCopy(game.Services.Effects, source, copy);
        source.ChangeController(game.Carol);
        game.CheckStateBasedActions();
        source.Counters.Count(CounterType.Defense).Should().Be(2);
        source.BattleProtectorId.Should().Be(game.Bob.Id);
    }

    [Fact]
    public async Task LosingBattleTypeEndsTheAttackAndReturningToThatTypeKeepsTheProtector()
    {
        using var game = new TestGame();
        var siege = (Battle)await game.EnterAsync(game.Alice, Gobakhan);
        var attacker = game.Place(game.Alice, "Grizzly Bears");
        var combat = game.Game.BeginCombat(game.Alice);
        combat.DeclareAttackers([new((Permanent)attacker, siege)]);
        var effect = CopyEffects.RegisterCopy(game.Services.Effects, siege, (Permanent)attacker);
        game.CheckStateBasedActions();
        combat.DefenderOf((Permanent)attacker).Should().BeNull();
        game.Services.Effects.Unregister(effect);
        game.CheckStateBasedActions();
        siege.IsBattle.Should().BeTrue();
        siege.BattleProtectorId.Should().Be(game.Bob.Id);
        combat.DefenderOf((Permanent)attacker).Should().BeNull();
        combat.DefendingPlayerOf((Permanent)attacker).Should().BeSameAs(game.Bob);
    }

    [Fact]
    public async Task ZeroDefenseWaitsForItsPendingThenStackedTrigger()
    {
        using var game = new TestGame();
        var siege = (Battle)game.Game.CreateCard(game.Alice, Gobakhan);
        var enters = new TriggeredAbility(siege, game.Alice, Triggers.OnEnterBattlefieldSelf(siege),
            activeZones: [ZoneType.Battlefield]);
        siege.AddAbility(enters);
        game.Services.Triggers.RegisterTriggeredAbility(enters);
        await game.EnterAsync(game.Alice, siege);
        CountersService.RemoveAll(siege, CounterType.Defense);
        game.CheckStateBasedActions();
        // Its enters trigger and its defeat trigger (CR 310.11b).
        game.Services.Triggers.PendingCount.Should().Be(2);
        siege.Zone.Should().Be(ZoneType.Battlefield);
        game.Services.Triggers.PutPendingTriggersOnStack(game.Alice);
        game.CheckStateBasedActions();
        game.Services.Stack.Count.Should().Be(2);
        siege.Zone.Should().Be(ZoneType.Battlefield);
        game.Script(game.Alice).QueueYesNo(false);
        await game.ResolveAsync();
        siege.Zone.Should().Be(ZoneType.Exile);
    }

    [Fact]
    public async Task BanishingLightReturnsSiegeWithNewProtector()
    {
        using var game = new TestGame(carol: new(), dave: new());
        game.Script(game.Alice).QueueChoice(_ => [game.Bob]);
        var siege = (Battle)await game.EnterAsync(game.Alice, Gobakhan);
        game.Script(game.Bob).QueueTargets([siege]);
        var light = await game.EnterAsync(game.Bob, "Banishing Light");
        await game.ResolveAsync();
        siege.Zone.Should().Be(ZoneType.Exile);
        var disenchant = game.Place(game.Alice, "Disenchant", ZoneType.Hand);
        game.AddMana(game.Alice, "1W");
        (await game.CastAsync(game.Alice, disenchant, light)).Should().BeTrue();
        game.Script(game.Alice).QueueChoice(_ => [game.Carol]);
        await game.ResolveAsync();
        siege.Zone.Should().Be(ZoneType.Battlefield);
        siege.BattleProtectorId.Should().Be(game.Carol.Id);
    }

    [Fact]
    public async Task InFourSeats_TheOwnerAttacksItsSiegeAndAnotherSeat_ProtectorBlocks()
    {
        using var game = new TestGame(alice: new(Deck: ["Plains"]), carol: new(Deck: ["Forest"]), dave: new());
        game.Script(game.Alice).QueueChoice(_ => [game.Carol]);
        var siege = (Battle)await game.EnterAsync(game.Alice, Gobakhan);
        var blocked = (Creature)game.Place(game.Alice, "Goblin Guide");
        var through = game.Place(game.Alice, new Creature("Unblocked attacker", "", 1, 2));
        var goesElsewhere = game.Place(game.Alice, new Creature("Other attacker", "", 1, 2));
        var blocker = game.Place(game.Carol, new Creature("Protector's blocker", "", 0, 3));
        var thirdDefender = game.Players[3];
        var attackEvents = game.Record<CreatureAttacksEvent>();

        siege.BattleProtectorId.Should().Be(game.Carol.Id);
        siege.Counters.Count(CounterType.Defense).Should().Be(3);
        CombatDeclarationRules.LegalDefenders(game.Carol, game.Players).Should().NotContain(siege);
        CombatDeclarationRules.LegalDefenders(game.Bob, game.Players).Should().Contain(siege);
        game.Script(game.Alice).QueueAttackers(new CombatPlan(
            [new(blocked, siege), new(through, siege), new(goesElsewhere, thirdDefender)]));
        game.Script(game.Carol).QueueBlockers(new BlockPlan([new(blocker, blocked)]));

        await game.RunTurnAsync(game.Alice);

        siege.Counters.Count(CounterType.Defense).Should().Be(2);
        thirdDefender.LifeTotal.Should().Be(19);
        game.Carol.Zones.Hand.GetCards().Should().ContainSingle(card => card.Name == "Forest",
            "Goblin Guide reveals the protecting seat's land");
        attackEvents.Single(e => ReferenceEquals(e.Attacker, through)).DefendingPlayer.Should().BeSameAs(game.Carol);
        attackEvents.Single(e => ReferenceEquals(e.Attacker, goesElsewhere)).DefendingPlayer.Should().BeSameAs(thirdDefender);
    }

    [Fact]
    public async Task BecomingControllerRequiresNewProtector_LeavingThenRequiresAnother()
    {
        using var game = new TestGame(carol: new(), dave: new());
        game.Script(game.Alice).QueueChoice(_ => [game.Bob]);
        var siege = (Battle)await game.EnterAsync(game.Alice, Gobakhan);

        siege.ChangeController(game.Bob);
        game.Script(game.Bob).QueueChoice(_ => [game.Carol]);
        game.CheckStateBasedActions().Should().BeTrue();
        siege.BattleProtectorId.Should().Be(game.Carol.Id);

        game.Carol.SetLifeTotal(0);
        game.Script(game.Bob).QueueChoice(_ => [game.Players[3]]);
        game.CheckStateBasedActions().Should().BeTrue();
        siege.BattleProtectorId.Should().Be(game.Players[3].Id);
        siege.Counters.Count(CounterType.Defense).Should().Be(3);
    }

    [Fact]
    public async Task TwoSeats_CastingEntersWithDefense_AndNoncombatDamageRemovesIt()
    {
        using var game = new TestGame();
        var siege = (Battle)game.Place(game.Alice, Gobakhan, ZoneType.Hand);
        game.AddMana(game.Alice, "{W}{W}");
        (await game.CastAsync(game.Alice, siege)).Should().BeTrue();
        await game.ResolveAsync();
        siege.Zone.Should().Be(ZoneType.Battlefield);
        siege.BattleProtectorId.Should().Be(game.Bob.Id);

        var source = game.Place(game.Bob, new Creature("Damage source", "", 1, 2));
        var events = game.Record<DamageDealtEvent>();
        DamageFunnel.Deal(siege, 2, source).Should().Be(2);
        siege.Counters.Count(CounterType.Defense).Should().Be(1);
        events.Should().ContainSingle(e => ReferenceEquals(e.TargetCard, siege));
    }

    [Theory]
    [InlineData("Endure", 3)]
    [InlineData("Safe Passage", 2)]
    public async Task DamagePreventionToPermanentsCoversBattles_CreatureOnlyPreventionDoesNot(string shield, int defense)
    {
        using var game = new TestGame();
        var siege = (Battle)await game.EnterAsync(game.Alice, Gobakhan);
        var spell = game.Place(game.Alice, shield, ZoneType.Hand);
        game.AddMana(game.Alice, "{W}{W}{W}{W}{W}");
        (await game.CastAsync(game.Alice, spell)).Should().BeTrue();
        await game.ResolveAsync();

        var source = game.Place(game.Bob, new Creature("Source", "", 1, 1));
        DamageFunnel.Deal(siege, 1, source);
        siege.Counters.Count(CounterType.Defense).Should().Be(defense);
    }

    [Fact]
    public async Task AProtectorWhoLeavesWhileTheSiegeIsAttackedIsReplacedAfterCombat()
    {
        using var game = new TestGame(carol: new(), dave: new());
        game.Script(game.Alice).QueueChoice(_ => [game.Bob]);
        var siege = (Battle)await game.EnterAsync(game.Alice, Gobakhan);
        var attacker = game.Place(game.Alice, new Creature("Attacker", "", 1, 1));
        var combat = game.Game.BeginCombat(game.Alice);
        combat.DeclareAttackers([new(attacker, siege)]);

        game.Bob.SetLifeTotal(0);
        game.CheckStateBasedActions();
        siege.BattleProtectorId.Should().Be(game.Bob.Id);
        combat.DefenderOf(attacker).Should().BeSameAs(siege);

        combat.RemoveFromCombat(attacker);
        game.Script(game.Alice).QueueChoice(_ => [game.Carol]);
        game.CheckStateBasedActions();
        siege.BattleProtectorId.Should().Be(game.Carol.Id);
        combat.DefendingPlayerOf(attacker).Should().BeSameAs(game.Bob, "508.5 uses the last defending player");
    }

    [Fact]
    public async Task ACreatureBattleCannotAttackOrBlock()
    {
        using var game = new TestGame();
        var siege = (Battle)await game.EnterAsync(game.Alice, Gobakhan);
        using (game.Game.EnterScope())
        {
            game.Services.Effects.Register(Majik.Core.Effects.TypeEffects.Animation(siege, []));
            game.Services.Effects.Register(Majik.Core.Effects.PtEffects.AnimatedBasePt(siege, 1, 1));
        }
        siege.IsEffectivelyCreature().Should().BeTrue();
        siege.IsBattle.Should().BeTrue();
        siege.ClearSummoningSickness();
        var attacker = game.Place(game.Bob, new Creature("Attacker", "", 1, 1));

        BlockLegality.CanAttack(siege, out _).Should().BeFalse();
        BlockLegality.CanBlock(siege, attacker, out _).Should().BeFalse();
    }

    [Fact]
    public async Task LightshieldSacrificeWorksOnlyOnItsOwnFace_AndGrantsExpire()
    {
        using var game = new TestGame(alice: new(Deck: ["Plains"]));
        var siege = (Battle)await game.EnterAsync(game.Alice, Gobakhan);
        var mine = game.Place(game.Alice, new Creature("Mine", "", 1, 1));
        var other = game.Place(game.Bob, new Creature("Other", "", 1, 1));
        siege.EffectiveAbilities.OfType<IActivatedAbility>().Should().BeEmpty();

        var context = new ResolutionContext(game.Alice, null, game.Context(), []);
        Transforming.Transform(context, siege).Should().BeTrue();
        CurrentTypes.HasType(siege, CardType.Enchantment).Should().BeTrue();
        var sacrifice = siege.EffectiveAbilities.OfType<IActivatedAbility>().Single();
        (await game.ActivateAsync(game.Alice, sacrifice)).Should().BeTrue();
        siege.Zone.Should().Be(ZoneType.Graveyard);
        await game.ResolveAsync();
        game.Services.Effects.Compute(mine).Keywords.Should().Contain(["Hexproof", "Indestructible"]);
        game.Services.Effects.Compute(other).Keywords.Should().NotContain(["Hexproof", "Indestructible"]);

        await game.RunTurnAsync(game.Alice);
        game.Services.Effects.Compute(mine).Keywords.Should().NotContain(["Hexproof", "Indestructible"]);
    }
}
