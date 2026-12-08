using FluentAssertions;
using Majik.Core.Decisions;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Decisions;

/// <summary>
/// The decisions channel of a game (<see cref="GameServices.Decisions"/>,
/// #4609): who answers a decision, what happens when nobody does, what is
/// published, and the same choice put to several players (CR 101.4).
/// </summary>
public sealed class DecisionChannelTests
{
    private static DecisionContext May(string prompt = "Draw a card?") => new(DecisionReason.May, prompt);

    /// <summary>A decider that answers each decision with <paramref name="answer"/>.</summary>
    private sealed class Answering(Func<Decision, object?> answer) : IDecider
    {
        public List<Decision> Asked { get; } = new();

        public Task<TAnswer> Decide<TAnswer>(Decision<TAnswer> decision, CancellationToken ct = default)
        {
            Asked.Add(decision);
            return Task.FromResult((TAnswer)answer(decision)!);
        }
    }

    /// <summary>A decider with no answer for any decision.</summary>
    private sealed class Silent(bool later) : IDecider
    {
        public async Task<TAnswer> Decide<TAnswer>(Decision<TAnswer> decision, CancellationToken ct = default)
        {
            if (later) await Task.Yield();
            throw new UnansweredDecisionException(decision);
        }
    }

    private static List<DecisionLogEntry> Listen(DecisionChannel channel)
    {
        var entries = new List<DecisionLogEntry>();
        channel.Decided += entries.Add;
        return entries;
    }

    // ── Who answers ─────────────────────────────────────────────────────

    [Fact]
    public async Task EveryGame_HasOneChannel_AndTheAgentOfAPlayerAnswersThroughIt()
    {
        using var game = new TestGame();
        var bears = game.Place(game.Bob, "Grizzly Bears");
        var request = new TargetRequest("target creature", 1, 1, new object[] { bears });
        game.Script(game.Alice).QueueTargets([bears]);

        var answer = await game.Services.Decisions.Ask(
            new ChooseTargets(game.Alice, new DecisionContext(DecisionReason.Targets) { View = game.Context(game.Alice) }, request));

        answer.Should().Equal(bears);
        game.Script(game.Alice).TargetRequestsSeen.Should().ContainSingle().Which.Should().BeSameAs(request);
        game.Script(game.Bob).TargetRequestsSeen.Should().BeEmpty();
        game.Services.Decisions.IsSeated(game.Alice).Should().BeTrue();
        game.Services.Decisions.FallbacksTaken.Should().Be(0);
    }

    [Fact]
    public async Task ADeciderSeatedForAPlayer_AnswersInsteadOfTheirAgent_UntilItIsUnseated()
    {
        using var game = new TestGame();
        var channel = game.Services.Decisions;
        var seated = new Answering(_ => true);
        channel.Seat(game.Alice, seated);
        game.Script(game.Alice).QueueYesNo(false);
        game.Script(game.Bob).QueueYesNo(false);

        (await channel.Ask(new YesNo(game.Alice, May()))).Should().BeTrue();
        // Bob's decisions are still his own agent's.
        (await channel.Ask(new YesNo(game.Bob, May()))).Should().BeFalse();
        seated.Asked.Should().ContainSingle().Which.For.Should().BeSameAs(game.Alice);

        channel.Unseat(game.Alice);
        (await channel.Ask(new YesNo(game.Alice, May()))).Should().BeFalse("her own agent answers again");
        seated.Asked.Should().ContainSingle();
    }

