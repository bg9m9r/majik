using System.Reflection;
using FluentAssertions;
using Majik.Bot.Tests.FullGameGate;
using Majik.Core.Abilities;
using Majik.Core.Api;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Combat;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Bot.Tests.Invariants;

/// <summary>
/// #4465 — each invariant is shown a state that breaks it: a rule that counts
/// zero violations in the gate must be able to count one. The states are built
/// by hand on purpose; a legal game must not be able to reach them.
/// </summary>
public class InvariantDetectionTests
{
    private readonly GameFacade _facade = GameFacade.Create("A", "B", Array.Empty<ICard>(), Array.Empty<ICard>());
    private readonly Dictionary<Guid, (string Name, Player Owner)> _starting = new();

    private InvariantContext Game(StepStateType step = StepStateType.PreCombatMain) => new()
    {
        Services = _facade.Alice.Game!.Services,
        Players = new[] { _facade.Alice, _facade.Bob },
        StartingCards = _starting,
        Step = step,
        Turn = 1,
    };

    private Creature Put(ZoneType zone, string name = "Bear", int toughness = 2)
    {
        var card = new Creature(name, "{1}{G}", 2, toughness);
        card.SetOwner(_facade.Alice);
        card.SetController(_facade.Alice);
        _facade.Place(_facade.Alice, card, zone);
        _starting[card.InstanceId] = (name, _facade.Alice);
        return card;
    }

    private static IEnumerable<string> Kinds(IInvariant invariant, InvariantContext game) =>
        invariant.Check(game).Select(f => f.Kind);

    [Fact]
    public void CardZones_ACardInTwoZones_AndAVanishedCard_AreFound()
    {
        var card = Put(ZoneType.Hand);
        _facade.Alice.Zones.Graveyard.AddCard(card);
        _starting[Guid.NewGuid()] = ("Lost", _facade.Alice);

        Kinds(new CardZoneInvariant(), Game()).Should().Contain("in-two-zones|Bear").And.Contain("card-vanished|Lost");
    }

    [Fact]
    public void StateBasedActions_ZeroToughness_AndADeadPlayerStillPlaying_ArePending()
    {
        Put(ZoneType.Battlefield, "Husk", toughness: 0);
        _facade.Bob.LoseLife(20);

        Kinds(new PendingStateBasedActionInvariant(), Game()).Should().Contain("704.5f|Husk").And.Contain("704.5a|player");
    }

    [Fact]
    public void PendingTriggers_AWaitingTrigger_IsFound()
    {
        var source = Put(ZoneType.Battlefield);
        _facade.Triggers.EnqueuePending(new TriggeredAbility(source, _facade.Alice,
            new EventTriggerCondition<Majik.Core.Events.TurnStartedEvent>((_, _) => false)));

        Kinds(new PendingTriggerInvariant(), Game()).Should().Equal("trigger-waiting");
    }

