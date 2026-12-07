using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4453 — the client's bot (<see cref="Majik.Bot.BotSeat"/>) answers a spell
/// copy's "choose new targets" prompt (CR 707.10c) by what the spell does.
/// Real games: the test says when Bob casts which card (and, for Reverberate,
/// which spell it copies); the bot chooses every other target, the copy's
/// included, and pays. Alice is scripted.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class BotRetargetsCopiesInAGameTests
{
    private static readonly string[] AliceLands = ["Forest", "Mountain", "Island", "Island"];
    private static readonly string[] BobLands = ["Forest", "Mountain", "Mountain", "Mountain", "Island", "Island"];

    /// <summary>One cast Bob makes when he has priority and <see cref="When"/>
    /// holds. <paramref name="CopyOf"/> names the spell it targets when the
    /// test, not the bot, picks it.</summary>
    private sealed record BotCast(string Card, Func<GameContext, bool> When, string? CopyOf = null);

    /// <summary>The bot as it is, except that it keeps the placed hand and
    /// casts only the scripted cards. Records its answers to copy prompts.</summary>
    public class ScriptedCasts : System.Reflection.DispatchProxy
    {
        private IPlayerAgent _bot = null!;
        private Func<TargetRequest, object?> _aim = null!;
        private Func<GameContext, PriorityAction> _priority = null!;
        private List<(SpellCopyRetarget Copy, IReadOnlyList<object> Answer)> _copies = null!;

        internal static IPlayerAgent Wrap(
            IPlayerAgent bot, Func<GameContext, PriorityAction> priority, Func<TargetRequest, object?> aim,
            List<(SpellCopyRetarget, IReadOnlyList<object>)> copies)
        {
            var proxy = Create<IPlayerAgent, ScriptedCasts>();
            var self = (ScriptedCasts)(object)proxy;
            (self._bot, self._priority, self._aim, self._copies) = (bot, priority, aim, copies);
            return proxy;
        }

        protected override object? Invoke(System.Reflection.MethodInfo? m, object?[]? args)
        {
            switch (m!.Name)
            {
                case nameof(IPlayerAgent.ChooseMulliganAsync):
                    return Task.FromResult(MulliganDecision.Keep);
                case nameof(IPlayerAgent.ChoosePriorityActionAsync):
                    return Task.FromResult(_priority((GameContext)args![0]!));
                case nameof(IPlayerAgent.ChooseTargetsAsync) when args![1] is TargetRequest { CopyRetarget: { } copy }:
                    var answer = (Task<IReadOnlyList<object>>)m.Invoke(_bot, args)!;
                    lock (_copies) _copies.Add((copy, answer.GetAwaiter().GetResult()));
                    return answer;
                case nameof(IPlayerAgent.ChooseTargetsAsync) when _aim((TargetRequest)args![1]!) is { } aimed:
                    return Task.FromResult<IReadOnlyList<object>>(new[] { aimed });
                default:
                    return m.Invoke(_bot, args);
            }
        }
    }

    private sealed class Game(LiveTable table)
    {
        public LiveTable T => table;
        public List<(SpellCopyRetarget Copy, IReadOnlyList<object> Answer)> Copies { get; } = new();

        /// <summary>The highest power each watched creature had at any of Alice's priority prompts.</summary>
        public Dictionary<Creature, int> BestPower { get; } = new();
    }

    private static Game Table(string[] aliceHand, string[] aliceBoard, string[] bobHand, string[] bobBoard) =>
        new(LiveTable.Create(
            new Seat(Hand: aliceHand, Battlefield: [.. AliceLands, .. aliceBoard]),
            new Seat(Hand: bobHand, Battlefield: [.. BobLands, .. bobBoard])));

    /// <summary>Alice casts <paramref name="aliceCast"/> once, when it says to,
    /// at the targets already in <see cref="LiveTable.TargetOrder"/>.</summary>
    private static async Task Play(
        Game g, BotCast[] bobCasts, BotCast? aliceCast = null, int maxTurns = 1)
    {
        var t = g.T;
        var pending = bobCasts.ToList();
        var aliceCard = aliceCast is null ? null : t.In(t.Alice, ZoneType.Hand, aliceCast.Card);
        var bot = Majik.Bot.BotSeat.Create(t.Bob, "Burn", seed: 1);
        string? copyOf = null;
        t.Facade.ReplaceBobAgent(ScriptedCasts.Wrap(bot, ctx =>
        {
            if (pending.Count == 0 || !pending[0].When(ctx)) return PriorityAction.Pass;
            var card = t.In(t.Bob, ZoneType.Hand, pending[0].Card);
            copyOf = pending[0].CopyOf;
            pending.RemoveAt(0);
            return new PriorityAction.CastSpell(card, Array.Empty<object>());
        }, request =>
        {
            if (copyOf is null) return null;
            var aimed = request.LegalCandidates.FirstOrDefault(c => c is Majik.Core.Spells.ISpell s && s.Card.Name == copyOf);
            if (aimed is not null) copyOf = null;
            return aimed;
        }, g.Copies));

        var aliceDone = false;
        await t.RunAsync(_ =>
        {
            foreach (var c in g.BestPower.Keys.ToList())
                g.BestPower[c] = Math.Max(g.BestPower[c], c.Power);
            if (aliceCard is null || aliceDone || !aliceCast!.When(null!)) return null;
            aliceDone = true;
            return LiveTable.Cast(aliceCard);
        }, maxTurns: maxTurns);

        t.Problems.Should().BeEmpty();
        pending.Should().BeEmpty("Bob made every scripted cast");
    }

    private static bool OnStack(Game g, string name) =>
        g.T.Facade.LiveStack.GetAll().OfType<Majik.Core.Spells.ISpell>().Any(s => s.Card.Name == name);

    private static Creature Creature(Game g, Majik.Core.Players.Player p, string name) =>
        (Creature)g.T.In(p, ZoneType.Battlefield, name);

    [Fact]
    public async Task Reverberate_OfTheBotsOwnPump_KeepsItsCreature()
    {
        var g = Table([], ["Craw Wurm"], ["Giant Growth", "Reverberate"], ["Grizzly Bears"]);
        var bears = Creature(g, g.T.Bob, "Grizzly Bears");
        var wurm = Creature(g, g.T.Alice, "Craw Wurm");
        g.BestPower[bears] = 0;
        g.BestPower[wurm] = 0;

        await Play(g,
        [
            new("Giant Growth", _ => g.T.StackCount == 0),
            new("Reverberate", _ => OnStack(g, "Giant Growth")),
        ]);

        g.Copies.Should().ContainSingle().Which.Answer.Should().BeEmpty("the copy keeps its own creature");
        g.BestPower[bears].Should().Be(8, "both the pump and its copy are on the bot's Bears");
        g.BestPower[wurm].Should().Be(6);
    }

    [Fact]
    public async Task Reverberate_OfTheOpponentsPump_MovesTheCopyToTheBotsCreature()
    {
        var g = Table(["Giant Growth"], ["Craw Wurm"], ["Reverberate"], ["Grizzly Bears"]);
        var bears = Creature(g, g.T.Bob, "Grizzly Bears");
        var wurm = Creature(g, g.T.Alice, "Craw Wurm");
        g.BestPower[bears] = 0;
        g.BestPower[wurm] = 0;
        g.T.TargetOrder.Enqueue(wurm.InstanceId);

        await Play(g,
            [new("Reverberate", _ => OnStack(g, "Giant Growth"))],
            new BotCast("Giant Growth", _ => g.T.IsMain && g.T.StackCount == 0));

        g.Copies.Should().ContainSingle().Which.Answer.Should().Equal(bears);
        g.BestPower[bears].Should().Be(5);
        g.BestPower[wurm].Should().Be(9);
    }

    [Fact]
    public async Task Reverberate_OfBurnAtTheBotsCreature_MovesTheCopyToTheOpponentsCreature()
    {
        var g = Table(["Lightning Bolt"], ["Grizzly Bears"], ["Reverberate"], ["Centaur Courser"]);
        var courser = Creature(g, g.T.Bob, "Centaur Courser");
        var bears = Creature(g, g.T.Alice, "Grizzly Bears");
        g.T.TargetOrder.Enqueue(courser.InstanceId);

        await Play(g,
            [new("Reverberate", _ => OnStack(g, "Lightning Bolt"))],
            new BotCast("Lightning Bolt", _ => g.T.IsMain && g.T.StackCount == 0));

        g.Copies.Should().ContainSingle().Which.Answer.Should().Equal(bears);
        bears.Zone.Should().Be(ZoneType.Graveyard, "the copy killed Alice's Bears");
        courser.Zone.Should().Be(ZoneType.Graveyard, "the original still hits the Courser");
    }

    /// <summary>The Wurm survives either spell, so both the cast and the copy
    /// belong at Alice's face. Grapeshot makes no storm copies in a real game
    /// yet (#3593); Reverberate makes one.</summary>
    [Theory]
    [InlineData("Lightning Bolt", 14)]
    [InlineData("Grapeshot", 18)]
    public async Task Reverberate_OfBurnAtTheFace_StaysWhenNoCreatureWouldDie(string burn, int life)
    {
        var g = Table([], ["Craw Wurm"], [burn, "Reverberate"], []);
        bool BobsMain(GameContext ctx) =>
            ReferenceEquals(ctx.ActivePlayer, g.T.Bob) && ctx.CurrentPhase == StepStateType.PreCombatMain;

        await Play(g,
        [
            new(burn, ctx => BobsMain(ctx) && g.T.StackCount == 0),
            new("Reverberate", _ => OnStack(g, burn)),
        ], maxTurns: 2);

        var copy = g.Copies.Should().ContainSingle().Subject;
        copy.Copy.CurrentTargets.Should().Equal(g.T.Alice);
        copy.Answer.Should().BeEmpty();
        g.T.Alice.LifeTotal.Should().Be(life);
    }

    /// <summary>The Remand case of the item. Galvanic Iteration, which it
    /// names, cannot be cast in a game yet (#4237); Reverberate makes the copy
    /// through the same <c>SpellCopier.PushCopyAsync</c>.</summary>
    [Fact]
    public async Task Reverberate_OfTheBotsRemand_NeverTargetsTheBotsOwnSpell()
    {
        var g = Table(["Grizzly Bears"], [], ["Remand", "Reverberate"], []);
        var bears = g.T.In(g.T.Alice, ZoneType.Hand, "Grizzly Bears");
        var remand = g.T.In(g.T.Bob, ZoneType.Hand, "Remand");

        await Play(g,
        [
            new("Remand", _ => OnStack(g, "Grizzly Bears")),
            new("Reverberate", _ => OnStack(g, "Remand"), CopyOf: "Remand"),
        ],
            new BotCast("Grizzly Bears", _ => g.T.IsMain && g.T.StackCount == 0));

        g.Copies.Should().ContainSingle().Which.Answer.Should().BeEmpty("the copy stays on Alice's spell");
        bears.Zone.Should().Be(ZoneType.Hand, "the copy returned Alice's creature spell");
        remand.Zone.Should().Be(ZoneType.Graveyard, "the bot's own Remand was not the copy's target");
    }

    /// <summary>The same scoring answers a cast's targets (CR 601.2c): an
    /// optional target of a spell that helps it is left empty rather than
    /// given to the opponent.</summary>
    [Fact]
    public void CastingAHelpfulSpell_AnOptionalTargetIsNotGivenToTheOpponent()
    {
        var g = Table(["Giant Growth"], ["Craw Wurm"], [], []);
        var wurm = Creature(g, g.T.Alice, "Craw Wurm");
        var stack = new Majik.Core.Stack.Stack();
        stack.BeginCast(g.T.In(g.T.Alice, ZoneType.Hand, "Giant Growth"), g.T.Bob, Guid.NewGuid());
        var ctx = new GameContext(g.T.Bob, [g.T.Bob, g.T.Alice], g.T.Bob, 1, StepStateType.PreCombatMain, stack);

        IReadOnlyList<object> Pick(int min) =>
            Majik.Bot.Heuristic.TargetPolicy.Pick(ctx, g.T.Bob, new TargetRequest("target creature", min, 1, [wurm]));

        Pick(min: 0).Should().BeEmpty();
        Pick(min: 1).Should().Equal(wurm);
    }

    /// <summary>The copied Counterspell targets the bot's Bolt; its best new
    /// target is the Counterspell itself, which saves the Bolt.</summary>
    [Fact]
    public async Task Reverberate_OfACounterOnTheBotsSpell_TurnsTheCopyOnTheOpponentsSpell()
    {
        var g = Table(["Counterspell"], [], ["Lightning Bolt", "Reverberate"], []);
        var counter = g.T.In(g.T.Alice, ZoneType.Hand, "Counterspell");

        await Play(g,
        [
            new("Lightning Bolt", _ => g.T.StackCount == 0),
            new("Reverberate", _ => OnStack(g, "Counterspell"), CopyOf: "Counterspell"),
        ],
            new BotCast("Counterspell", _ => OnStack(g, "Lightning Bolt")));

        g.Copies.Should().ContainSingle().Which.Answer.Should().ContainSingle()
            .Which.Should().Match<object>(o => ReferenceEquals(((Majik.Core.Spells.ISpell)o).Card, counter));
        g.T.Alice.LifeTotal.Should().Be(17, "the Counterspell was countered and the Bolt resolved");
    }
}
