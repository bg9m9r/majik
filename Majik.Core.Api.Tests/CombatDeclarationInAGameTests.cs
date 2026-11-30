using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Cards;
using Majik.Core.Random;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #3674 — a remote seat's attack and block declarations are checked in a real
/// game (CR 508.1, 509.1). An illegal declaration is refused with a reason,
/// nothing changes, and the prompt stays open for a legal one. The prompts
/// tell the client which pairs are legal.
/// </summary>
public partial class CombatDeclarationInAGameTests
{
    /// <summary>One game, Alice attacking on her first turn. The first
    /// declaration each seat sends is <paramref name="aliceAttack"/> /
    /// <paramref name="bobBlock"/>; if it is refused, the seat sends the
    /// fallback (or nothing).</summary>
    private sealed class Run
    {
        public List<string> Refusals { get; } = new();
        public PromptDto? AttackPrompt { get; set; }
        public PromptDto? BlockPrompt { get; set; }
        public List<string> Problems { get; } = new();
    }

    private static async Task<(LiveTable Table, Run Run)> Play(
        Seat alice, Seat bob,
        Func<LiveTable, IReadOnlyList<AttackerDeclarationDto>> aliceAttack,
        Func<LiveTable, IReadOnlyList<AttackerDeclarationDto>>? aliceFallback,
        Func<LiveTable, IReadOnlyList<BlockerDeclarationDto>>? bobBlock = null,
        Func<LiveTable, IReadOnlyList<BlockerDeclarationDto>>? bobFallback = null,
        Action<LiveTable>? setup = null,
        Func<LiveTable, Queue<GameCommand>>? beforeCombat = null)
    {
        var t = LiveTable.Create(alice, bob);
        setup?.Invoke(t);
        var run = new Run();
        var f = t.Facade;
        var attackSent = false;
        var blockSent = false;
        Queue<GameCommand>? main = null;
        void Send(GameCommand c, PromptDto p, Func<GameCommand>? fallback)
        {
            var sent = c with { PlayerId = p.PlayerId };
            _ = f.SubmitAsync(sent).ContinueWith(r =>
            {
                lock (run.Refusals) run.Refusals.Add(r.Exception!.GetBaseException().Message);
                var next = (fallback?.Invoke() ?? new PassPriorityCommand()) with { PlayerId = p.PlayerId };
                _ = f.SubmitAsync(next).ContinueWith(r2 =>
                {
                    lock (run.Problems) run.Problems.Add("fallback refused: " + r2.Exception!.GetBaseException().Message);
                }, TaskContinuationOptions.OnlyOnFaulted);
            }, TaskContinuationOptions.OnlyOnFaulted);
        }
        using var sub = f.SubscribePrompts(p =>
        {
            var isAlice = p.PlayerId == f.Alice.Id;
            if (p.ExpectedKinds.Contains(nameof(DeclareAttackersCommand)) && isAlice && !attackSent)
            {
                attackSent = true;
                run.AttackPrompt = p;
                Send(new DeclareAttackersCommand(aliceAttack(t)), p,
                    () => new DeclareAttackersCommand(aliceFallback?.Invoke(t) ?? Array.Empty<AttackerDeclarationDto>()));
                return;
            }
            if (p.ExpectedKinds.Contains(nameof(DeclareBlockersCommand)) && !isAlice && !blockSent && bobBlock != null)
            {
                blockSent = true;
                run.BlockPrompt = p;
                Send(new DeclareBlockersCommand(bobBlock(t)), p,
                    () => new DeclareBlockersCommand(bobFallback?.Invoke(t) ?? Array.Empty<BlockerDeclarationDto>()));
                return;
            }
            if (p.ExpectedKinds.Contains(nameof(DeclareBlockersCommand)) && !isAlice && run.BlockPrompt == null)
                run.BlockPrompt = p;
            // Alice's first main phase: her scripted actions (play a land,
            // cast a spell), one per priority with an empty stack.
            if (isAlice && beforeCombat != null && t.AliceTurn && f.CurrentPhase == Majik.Core.StateMachine.StepStateType.PreCombatMain
                && t.StackCount == 0 && p.ExpectedKinds.Contains(nameof(PassPriorityCommand)))
            {
                main ??= beforeCombat(t);
                if (main.Count > 0)
                {
                    var next = main.Dequeue() with { PlayerId = p.PlayerId };
                    _ = f.SubmitAsync(next).ContinueWith(r =>
                    {
                        lock (run.Problems) run.Problems.Add($"{next.GetType().Name} refused: {r.Exception!.GetBaseException().Message}");
                    }, TaskContinuationOptions.OnlyOnFaulted);
                    return;
                }
            }
            var answer = p.ExpectedKinds.Contains(nameof(MulliganCommand)) ? new MulliganCommand(Keep: true)
                : p.ExpectedKinds.Contains(nameof(DeclareAttackersCommand)) ? new DeclareAttackersCommand(Array.Empty<AttackerDeclarationDto>())
                : p.ExpectedKinds.Contains(nameof(DeclareBlockersCommand)) ? new DeclareBlockersCommand(Array.Empty<BlockerDeclarationDto>())
                : p.ExpectedKinds.Contains(nameof(OrderTriggersCommand)) ? new OrderTriggersCommand(p.TriggerOptions!.Select(o => o.TriggerId).ToList())
                : p.ExpectedKinds.Contains(nameof(ChooseManaCommand)) ? new ChooseManaCommand(Array.Empty<Guid>())
                // #4125 — a combat damage division: the engine's suggestion.
                : p.DamageDivisionView is { } division ? new ChooseDamageDivisionCommand(division.Targets
                    .Select(r => new DamageDivisionAllocationDto(r.TargetId, r.SuggestedAmount ?? 0)).ToList())
                : (GameCommand)new PassPriorityCommand();
            _ = f.SubmitAsync(answer with { PlayerId = p.PlayerId }).ContinueWith(r =>
            {
                lock (run.Problems) run.Problems.Add($"{answer.GetType().Name} refused: {r.Exception!.GetBaseException().Message}");
            }, TaskContinuationOptions.OnlyOnFaulted);
        });
        await f.StartFullGameAsync(firstPlayerSlot: 0, maxTurns: 1, rng: new GameRandom(1));
        var game = f.FullGameTask!;
        (await Task.WhenAny(game, Task.Delay(TimeSpan.FromSeconds(20)))).Should().BeSameAs(game, "the game finishes");
        await game;
        return (t, run);
    }