    [Fact]
    public void PermanentStatus_ATappedCardInAGraveyard_IsFound()
    {
        var card = Put(ZoneType.Battlefield);
        card.Tap();
        // A move that skips the zone setter's reset.
        _facade.Alice.Zones.Battlefield.RemoveCard(card);
        _facade.Alice.Zones.Graveyard.AddCard(card);
        var state = typeof(Permanent).GetProperty("State", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(card)!;
        typeof(PermanentState).GetProperty(nameof(PermanentState.IsTapped))!.SetValue(state, true);

        Kinds(new PermanentStatusInvariant(), Game()).Should().Equal("tapped|Graveyard");
    }

    [Fact]
    public void Combat_AnAttackerOutsideTheCombatPhase_IsFound()
    {
        LiveAttack.Declare(_facade.Alice, _facade.Bob, Put(ZoneType.Battlefield));

        Kinds(new CombatStateInvariant(), Game(StepStateType.PostCombatMain)).Should().Equal("outside-combat");
        Kinds(new CombatStateInvariant(), Game(StepStateType.DeclareBlockers)).Should().BeEmpty();
    }

    /// <summary>#4608 — the combat record names objects and players by
    /// reference: each must be one this game has, or had.</summary>
    [Fact]
    public void Combat_AReferenceThatDoesNotResolve_IsFound()
    {
        var attacker = Put(ZoneType.Battlefield);
        var neverInTheGame = new Creature("Ghost", "{1}{G}", 2, 2);
        var combat = LiveAttack.Begin(_facade.Alice);
        combat.PutAttacking(attacker, new AttackTarget(Guid.NewGuid(), new ObjectRef(Guid.NewGuid(), 1)));
        combat.PutBlocking(neverInTheGame, attacker);
        combat.PutAttacking(neverInTheGame, AttackTarget.Player(_facade.Bob));

        Kinds(new CombatStateInvariant(), Game(StepStateType.DeclareBlockers)).Should().BeEquivalentTo(
            "unresolved-defending-player", "unresolved-attacked-permanent",
            "unresolved-attacker", "unresolved-blocker");
    }

    /// <summary>CR 400.7, 506.4 — a creature that has left is still named by
    /// the record, and its last known information answers for it.</summary>
    [Fact]
    public void Combat_AnAttackerThatHasDied_StillResolves()
    {
        var attacker = Put(ZoneType.Battlefield);
        LiveAttack.Declare(_facade.Alice, _facade.Bob, attacker);
        _facade.Alice.Game!.Services.Zones.MoveCard(attacker, ZoneType.Battlefield, ZoneType.Graveyard);

        Kinds(new CombatStateInvariant(), Game(StepStateType.DeclareBlockers)).Should().BeEmpty();
    }

    [Fact]
    public void ManaPools_ManaLeftAfterAStep_IsFound_UnlessItDoesNotEmpty()
    {
        _facade.Alice.AddManaToPool(ManaCost.Parse("{G}"), source: default, Majik.Core.Mana.ManaDuration.Turn);
        Kinds(new ManaPoolEmptiesInvariant(), Game()).Should().BeEmpty();

        _facade.Alice.AddManaToPool(ManaCost.Parse("{G}"));
        Kinds(new ManaPoolEmptiesInvariant(), Game()).Should().Equal("floating-mana");
    }

    [Fact]
    public void ManaPools_AUnitNoObjectMade_IsFound()
    {
        var source = Put(ZoneType.Battlefield);
        _facade.Alice.AddManaToPool(ManaCost.Parse("{G}"), source.Ref, Majik.Core.Mana.ManaDuration.Step);
        Kinds(new ManaUnitSourceInvariant(), Game()).Should().BeEmpty();

        _facade.Alice.AddManaToPool(ManaCost.Parse("{G}"), source: default, Majik.Core.Mana.ManaDuration.Step);
        Kinds(new ManaUnitSourceInvariant(), Game()).Should().Equal("mana-without-source");
    }

    [Fact]
    public void ManaPools_AUnitWithNoDuration_IsFound()
    {
        var source = Put(ZoneType.Battlefield);
        _facade.Alice.AddManaToPool(ManaCost.Parse("{G}"), source.Ref, (Majik.Core.Mana.ManaDuration)99);

        Kinds(new ManaUnitSourceInvariant(), Game()).Should().Equal("mana-without-duration");
    }

    [Fact]
    public void Stack_AnObjectLeftWhenAStepEnds_IsFound()
    {
        var stack = _facade.Alice.Game!.Services.Stack;
        stack.Push(new TriggeredAbility(Put(ZoneType.Battlefield), _facade.Alice,
            new EventTriggerCondition<Majik.Core.Events.TurnStartedEvent>((_, _) => false)));
        var game = Game();
        game.Stack = stack;

        Kinds(new StackEmptyAtStepEndInvariant(), game).Should().Equal("stack-not-empty");
    }

    private TakenAction Taken(PriorityAction action, ICard card, StepStateType step, string? stateBefore = null) => new()
    {
        Actor = _facade.Alice,
        Action = action,
        ByChaos = true,
        Card = card,
        ZoneBefore = card.Zone,
        StateBefore = stateBefore,
        Turn = 1,
        Step = step,
        OwnTurn = true,
        StackWasEmpty = true,
        LandPlaysAllowed = 1,
        LandPlaysCounted = 0,
    };

    [Fact]
    public void LandPlays_ASecondLandInATurn_AndOneOutsideAMainPhase_AreFound()
    {
        var land = new Land("Forest");
        var invariant = new LandPlayInvariant();
        IEnumerable<string> Play(StepStateType step)
        {
            var game = Game(step);
            var taken = Taken(new PriorityAction.PlayLand(land), land, step);
            taken.EnteredBattlefield = true;
            game.CompletedAction = taken;
            return Kinds(invariant, game).ToList();
        }

        Play(StepStateType.PreCombatMain).Should().BeEmpty();
        Play(StepStateType.Upkeep).Should().Contain("over-allowance").And.Contain("outside-own-main-phase")
            .And.Contain("play-not-counted");
    }

    [Fact]
    public void OfferedActions_AReversedCast_IsFound()
    {
        var card = Put(ZoneType.Hand);
        var game = Game();
        var taken = Taken(new PriorityAction.CastSpell(card, Array.Empty<object>()), card, StepStateType.PreCombatMain);
        taken.Reversals.Add("not legal");
        game.CompletedAction = taken;

        Kinds(new OfferedIsExecutableInvariant(), game).Should().Equal("cast|Bear");
    }

    [Fact]
    public void AReversedActivation_ThatLeftAChange_IsFound()
    {
        var card = Put(ZoneType.Battlefield);
        var game = Game();
        var taken = Taken(new PriorityAction.ActivateAbility(new ActivatedAbility(card, _facade.Alice), []),
            card, StepStateType.PreCombatMain, game.Fingerprint(game.Stack));
        game.CompletedAction = taken;
        Kinds(new ReversedProposalInvariant(), game).Should().BeEmpty();

        card.Tap();

        Kinds(new ReversedProposalInvariant(), game).Should().Equal("refused activation left a change");
    }

    [Fact]
    public void AReversedCast_ThatLeftAChange_IsFound()
    {
        var card = Put(ZoneType.Hand);
        var land = Put(ZoneType.Battlefield, "Mana Source");
        var game = Game();
        game.CompletedAction = Taken(new PriorityAction.CastSpell(card, Array.Empty<object>()),
            card, StepStateType.PreCombatMain, game.Fingerprint(game.Stack));
        Kinds(new ReversedProposalInvariant(), game).Should().BeEmpty();

        land.Tap();

        Kinds(new ReversedProposalInvariant(), game).Should().Equal("refused cast left a change");
    }

    [Fact]
    public void AReversedDeclaration_ThatLeftAChange_IsFound()
    {
        var attacker = Put(ZoneType.Battlefield);
        var game = Game(StepStateType.DeclareAttackers);
        var before = game.Fingerprint(game.Stack);
        attacker.Tap();
        game.ReversedDeclarations.Add((_facade.Alice, before, game.Fingerprint(game.Stack)));

        Kinds(new ReversedDeclarationInvariant(), game).Should().Equal("reversed declaration left a change");
    }

    /// <summary>#4608 — the four invariants of structural step 7 (plan,
    /// section 4) are in the set every gate and soak game is checked
    /// against.</summary>
    [Fact]
    public void TheStep7Invariants_RunInEveryGame()
    {
        InvariantCatalog.ForOneGame().Select(i => i.GetType()).Should().Contain(new[]
        {
            typeof(OfferedIsExecutableInvariant),
            typeof(ManaUnitSourceInvariant),
            typeof(ReversedProposalInvariant),
            typeof(ReversedDeclarationInvariant),
            typeof(CombatStateInvariant),
        });
    }

    private sealed class Throws : IInvariant
    {
        public string Rule => "0";
        public string Description => "throws";
        public CheckPoint When => CheckPoint.GameEnd;
        public IEnumerable<Finding> Check(InvariantContext game) => throw new InvalidOperationException("boom");
    }

    [Fact]
    public void AnInvariantThatThrows_IsReported_AndDoesNotReachTheGame()
    {
        var monitor = new InvariantMonitor(new IInvariant[] { new Throws() });
        _ = GameFacade.Create(new GameSetup([new SeatSetup("A", []), new SeatSetup("B", [])], Cards: null,
            new GameOptions { Observers = [monitor] }));

        monitor.GameEnded();

        monitor.Violations.Should().ContainSingle().Which.Key.Should().Be("checker|Throws|InvalidOperationException");
    }
}

/// <summary>#4465 — the random seat answers every prompt itself, and a seed
/// replays its game.</summary>
public class ChaosAgentTests
{
    /// <summary>Prompts whose baseline answer asks one of the agent's
    /// own random prompts (<c>ChooseAsync</c> or <c>ChooseYesNoAsync</c>), so
    /// they are random without an override. A new interface member is overridden
    /// in <see cref="ChaosAgent"/> or, once its baseline answer is read, listed here.</summary>
    private static readonly string[] AnsweredThroughAnotherPrompt =
    {
        "ChooseAndOrderFromHandAsync", "ChooseCardNameAsync", "ChooseClashTopOrBottomAsync",
        "ChooseColorAsync", "ChooseExploreKeepOnTopAsync", "ChooseFromBattlefieldAsync",
        "ChooseFromHandAsync", "ChooseFromPileAsync", "ChooseFromRevealedAsync", "ChooseOptionalAsync",
        "ChoosePileAsync", "ChoosePlayerAsync", "ChooseSubsetToSacrificeAsync", "ChooseToPayAsync",
        "ChooseYesNoAsync", "SplitIntoPilesAsync",
    };