    [Fact]
    public async Task AControlledPlayersDecision_IsAnsweredByTheControllersDecider_AndStillNamesThePlayer()
    {
        // CR 720.1 — the controller makes every decision the controlled player would.
        var game = GameBuilder.BuildDetached("Ann", "Ben");
        var (ann, ben) = (game.Players[0], game.Players[1]);
        var channel = game.Services.Decisions;
        var anns = new Answering(_ => false);
        var bens = new Answering(_ => true);
        channel.Seat(ann, anns);
        channel.Seat(ben, bens);
        game.Services.ControlPlayers.GrantControl(ben, ann);
        game.Services.ControlPlayers.ConsumeControlFor(ann, out _).Should().BeTrue();

        (await channel.Ask(new YesNo(ann, May()))).Should().BeTrue();

        anns.Asked.Should().BeEmpty();
        bens.Asked.Should().ContainSingle().Which.For.Should().BeSameAs(ann, "the decision is still Ann's");

        game.Services.ControlPlayers.ClearActiveControl();
        (await channel.Ask(new YesNo(ann, May()))).Should().BeFalse();
        anns.Asked.Should().ContainSingle();
    }

    // ── No answer ───────────────────────────────────────────────────────

    [Fact]
    public async Task ADecisionForAPlayerNobodyIsSeatedFor_TakesItsFallback_AndIsCounted()
    {
        var game = GameBuilder.BuildDetached("Ann", "Ben");
        var channel = game.Services.Decisions;
        var entries = Listen(channel);
        var decision = new ChooseOne<Player>(game.Players[0], new DecisionContext(DecisionReason.Player, "Choose an opponent"), [game.Players[1]]);

        var answer = await channel.Ask(decision);

        channel.IsSeated(game.Players[0]).Should().BeFalse();
        answer.Should().BeSameAs(game.Players[1]);
        channel.FallbacksTaken.Should().Be(1);
        var entry = entries.Should().ContainSingle().Subject;
        entry.Origin.Should().Be(AnswerOrigin.FallbackNoDecider);
        entry.Decision.Should().BeSameAs(decision);
        entry.Answer.Should().BeSameAs(game.Players[1]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADecisionItsDeciderHasNoAnswerFor_TakesItsFallback_AndIsCounted(bool later)
    {
        var game = GameBuilder.BuildDetached("Ann", "Ben");
        var channel = game.Services.Decisions;
        channel.Seat(game.Players[0], new Silent(later));
        var entries = Listen(channel);

        var answer = await channel.Ask(new ChooseNumber(game.Players[0], new DecisionContext(DecisionReason.X), Min: 3));

        answer.Should().Be(3);
        channel.FallbacksTaken.Should().Be(1);
        entries.Should().ContainSingle().Which.Origin.Should().Be(AnswerOrigin.FallbackNotUnderstood);
    }

    [Fact]
    public async Task AFailureOfTheDecider_IsNotAnAnswer_AndIsNotSwallowed()
    {
        var game = GameBuilder.BuildDetached("Ann", "Ben");
        var channel = game.Services.Decisions;
        channel.Seat(game.Players[0], new Answering(_ => throw new InvalidOperationException("the seat broke")));

        var ask = () => channel.Ask(new YesNo(game.Players[0], May()));

        (await ask.Should().ThrowAsync<InvalidOperationException>()).WithMessage("the seat broke");
        channel.FallbacksTaken.Should().Be(0);
    }

    // ── A new kind of question ──────────────────────────────────────────

    [Fact]
    public async Task AChoiceNoPromptMethodAsks_ReachesAnyAgentAsADeclarativeChoice()
    {
        // "Choose one of these counters" has no method on IPlayerAgent: an
        // agent is asked through the one declarative prompt it already has.
        using var game = new TestGame();
        var agent = (RecordingAgent)(object)System.Reflection.DispatchProxy.Create<IPlayerAgent, RecordingAgent>();
        agent.AnswerFor = _ => new List<object> { "charge" };
        game.SetAgent(game.Alice, (IPlayerAgent)(object)agent);
        var view = game.Context(game.Alice);

        var answer = await game.Services.Decisions.Ask(new ChooseOne<string>(
            game.Alice, new DecisionContext(DecisionReason.Declarative, "Choose a counter") { View = view },
            ["+1/+1", "charge", "loyalty"]));

        answer.Should().Be("charge");
        var call = agent.Calls.Should().ContainSingle().Subject;
        call.Method.Name.Should().Be(nameof(IPlayerAgent.ChooseAsync));
        call.Arguments[0].Should().BeSameAs(view);
        var seen = (ChoiceRequest)call.Arguments[1]!;
        seen.Kind.Should().Be(ChoiceKind.PickOne);
        seen.Description.Should().Be("Choose a counter");
        seen.Candidates.Should().Equal("+1/+1", "charge", "loyalty");
        seen.Chooser.Should().BeSameAs(game.Alice);
        game.Services.Decisions.FallbacksTaken.Should().Be(0);
    }

    // ── What is published ───────────────────────────────────────────────

    [Fact]
    public async Task EachDecision_IsPublishedWithItsAnswer_InTheOrderAsked()
    {
        var game = GameBuilder.BuildDetached("Ann", "Ben");
        var (ann, ben) = (game.Players[0], game.Players[1]);
        var channel = game.Services.Decisions;
        channel.Seat(ann, new Answering(d => d is YesNo ? true : 4));
        channel.Seat(ben, new Answering(_ => false));
        var entries = Listen(channel);

        await channel.Ask(new YesNo(ann, May()));
        await channel.Ask(new ChooseNumber(ann, new DecisionContext(DecisionReason.X, "X for Fireball")));
        await channel.Ask(new YesNo(ben, May("Pay {2}?")));

        channel.Asked.Should().Be(3);
        entries.Select(e => e.Sequence).Should().Equal(0, 1, 2);
        entries.Select(e => e.Answer).Should().Equal(true, 4, false);
        entries.Select(e => e.Decision.For).Should().Equal(ann, ann, ben);
        entries.Select(e => e.Describe()).Should().Equal(
            "0: seat 0 YesNo (May) \"Draw a card?\" -> yes",
            "1: seat 0 ChooseNumber (X) \"X for Fireball\" -> 4",
            "2: seat 1 YesNo (May) \"Pay {2}?\" -> no");
    }

    // ── CR 101.4: the same choice put to several players ────────────────

    [Fact]
    public async Task AskedInApnapOrder_TheActivePlayerChoosesFirst_ThenTheOthersInTurnOrder_EachKnowingTheEarlierChoices()
    {
        var game = GameBuilder.BuildDetached("Ann", "Ben", "Cy", "Di");
        var players = game.Players;
        var channel = game.Services.Decisions;
        var order = new List<Player>();
        foreach (var player in players)
        {
            channel.Seat(player, new Answering(d =>
            {
                order.Add(d.For);
                // Each chooses the first player not chosen yet.
                return ((ChooseOne<Player>)d).Options[0];
            }));
        }

        var answers = await channel.AskInApnapOrder<Player?>(players, active: players[2], (player, earlier) =>
            new ChooseOne<Player>(player, new DecisionContext(DecisionReason.Player, "Choose a player"),
                players.Where(p => earlier.All(a => !ReferenceEquals(a.Answer, p))).ToList()));

        order.Should().Equal(players[2], players[3], players[0], players[1]);
        answers.Select(a => a.Player).Should().Equal(order);
        answers.Select(a => a.Answer).Should().Equal(players[0], players[1], players[2], players[3]);
    }

    [Fact]
    public async Task AskedInApnapOrder_APlayerWhoLeftTheGame_OrHasNothingToChoose_IsNotAsked()
    {
        var game = GameBuilder.BuildDetached("Ann", "Ben", "Cy", "Di");
        var players = game.Players;
        var channel = game.Services.Decisions;
        foreach (var player in players) channel.Seat(player, new Answering(_ => true));
        players[1].MarkLost(); // CR 800.4a

        var answers = await channel.AskInApnapOrder<bool>(players, active: players[0], (player, _) =>
            ReferenceEquals(player, players[3]) ? null : new YesNo(player, May()));

        answers.Select(a => a.Player).Should().Equal(players[0], players[2]);
        channel.Asked.Should().Be(2);
    }

    [Fact]
    public async Task AskedInApnapOrder_AChoiceThatMakesAnEarlierPlayerChoose_StartsTheOrderAgain()
    {
        // CR 101.4d — "If a choice made by a nonactive player causes the
        // active player, or a different nonactive player earlier in the turn
        // order, to have to make a choice, APNAP order is restarted for all
        // outstanding choices." Ann, the active player, has nothing to choose
        // until somebody says yes; Cy does, so Ann is asked before Di.
        var game = GameBuilder.BuildDetached("Ann", "Ben", "Cy", "Di");
        var players = game.Players;
        var channel = game.Services.Decisions;
        var order = new List<Player>();
        foreach (var player in players)
        {
            channel.Seat(player, new Answering(d =>
            {
                order.Add(d.For);
                return ReferenceEquals(d.For, players[2]);
            }));
        }

        var answers = await channel.AskInApnapOrder<bool>(players, active: players[0], (player, earlier) =>
            ReferenceEquals(player, players[0]) && !earlier.Any(a => a.Answer)
                ? null
                : new YesNo(player, May()));

        order.Should().Equal(players[1], players[2], players[0], players[3]);
        answers.Select(a => a.Player).Should().Equal(order);
        channel.Asked.Should().Be(4, "each player answers once");
    }

    [Fact]
    public async Task AskedInApnapOrder_ForSomePlayersOfAGame_AsksOnlyThem_FromTheActivePlayer()
    {
        using var game = new TestGame(carol: new(), dave: new());
        var players = game.Players;
        game.SetTurn(players[2]);
        foreach (var player in players) game.Script(player).QueueYesNo(true);
        var asked = new List<Player>();
        game.Services.Decisions.Decided += e => asked.Add(e.Decision.For);

        // "Each opponent" of the second seat, on the third seat's turn.
        var answers = await game.Services.Decisions.AskInApnapOrder<bool>(
            game.Context(players[1]),
            new[] { players[0], players[3], players[2] },
            (player, _) => new YesNo(player, May()));

        asked.Should().Equal(players[2], players[3], players[0]);
        answers.Select(a => a.Player).Should().Equal(asked);
    }

    [Fact]
    public async Task AnOpponent_WithOneCandidate_IsNotAsked_AndWithSeveral_CarriesThem()
    {
        var game = GameBuilder.BuildDetached("Ann", "Ben", "Cy");
        var players = game.Players;
        var channel = game.Services.Decisions;
        Decision? seen = null;
        channel.Seat(players[0], new Answering(d =>
        {
            seen = d;
            return players[2];
        }));

        // CR 102.2 — one opponent: nothing to choose.
        (await channel.ChooseOpponent(players[0], new[] { players[1] }, "Choose an opponent")).Should().BeSameAs(players[1]);
        channel.Asked.Should().Be(0);

        (await channel.ChooseOpponent(players[0], new[] { players[1], players[2] }, "Choose an opponent"))
            .Should().BeSameAs(players[2]);
        seen.Should().BeOfType<ChooseOne<Player>>().Which.Options.Should().Equal(players[1], players[2]);
        seen!.Context.Reason.Should().Be(DecisionReason.Player);
    }

    [Fact]
    public async Task AskedInApnapOrder_ADecisionBuiltForAnotherPlayer_IsRefused()
    {
        var game = GameBuilder.BuildDetached("Ann", "Ben");
        var players = game.Players;
        var channel = game.Services.Decisions;

        var ask = () => channel.AskInApnapOrder<bool>(players, active: players[0], (_, _) => new YesNo(players[0], May()));

        await ask.Should().ThrowAsync<InvalidOperationException>().WithMessage("*each player answers their own*");
        channel.Asked.Should().Be(1, "Ann answered hers before Ben's was found to be Ann's too");
    }
}