    private static Guid Id(LiveTable t, Majik.Core.Players.Player p, string name) =>
        t.In(p, ZoneType.Battlefield, name).InstanceId;

    private static IReadOnlyList<AttackerDeclarationDto> Attack(LiveTable t, params string[] names) =>
        names.Select(n => new AttackerDeclarationDto(Id(t, t.Alice, n), t.Bob.Id)).ToList();

    [Fact]
    public async Task AGroundCreature_CannotBlockAFlier_TheBlockIsRefused_AndTheFlierConnects()
    {
        var (t, run) = await Play(
            new Seat(Battlefield: ["Serra Angel"]),
            new Seat(Battlefield: ["Grizzly Bears"]),
            aliceAttack: tb => Attack(tb, "Serra Angel"), aliceFallback: null,
            bobBlock: tb => new[] { new BlockerDeclarationDto(Id(tb, tb.Bob, "Grizzly Bears"), Id(tb, tb.Alice, "Serra Angel")) });

        run.Problems.Should().BeEmpty();
        run.Refusals.Should().ContainSingle().Which.Should().Contain("Illegal block").And.Contain("flying");
        run.BlockPrompt!.EligibleBlockerIds.Should().Contain(Id(t, t.Bob, "Grizzly Bears"));
        run.BlockPrompt.BlockOptions.Should().NotBeNull().And.BeEmpty(
            "Grizzly Bears can block nothing: the only attacker flies (CR 702.9b), so it has no block option");
        t.Bob.LifeTotal.Should().Be(16, "the refused block changed nothing; the unblocked Serra Angel deals 4");
        t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears").Should().NotBeNull();
    }

