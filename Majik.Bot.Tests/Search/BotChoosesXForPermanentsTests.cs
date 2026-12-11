using System.Reflection;
using FluentAssertions;
using Majik.Core.Api;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Random;
using Xunit;

namespace Majik.Bot.Tests.Search;

/// <summary>
/// #3961 — a permanent with X in its cost is cast with an X the bot chooses,
/// the largest its untapped mana pays: Walking Ballista's {X}{X} with four
/// lands is X = 2 (CR 107.3: each {X} is paid with X). Before the fix the
/// engine never asked and the bot's Ballistas entered as 0/0s and died. Real
/// games, deck-built cards, both seats the client's bot.
/// </summary>
public sealed class BotChoosesXForPermanentsTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    private static List<ICard> Deck(params (string Name, int Count)[] cards) =>
        cards.SelectMany(c => Enumerable.Range(0, c.Count)
                .Select(_ => DeckCardShellBuilder.Build(Repo.GetByName(c.Name)
                    ?? throw new InvalidOperationException($"no card named {c.Name}"))))
            .ToList();

    /// <summary>Forwards every call to the bot; records each X it chooses
    /// with the untapped lands it had, and each reversed action.</summary>
    public class Recorder : DispatchProxy
    {
        public IPlayerAgent Inner = null!;
        public Player Self = null!;
        public List<(string Card, int Untapped, int X)> Xs = new();
        public List<string> Reversed = new();
        /// <summary>At each priority decision: how many Walking Ballista casts the
        /// bot considered (LegalActionEnumerator) for its mana cost, and the
        /// largest X it could pay.</summary>
        public List<(int BallistaCasts, int LargestX)> Considered = new();

        protected override object? Invoke(MethodInfo? m, object?[]? args)
        {
            if (m!.Name == nameof(IPlayerAgent.ChoosePriorityActionAsync) && args![0] is Majik.Core.Game.GameContext pctx
                && Self.Zones.Hand.GetCards().FirstOrDefault(c => c.Name == "Walking Ballista") is { } inHand)
            {
                var casts = Majik.Bot.Search.LegalActionEnumerator.ForPriority(pctx, Self)
                    .OfType<Majik.Core.Players.Agents.PriorityAction.CastSpell>()
                    .Count(c => c.Card.Name == "Walking Ballista" && c.AlternativeCost is null);
                var largest = Majik.Bot.Search.XCastRule.LargestAffordableX(pctx, Self, inHand);
                lock (Considered) Considered.Add((casts, largest));
            }
            if (m!.Name == nameof(IPlayerAgent.NotifyActionReversed))
                lock (Reversed) Reversed.Add((string)args![0]!);
            object? result;
            try { result = m.Invoke(Inner, args); }
            catch (TargetInvocationException e) when (e.InnerException != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
                throw;
            }
            if (m.Name == nameof(IPlayerAgent.ChooseXAsync) && result is Task<int> x && args![1] is ICard source)
            {
                var untapped = Self.Zones.Battlefield.GetCards().Count(c => c.HasType(CardType.Land) && !((Permanent)c).IsTapped);
                return x.ContinueWith(t =>
                {
                    lock (Xs) Xs.Add((source.Name, untapped, t.Result));
                    return t.Result;
                }, TaskContinuationOptions.ExecuteSynchronously);
            }
            return result;
        }
    }

    /// <summary>
    /// #4085 — XCastRule.WastesTheCard is the one place the bot decides not to
    /// cast a permanent that does nothing at X = 0: with fewer than two lands
    /// (Walking Ballista's {X}{X} pays X = 0 only) the cast is not among the
    /// casts the bot considers at all, and it is considered once X = 1 can be paid.
    /// </summary>
    [Theory]
    [InlineData(3)]
    [InlineData(5)]
    public async Task WalkingBallista_IsNotConsidered_WhileOnlyXZeroIsAffordable(int seed)
    {
        var facade = GameFacade.Create("Alice", "Bob",
            Deck(("Wastes", 20), ("Walking Ballista", 20)),
            Deck(("Forest", 20), ("Grizzly Bears", 20)),
            cardRepo: Repo);
        var proxy = DispatchProxy.Create<IPlayerAgent, Recorder>();
        var recorder = (Recorder)(object)proxy;
        recorder.Inner = new BotPlayerAgent(facade.Alice, new BotConfig("Default", Strategy: "heuristic", RandomSeed: seed));
        recorder.Self = facade.Alice;
        facade.ReplaceAliceAgent(proxy);
        facade.ReplaceBobAgent(new BotPlayerAgent(facade.Bob, new BotConfig("Default", Strategy: "heuristic", RandomSeed: seed + 1)));

        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await facade.StartFullGameAsync(maxTurns: 8, ct: cts.Token, rng: new GameRandom(seed));
        await facade.FullGameTask!;

        recorder.Considered.Should().Contain(c => c.LargestX == 0, "the game has decisions with one land or none untapped");
        recorder.Considered.Where(c => c.LargestX == 0).Should().OnlyContain(c => c.BallistaCasts == 0,
            "a Ballista cast for X = 0 enters as a 0/0 and dies (CR 704.5f): the bot does not consider it (XCastRule.WastesTheCard)");
        recorder.Considered.Should().Contain(c => c.LargestX >= 1 && c.BallistaCasts > 0, "with X = 1 payable the cast is considered");
    }

    [Theory]
    [InlineData(3)]
    [InlineData(5)]
    public async Task WalkingBallista_IsCastWithTheLargestXItsLandsPay(int seed)
    {
        var facade = GameFacade.Create("Alice", "Bob",
            Deck(("Wastes", 20), ("Walking Ballista", 20)),
            Deck(("Forest", 20), ("Grizzly Bears", 20)),
            cardRepo: Repo);
        var proxy = DispatchProxy.Create<IPlayerAgent, Recorder>();
        var recorder = (Recorder)(object)proxy;
        recorder.Inner = new BotPlayerAgent(facade.Alice, new BotConfig("Default", Strategy: "heuristic", RandomSeed: seed));
        recorder.Self = facade.Alice;
        facade.ReplaceAliceAgent(proxy);
        facade.ReplaceBobAgent(new BotPlayerAgent(facade.Bob, new BotConfig("Default", Strategy: "heuristic", RandomSeed: seed + 1)));
        var entered = new List<int>();
        facade.EventBus.Subscribe<Majik.Core.Events.CardMovedEvent>(e =>
        {
            if (e.ToZone == Majik.Core.Zones.ZoneType.Battlefield && e.Card is Permanent { Name: "Walking Ballista" } p
                && ReferenceEquals(p.Controller, facade.Alice))
                lock (entered) entered.Add(p.Counters.Count(Majik.Core.Counters.CounterType.PlusOnePlusOne));
        });

        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await facade.StartFullGameAsync(maxTurns: 8, ct: cts.Token, rng: new GameRandom(seed));
        await facade.FullGameTask!;

        var ballistas = recorder.Xs.Where(x => x.Card == "Walking Ballista").ToList();
        ballistas.Should().NotBeEmpty("the engine asks X for a permanent with {X} in its cost (CR 601.2b)");
        ballistas.Should().Contain(x => x.X > 0, "with two or more lands the bot casts it with X > 0");
        ballistas.Should().NotContain(x => x.X == 0, "a Ballista cast with X = 0 enters as a 0/0 and dies: the bot does not cast it (XCastRule)");
        foreach (var (_, untapped, x) in ballistas)
            x.Should().Be(untapped / 2, $"with {untapped} untapped lands the largest X {{X}}{{X}} can be paid with is {untapped / 2}");
        recorder.Reversed.Should().NotContain(r => r.Contains("mana payment failed"), "the X chosen is one the bot can pay");
        entered.Where(n => n > 0).Should().NotBeEmpty("a Ballista cast with X > 0 enters with X +1/+1 counters");
        entered.Should().NotContain(0);
    }

    /// <summary>#4009 — Chalice of the Void's X is the mana value it should
    /// lock, not the most mana: against a deck of one-mana spells the bot
    /// casts it with X = 1, however many lands it has.</summary>
    [Theory]
    [InlineData(3)]
    [InlineData(5)]
    public async Task ChaliceOfTheVoid_IsCastWithTheXThatLocksTheOpponentsSpells(int seed)
    {
        var facade = GameFacade.Create("Alice", "Bob",
            Deck(("Wastes", 24), ("Chalice of the Void", 16)),
            Deck(("Mountain", 20), ("Lightning Bolt", 20)),
            cardRepo: Repo);
        var proxy = DispatchProxy.Create<IPlayerAgent, Recorder>();
        var recorder = (Recorder)(object)proxy;
        recorder.Inner = new BotPlayerAgent(facade.Alice, new BotConfig("Default", Strategy: "heuristic", RandomSeed: seed));
        recorder.Self = facade.Alice;
        facade.ReplaceAliceAgent(proxy);
        facade.ReplaceBobAgent(new BotPlayerAgent(facade.Bob, new BotConfig("Default", Strategy: "heuristic", RandomSeed: seed + 1)));

        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await facade.StartFullGameAsync(maxTurns: 8, ct: cts.Token, rng: new GameRandom(seed));
        await facade.FullGameTask!;

        var chalices = recorder.Xs.Where(x => x.Card == "Chalice of the Void").ToList();
        chalices.Should().Contain(x => x.Untapped >= 4, "the bot casts Chalice with four or more lands untapped");
        chalices.Where(x => x.Untapped >= 2).Should().OnlyContain(x => x.X == 1,
            "Lightning Bolt has mana value 1; X = 1 locks it, a larger X locks nothing");
    }

    private static (GameFacade Facade, Recorder Recorder) Table(int seed, List<ICard> alice, List<ICard> bob)
    {
        var facade = GameFacade.Create("Alice", "Bob", alice, bob, cardRepo: Repo);
        var proxy = DispatchProxy.Create<IPlayerAgent, Recorder>();
        var recorder = (Recorder)(object)proxy;
        recorder.Inner = new BotPlayerAgent(facade.Alice, new BotConfig("Default", Strategy: "heuristic", RandomSeed: seed));
        recorder.Self = facade.Alice;
        facade.ReplaceAliceAgent(proxy);
        facade.ReplaceBobAgent(new BotPlayerAgent(facade.Bob, new BotConfig("Default", Strategy: "heuristic", RandomSeed: seed + 1)));
        return (facade, recorder);
    }

    /// <summary>Chalice of the Void at X = 0 locks only mana-value-0 spells.
    /// Against a deck whose only mana-value-0 objects are tokens (never cast),
    /// the bot never casts it with X = 0, at one land or many.</summary>
    [Theory]
    [InlineData(3)]
    [InlineData(5)]
    public async Task ChaliceOfTheVoid_IsNotCastWithXZero_AgainstTokens(int seed)
    {
        var (facade, recorder) = Table(seed,
            Deck(("Wastes", 24), ("Chalice of the Void", 16)),
            Deck(("Plains", 20), ("Raise the Alarm", 20)));

        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await facade.StartFullGameAsync(maxTurns: 8, ct: cts.Token, rng: new GameRandom(seed));
        await facade.FullGameTask!;

        var chalices = recorder.Xs.Where(x => x.Card == "Chalice of the Void").ToList();
        chalices.Should().NotBeEmpty();
        chalices.Should().OnlyContain(x => x.X >= 1, "Soldier tokens are not spells cast; X = 0 would lock nothing");
    }

    /// <summary>Sunburst counts colors spent. Wastes cannot buy a charge counter.</summary>
    [Theory]
    [InlineData("Wastes", false)]
    [InlineData("Mountain", true)]
    public async Task EngineeredExplosives_PaysPositiveXOnlyWithColoredMana(string land, bool colored)
    {
        var (facade, recorder) = Table(3,
            Deck((land, 24), ("Engineered Explosives", 16)),
            Deck(("Forest", 20), ("Grizzly Bears", 20)));

        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await facade.StartFullGameAsync(maxTurns: 8, ct: cts.Token, rng: new GameRandom(3));
        await facade.FullGameTask!;

        var explosives = recorder.Xs.Where(x => x.Card == "Engineered Explosives").ToList();
        explosives.Should().NotBeEmpty();
        if (colored) explosives.Should().Contain(x => x.X > 0);
        else explosives.Should().OnlyContain(x => x.X == 0);
    }
}
