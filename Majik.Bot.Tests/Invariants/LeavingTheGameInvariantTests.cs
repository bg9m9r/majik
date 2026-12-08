using FluentAssertions;
using Majik.Bot.Decks;
using Majik.Bot.Tests.FullGameGate;
using Majik.Core.Abilities;
using Majik.Core.Api;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Random;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Bot.Tests.Invariants;

/// <summary>
/// #4778 — CR 800.4a, 800.4k: the invariant for a player who has left a game
/// that goes on. It finds nothing in bot games of three and four seats played
/// to a winner, and finds each broken state made by hand.
/// </summary>
public sealed class LeavingTheGameInvariantTests(ITestOutputHelper output)
{
    private static readonly ICardRepository Repo = new EmbeddedCardRepository();

    private static List<ICard> Deck(string archetype) => BotDeckCatalog.Get(archetype)
        .Select(n => DeckCardShellBuilder.Build(Repo.GetByName(n) ?? throw new InvalidOperationException($"not in seed: {n}")))
        .ToList();

    // The bot names the first other player as the player it attacks, also one
    // who has left; the engine refuses that declaration (CR 508.1b) and reports
    // it. The bot at a table is Majik-Gaming/majik#4784.
    [ExpectsContainedFault]
    [Theory]
    [InlineData(3, 1)]
    [InlineData(4, 2)]
    public async Task ABotGame_IsPlayedOnAsPlayersLeave_ToAWinner_WithNoInvariantBroken(int seats, int seed)
    {
        // The decks a player can be offered, dealt round the table.
        var offered = BotDeckCatalog.Archetypes.OrderBy(a => a, StringComparer.Ordinal).ToList();
        var decks = Enumerable.Range(0, seats).Select(i => offered[i % offered.Count]).ToList();
        var monitor = new InvariantMonitor();
        using var facade = GameFacade.Create(new GameSetup(
            decks.Select((deck, i) => new SeatSetup($"{deck}-{i + 1}", Deck(deck))).ToList(),
            Repo,
            new GameOptions { Observers = [monitor] }));
        foreach (var (player, deck) in facade.Seats.Zip(decks))
            facade.ReplaceAgent(player.Id, monitor.Watch(FullGameGateRunner.CreateAgent(player, deck, seed), player));
        // Every contained fault on this test's flow, to check that the only
        // ones are the bot's declaration against a player who left (#4784).
        var faults = new List<string>();
        var ours = new AsyncLocal<bool> { Value = true };
        void Record(Exception ex, string context)
        {
            if (ours.Value) lock (faults) faults.Add($"{context}: {ex.GetType().Name}: {ex.Message}");
        }
        GameFacade.ContainedFaultReported += Record;
        var turnsBegun = new List<(Player Player, bool HadLeft)>();
        facade.EventBus.Subscribe<TurnStartedEvent>(t => turnsBegun.Add((t.Player, t.Player.HasLost)));

        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        await facade.StartFullGameAsync(maxTurns: 400, ct: cts.Token, rng: new GameRandom(seed));
        GameDriver.GameResult result;
        try
        {
            result = await facade.FullGameTask!;
        }
        finally
        {
            GameFacade.ContainedFaultReported -= Record;
        }
        monitor.GameEnded();
        lock (faults)
        {
            foreach (var fault in faults) output.WriteLine("contained fault: " + fault);
        }

        output.WriteLine($"{seats} seats: {result.TurnsPlayed} turns, winner {result.Winner?.Name ?? "none"}");
        foreach (var row in result.Standing.Rows)
            output.WriteLine($"  {row.Place}. {row.Player.Name} {row.Left?.ToString() ?? "in the game"} (turn {row.LeftOnTurn})");

        result.Winner.Should().NotBeNull("the players still in the game play on until one is left (CR 104.2a)");
        result.Standing.Winner.Should().BeSameAs(result.Winner);
        facade.Seats.Should().HaveCount(seats);
        result.Standing.Rows.Should().HaveCount(seats);
        result.Standing.Rows[0].Player.Should().BeSameAs(result.Winner);
        result.Standing.Rows.Skip(1).Should().OnlyContain(r => r.Left != null && r.LeftOnTurn != null);
        result.Standing.Rows.Select(r => r.Place).Should().BeInAscendingOrder();
        turnsBegun.Should().NotContain(t => t.HadLeft, "CR 800.4k: no turn begins for a player who has left");
        // The marker allows contained faults; only #4784's may occur: a bot
        // declaring an attack on a player who has left, refused (CR 508.1b).
        var left = result.Standing.Rows.Where(r => r.Left != null).Select(r => r.Player.Name).ToList();
        lock (faults)
        {
            faults.Should().OnlyContain(
                f => f.Contains("IllegalCombatDeclarationException") && f.Contains("(CR 508.1b)")
                     && left.Any(name => f.Contains($"can't attack {name} (CR 508.1b)")),
                "the only contained fault expected is the bot attacking a player who left (#4784)");
        }
        monitor.ChecksRun.Should().BeGreaterThan(0);
        monitor.Violations.Where(v => !InvariantAllowList.TryGetIssue(v.Key, out _)).Should().BeEmpty();
    }