    [Fact]
    public async Task OneCreature_CannotBlockAMenaceCreature_AloneIsRefused()
    {
        var (t, run) = await Play(
            new Seat(Battlefield: ["Insolent Neonate"]),
            new Seat(Battlefield: ["Grizzly Bears"]),
            aliceAttack: tb => Attack(tb, "Insolent Neonate"), aliceFallback: null,
            bobBlock: tb => new[] { new BlockerDeclarationDto(Id(tb, tb.Bob, "Grizzly Bears"), Id(tb, tb.Alice, "Insolent Neonate")) });

        run.Problems.Should().BeEmpty();
        run.Refusals.Should().ContainSingle().Which.Should().Contain("Illegal block").And.Contain("2 or more creatures");
        run.BlockPrompt!.AttackerBlockRules.Should().ContainSingle(r => r.MinBlockers == 2,
            "the prompt tells a client a menace attacker needs two blockers (CR 702.111b)");
        t.Bob.LifeTotal.Should().Be(19, "the Neonate is unblocked");
    }

    [Fact]
    public async Task Protection_FromGreen_MeansAGreenCreatureCannotBlock()
    {
        var (t, run) = await Play(
            new Seat(Battlefield: ["Mirran Crusader"]),
            new Seat(Battlefield: ["Grizzly Bears"]),
            aliceAttack: tb => Attack(tb, "Mirran Crusader"), aliceFallback: null,
            bobBlock: tb => new[] { new BlockerDeclarationDto(Id(tb, tb.Bob, "Grizzly Bears"), Id(tb, tb.Alice, "Mirran Crusader")) });

        run.Problems.Should().BeEmpty();
        run.Refusals.Should().ContainSingle().Which.Should().Contain("Illegal block").And.Contain("protection");
        run.BlockPrompt!.BlockOptions.Should().NotBeNull().And.BeEmpty("protection from green: Grizzly Bears can't block it (CR 702.16)");
        t.Bob.LifeTotal.Should().Be(16, "Mirran Crusader has double strike: 2 + 2 unblocked");
    }

    [Fact]
    public async Task AMustAttackCreature_LeftHome_IsRefused_AndThenAttacks()
    {
        var (t, run) = await Play(
            new Seat(Battlefield: ["Juggernaut"]),
            new Seat(),
            aliceAttack: _ => Array.Empty<AttackerDeclarationDto>(),
            aliceFallback: tb => Attack(tb, "Juggernaut"));

        run.Problems.Should().BeEmpty();
        run.Refusals.Should().ContainSingle().Which.Should().Contain("Illegal attack").And.Contain("Juggernaut");
        run.AttackPrompt!.AttackOptions.Should().ContainSingle().Which.MustAttack.Should().BeTrue();
        t.Bob.LifeTotal.Should().Be(15, "Juggernaut attacked after the refusal (CR 508.1d)");
    }

    [Fact]
    public async Task ACantAttackAloneCreature_AttackingAlone_IsRefused()
    {
        var (t, run) = await Play(
            new Seat(Battlefield: ["Mogg Flunkies", "Grizzly Bears"]),
            new Seat(),
            aliceAttack: tb => Attack(tb, "Mogg Flunkies"),
            aliceFallback: tb => Attack(tb, "Mogg Flunkies", "Grizzly Bears"));

        run.Problems.Should().BeEmpty();
        run.Refusals.Should().ContainSingle().Which.Should().Contain("Illegal attack").And.Contain("alone");
        run.AttackPrompt!.AttackOptions.Should().Contain(o => o.CantAttackAlone);
        t.Bob.LifeTotal.Should().Be(15, "with a companion, Mogg Flunkies (3) and Grizzly Bears (2) attack");
    }

    // ---- requirements that conflict with restrictions (CR 508.1d, 509.1c) ----

    private static void MustAttack(LiveTable t, string name)
    {
        // No implemented card makes a creature that can't attack alone attack
        // each combat, so the test gives the deck-built Mogg Flunkies the
        // requirement ("attacks each combat if able", CR 508.1d).
        var c = (Permanent)t.In(t.Alice, ZoneType.Battlefield, name);
        c.AddAbility(new Majik.Core.Abilities.KeywordAbility("AttacksEachCombat", c, t.Alice));
    }

