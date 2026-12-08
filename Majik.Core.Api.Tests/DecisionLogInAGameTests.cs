using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Decisions;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players.Agents;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4609 — in a real game through <see cref="GameFacade"/> with two remote
/// seats, every prompt a seat is asked passes the game's decisions channel
/// (<c>GameServices.Decisions</c>): the log of the game is each decision, for
/// the seat it was asked of, with the answer the seat's commands gave. The
/// game itself is unchanged by it, and the same game played again writes the
/// same log.
/// </summary>
public partial class FactorySpellsInAGameTests
{
    private sealed record LoggedGame(IReadOnlyList<DecisionLogEntry> Entries, IReadOnlyList<string> Lines, Table Table);

    /// <summary>Bob bolts Alice on his first turn; both seats answer by command.</summary>
    private static async Task<LoggedGame> BoltGameAsync()
    {
        // The object ids of a game are minted in order from its id source: the
        // same source for the cards this harness builds makes two games of it
        // the same game, id for id.
        using var ids = DeterministicIdScope.Push(new DeterministicIdSource(4609));
        var alice = new Seat();
        var bob = new Seat { Hand = ["Lightning Bolt"], Lands = [CardSubtype.Mountain] };
        var t = Build(alice, bob);
        var log = new DecisionLog();
        log.Attach(t.Facade.Game);
        var turn = 0;
        t.Facade.EventBus.Subscribe<TurnStartedEvent>(e => turn = e.TurnNumber);

        await Play(t, alice, bob, 2, 0, new Step(false, "Lightning Bolt", () => turn == 2) { Targets = ["Alice"] });

        return new LoggedGame(log.Entries, log.Lines, t);
    }

    [Fact]
    public async Task EveryPromptOfARealGame_IsADecisionOfTheChannel_ForItsSeat_WithTheSeatsAnswer()
    {
        var game = await BoltGameAsync();
        var t = game.Table;
        var decisions = t.Facade.Game.Services.Decisions;

        // The game is the game it was: the spell was cast and resolved.
        t.Cast.Should().Equal("Lightning Bolt");
        t.Alice.LifeTotal.Should().Be(17);

        game.Entries.Should().NotBeEmpty();
        game.Entries.Should().OnlyContain(e => ReferenceEquals(e.Decision.For, t.Alice) || ReferenceEquals(e.Decision.For, t.Bob));
        game.Entries.Should().OnlyContain(e => e.Origin == AnswerOrigin.Decider, "a person's seat is never answered for");
        decisions.FallbacksTaken.Should().Be(0);
        decisions.Asked.Should().Be(game.Entries.Count);
        game.Entries.Select(e => e.Sequence).Should().BeInAscendingOrder().And.OnlyHaveUniqueItems();

        // CR 103.5 — each seat is asked to keep or mulligan, and keeps.
        game.Lines.Should().Contain(l => l.Contains("seat 0 ChooseMulligan (Mulligan)") && l.EndsWith("-> Keep"));
        game.Lines.Should().Contain(l => l.Contains("seat 1 ChooseMulligan (Mulligan)") && l.EndsWith("-> Keep"));

        // CR 601.2 — Bob's cast is his answer to a priority decision; the
        // target (601.2c) and the payment (601.2g-h) are decisions of his too.
        var bolt = game.Entries.Single(e => e.Decision is ChoosePriorityAction && e.Answer is PriorityAction.CastSpell);
        bolt.Decision.For.Should().BeSameAs(t.Bob);
        bolt.Describe().Should().Contain("-> cast Lightning Bolt#");
        var ofTheCast = game.Entries.SkipWhile(e => e.Sequence <= bolt.Sequence)
            .TakeWhile(e => e.Decision is not ChoosePriorityAction).ToList();
        ofTheCast.Should().HaveCount(2);
        var targets = ofTheCast.Single(e => e.Decision is ChooseTargets);
        targets.Decision.For.Should().BeSameAs(t.Bob);
        targets.Describe().Should().EndWith("-> [seat 0]");
        var payment = ofTheCast.Single(e => e.Decision is Pay);
        payment.Decision.For.Should().BeSameAs(t.Bob);
        ((Pay)payment.Decision).Request.Mana.ToBraceString().Should().Be("{R}");
        // The log shows the order the game asks in. Today the mana is asked for
        // before the targets (Majik-Gaming/majik#3556), so no order is held here.

        // CR 117 — both seats pass priority over and over.
        game.Entries.Count(e => e.Decision is ChoosePriorityAction && ReferenceEquals(e.Decision.For, t.Alice)
            && e.Answer is PriorityAction.PassAction).Should().BeGreaterThan(1);
    }

    [Fact]
    public async Task TheSameGamePlayedAgain_WritesTheSameLog()
    {
        var first = await BoltGameAsync();
        var again = await BoltGameAsync();

        again.Lines.Should().Equal(first.Lines);
    }
}