    [Fact]
    public void EveryPrompt_IsAnsweredAtRandom_NotByAnInterfaceDefault()
    {
        var map = typeof(ChaosAgent).GetInterfaceMap(typeof(IPlayerAgent));
        var defaults = map.InterfaceMethods.Zip(map.TargetMethods)
            .Where(pair => typeof(Task).IsAssignableFrom(pair.First.ReturnType) && pair.Second.DeclaringType != typeof(ChaosAgent))
            .Select(pair => pair.First.Name)
            .Distinct().Order(StringComparer.Ordinal).ToList();

        defaults.Should().BeEquivalentTo(AnsweredThroughAnotherPrompt);
    }

    [Fact]
    public async Task TheSameSeed_ReplaysTheSameChaosGame()
    {
        foreach (var game in new[]
                 {
                     new GateGame("Yawg", "Burn", 3, "AB"),
                     new GateGame("EldraziRamp", "EldraziTron", 1, "B"),
                 })
        {
            async Task<string> Play()
            {
                var events = new List<string>();
                var r = await FullGameGateRunner.RunAsync(game, 30, TimeSpan.FromMinutes(1),
                    f => f.EventBus.SubscribeAll(e => events.Add(e.GetType().Name)));
                return $"{r.Winner} {r.Turns} {string.Join(",", events)} {string.Join(";", r.Violations)}";
            }

            (await Play()).Should().Be(await Play(), $"{game} must replay");
        }
    }
}