    [Fact]
    public async Task ALoneMustAttackCreature_ThatCantAttackAlone_StaysHome_AndTheGameGoesOn()
    {
        var (t, run) = await Play(
            new Seat(Battlefield: ["Mogg Flunkies"]),
            new Seat(),
            aliceAttack: tb => Attack(tb, "Mogg Flunkies"),
            aliceFallback: _ => Array.Empty<AttackerDeclarationDto>(),
            setup: tb => MustAttack(tb, "Mogg Flunkies"));

        run.Problems.Should().BeEmpty("staying home is legal: the requirement can't be obeyed without breaking the restriction");
        run.Refusals.Should().ContainSingle().Which.Should().Contain("Illegal attack").And.Contain("alone");
        var option = run.AttackPrompt!.AttackOptions.Should().ContainSingle().Subject;
        option.MustAttack.Should().BeTrue();
        option.CantAttackAlone.Should().BeTrue();
        run.AttackPrompt.RequirementsToObey.Should().Be(0, "no legal declaration can obey the requirement (CR 508.1d)");
        t.Bob.LifeTotal.Should().Be(20);
    }

    [Fact]
    public async Task AMustAttackCreature_ThatCantAttackAlone_WithACompanion_MustAttackWithIt()
    {
        var (t, run) = await Play(
            new Seat(Battlefield: ["Mogg Flunkies", "Grizzly Bears"]),
            new Seat(),
            aliceAttack: _ => Array.Empty<AttackerDeclarationDto>(),
            aliceFallback: tb => Attack(tb, "Mogg Flunkies", "Grizzly Bears"),
            setup: tb => MustAttack(tb, "Mogg Flunkies"));

        run.Problems.Should().BeEmpty();
        run.Refusals.Should().ContainSingle().Which.Should().Contain("Illegal attack").And.Contain("another creature must attack with it");
        run.AttackPrompt!.RequirementsToObey.Should().Be(1, "attacking with Grizzly Bears beside it obeys the requirement");
        t.Bob.LifeTotal.Should().Be(15);
    }

    [Fact]
    public async Task BreakerOfArmies_AgainstALoneCreatureThatCantBlockAlone_NoBlockIsLegal_AndTheGameGoesOn()
    {
        var (t, run) = await Play(
            new Seat(Battlefield: ["Breaker of Armies"]),
            new Seat(Battlefield: ["Mogg Flunkies"]),
            aliceAttack: tb => Attack(tb, "Breaker of Armies"), aliceFallback: null,
            bobBlock: tb => new[] { new BlockerDeclarationDto(Id(tb, tb.Bob, "Mogg Flunkies"), Id(tb, tb.Alice, "Breaker of Armies")) },
            bobFallback: _ => Array.Empty<BlockerDeclarationDto>());

        run.Problems.Should().BeEmpty("declaring no block is legal: Mogg Flunkies can't block alone (CR 506.5, 509.1c)");
        run.Refusals.Should().ContainSingle().Which.Should().Contain("Illegal block").And.Contain("alone");
        run.BlockPrompt!.RequirementsToObey.Should().Be(0);
        run.BlockPrompt.BlockOptions.Should().ContainSingle().Which.CantBlockAlone.Should().BeTrue();
        run.BlockPrompt.AttackerBlockRules.Should().ContainSingle().Which.MustBeBlockedByAllAble.Should().BeTrue();
        t.Bob.LifeTotal.Should().Be(10, "Breaker of Armies (10/8) is unblocked");

        // The engine's marker keywords never reach the wire as text: keyword
        // abilities snapshot as a generic static ability; the rules are in the
        // prompt fields above.
        var flunkies = t.Facade.GetState().Players.Single(p => p.Id == t.Bob.Id)
            .Battlefield.Cards.Single(c => c.Name == "Mogg Flunkies");
        flunkies.Abilities.Should().NotBeEmpty()
            .And.OnlyContain(a => a.Kind == "Static" && a.Description == "static ability");
    }

    [Fact]
    public async Task BreakerOfArmies_AgainstTwoCreatures_BothMustBlock()
    {
        var (t, run) = await Play(
            new Seat(Battlefield: ["Breaker of Armies"]),
            new Seat(Battlefield: ["Mogg Flunkies", "Grizzly Bears"]),
            aliceAttack: tb => Attack(tb, "Breaker of Armies"), aliceFallback: null,
            bobBlock: tb => new[] { new BlockerDeclarationDto(Id(tb, tb.Bob, "Grizzly Bears"), Id(tb, tb.Alice, "Breaker of Armies")) },
            bobFallback: tb => new[]
            {
                new BlockerDeclarationDto(Id(tb, tb.Bob, "Grizzly Bears"), Id(tb, tb.Alice, "Breaker of Armies")),
                new BlockerDeclarationDto(Id(tb, tb.Bob, "Mogg Flunkies"), Id(tb, tb.Alice, "Breaker of Armies")),
            });

        run.Problems.Should().BeEmpty();
        run.Refusals.Should().ContainSingle().Which.Should().Contain("Illegal block").And.Contain("Mogg Flunkies");
        run.BlockPrompt!.RequirementsToObey.Should().Be(2, "with Grizzly Bears beside it, Mogg Flunkies can block too");
        t.Bob.LifeTotal.Should().Be(20, "both blocked");
    }