    // ── Each broken state is found ──────────────────────────────────────────

    private readonly GameFacade _facade = GameFacade.Create(new GameSetup(
        [
            new SeatSetup("A", Array.Empty<ICard>()), new SeatSetup("B", Array.Empty<ICard>()),
            new SeatSetup("C", Array.Empty<ICard>()),
        ],
        Repo,
        new GameOptions()));

    private Majik.Core.Game.Game TheGame => _facade.Seats[0].Game!;
    private Player A => _facade.Seats[0];
    private Player B => _facade.Seats[1];

    private InvariantContext Context(CheckPoint point = CheckPoint.StepEnd) => new()
    {
        Services = TheGame.Services,
        Players = _facade.Seats,
        StartingCards = new Dictionary<Guid, (string Name, Player Owner)>(),
        Step = StepStateType.PreCombatMain,
        Turn = 1,
        Point = point,
        Stack = TheGame.Services.Stack,
    };

    private Creature Bear(Player owner)
    {
        var card = new Creature("Bear", "{1}{G}", 2, 2);
        card.SetOwner(owner);
        card.SetController(owner);
        return card;
    }

    private static IEnumerable<string> Kinds(InvariantContext game) =>
        new DepartedPlayerInvariant().Check(game).Select(f => f.Kind);

    [Fact]
    public void APlayerWhoLeftAsTheGameWentOn_HasNothingInIt()
    {
        var owned = Bear(B);
        _facade.Place(B, owned, ZoneType.Battlefield);
        var inHand = Bear(B);
        _facade.Place(B, inHand, ZoneType.Hand);

        TheGame.Leave(B, LeaveReason.Lost);

        owned.HasLeftTheGame.Should().BeTrue();
        Kinds(Context()).Should().BeEmpty();
        new CardZoneInvariant().Check(new InvariantContext
        {
            Services = TheGame.Services,
            Players = _facade.Seats,
            StartingCards = new Dictionary<Guid, (string Name, Player Owner)>
            {
                [owned.InstanceId] = ("Bear", B), [inHand.InstanceId] = ("Bear", B),
            },
        }).Should().BeEmpty("CR 800.4a: the cards of a player who left are in no zone, and that is not a card lost");
    }

    [Fact]
    public void AnObjectOwnedOrControlledByAPlayerWhoLeft_IsFound()
    {
        TheGame.Leave(B, LeaveReason.Lost);
        // Put back by hand: a legal game cannot.
        var owned = Bear(B);
        A.Zones.Graveyard.AddCard(owned);
        typeof(Card).GetProperty(nameof(Card.Owner))!.SetValue(owned, B);
        var controlled = Bear(A);
        _facade.Place(A, controlled, ZoneType.Battlefield);
        typeof(Card).GetField("_controller", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .SetValue(controlled, B);
        TheGame.Services.Stack.Push(new TriggeredAbility(controlled, B,
            new EventTriggerCondition<TurnStartedEvent>((_, _) => false)));

        Kinds(Context()).Should().BeEquivalentTo(
            "owned-by-a-player-who-left|Graveyard", "controlled-by-a-player-who-left", "stack-object-of-a-player-who-left");
    }

    [Fact]
    public void ATurnOrAPriorityActionForAPlayerWhoLeft_IsFound()
    {
        TheGame.Leave(B, LeaveReason.Conceded);
        var game = Context(CheckPoint.Priority);
        game.AskedForPriority = B;
        game.TurnsBegunForAPlayerWhoHadLeft.Add((B, 2));

        Kinds(game).Should().BeEquivalentTo("turn-of-a-player-who-left", "priority-of-a-player-who-left");

        game.AskedForPriority = A;
        game.TurnsBegunForAPlayerWhoHadLeft.Clear();
        Kinds(game).Should().BeEmpty();
    }

    [Fact]
    public void ThePlayerWhoseLeavingEndedTheGame_KeepsTheirCards()
    {
        var owned = Bear(B);
        _facade.Place(B, owned, ZoneType.Battlefield);
        TheGame.Leave(_facade.Seats[2], LeaveReason.Lost);
        TheGame.Leave(B, LeaveReason.Lost);

        owned.Zone.Should().Be(ZoneType.Battlefield, "CR 104.2a: the game was over as B left it");
        Kinds(Context()).Should().BeEmpty();
    }
}