    // ---- an in-process seat: the engine checks and corrects it (CombatFlow) ----

    /// <summary>A heuristic-bot seat whose block declarations, when
    /// <see cref="Blocks"/> is set, are replaced by it.</summary>
    public class BlockOverride : System.Reflection.DispatchProxy
    {
        public Majik.Core.Players.Agents.IPlayerAgent Inner { get; set; } = null!;
        public Func<IReadOnlyList<Permanent>, IReadOnlyList<Permanent>, Majik.Core.Players.Agents.BlockPlan>? Blocks { get; set; }

        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args)
        {
            if (method!.Name == nameof(Majik.Core.Players.Agents.IPlayerAgent.DeclareBlockersAsync) && Blocks != null)
                return Task.FromResult(Blocks((IReadOnlyList<Permanent>)args![1]!, (IReadOnlyList<Permanent>)args[2]!));
            try
            {
                return method.Invoke(Inner, args);
            }
            catch (System.Reflection.TargetInvocationException e) when (e.InnerException != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
                throw;
            }
        }

        public static Majik.Core.Players.Agents.IPlayerAgent Create(
            Func<IReadOnlyList<Permanent>, IReadOnlyList<Permanent>, Majik.Core.Players.Agents.BlockPlan>? blocks)
        {
            var proxy = Create<Majik.Core.Players.Agents.IPlayerAgent, BlockOverride>();
            var o = (BlockOverride)(object)proxy;
            o.Inner = new Majik.Core.Players.Agents.HeuristicBotAgent();
            o.Blocks = blocks;
            return proxy;
        }
    }

    [Fact]
    public Task TheHeuristicBot_FacingBreakerOfArmies_WithALoneCreatureThatCantBlockAlone_DeclaresNoBlock() =>
        BotSeatFacingBreaker(declaresIllegally: false);

    [Fact]
    [ExpectsContainedFault]
    public Task AnInProcessSeat_BlockingAloneWithACreatureThatCantBlockAlone_IsCorrectedByTheEngine() =>
        BotSeatFacingBreaker(declaresIllegally: true);

    private static async Task BotSeatFacingBreaker(bool declaresIllegally)
    {
        var faults = new List<string>();
        void OnFault(Exception ex, string where)
        {
            if (ex is Majik.Core.Combat.IllegalCombatDeclarationException && where.StartsWith("Bob", StringComparison.Ordinal))
                lock (faults) faults.Add($"{where}: {ex.Message}");
        }
        Majik.Core.Game.EngineDiagnostics.Reported += OnFault;
        try
        {
            var (t, run) = await Play(
                new Seat(Battlefield: ["Breaker of Armies"]),
                new Seat(Battlefield: ["Mogg Flunkies"]),
                aliceAttack: tb => Attack(tb, "Breaker of Armies"), aliceFallback: null,
                setup: tb => tb.Facade.ReplaceBobAgent(BlockOverride.Create(declaresIllegally
                    ? (attackers, blockers) => new Majik.Core.Players.Agents.BlockPlan(new[]
                        { new Majik.Core.Players.Agents.BlockerDeclaration(blockers[0], attackers[0]) })
                    : null)));

            run.Problems.Should().BeEmpty();
            t.Bob.LifeTotal.Should().Be(10, "no block is the legal declaration: Breaker of Armies (10/8) is unblocked");
            if (declaresIllegally)
                faults.Should().ContainSingle("the engine reports the illegal declaration once, and its correction is legal")
                    .Which.Should().Contain("alone");
            else
                faults.Should().BeEmpty("the heuristic bot declares only legal blocks");
        }
        finally
        {
            Majik.Core.Game.EngineDiagnostics.Reported -= OnFault;
        }
    }
}
