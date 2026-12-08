using System.Reflection;
using FluentAssertions;
using Majik.Core.Api;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Random;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Bot.Tests;

/// <summary>
/// #4860 — the bot pays delve (CR 702.66), improvise (CR 702.126), convoke
/// (CR 702.51) and escape (CR 702.138) through the path a player uses: the
/// cast is on the offered list because the cards or permanents can pay part
/// of it, and the bot answers the same prompt (<c>TotalCostPaymentPolicy</c>,
/// <c>GraveyardExileCostPolicy</c>). Real games, both seats the client's bot,
/// from a position in which mana alone cannot pay.
/// </summary>
public sealed class BotPaysWithCardsTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    private sealed record Side(string[]? Hand = null, string[]? Battlefield = null, string[]? Graveyard = null);

    private sealed class Game
    {
        public required GameFacade Facade { get; init; }
        public List<string> Cast { get; } = new();
        public List<string> Reversed { get; } = new();
        public Player Alice => Facade.Alice;
        public ICard Card(string name) =>
            new[] { ZoneType.Hand, ZoneType.Graveyard, ZoneType.Exile, ZoneType.Battlefield, ZoneType.Library, ZoneType.Stack }
                .SelectMany(z => Alice.Zones.GetZone(z).GetCards()).First(c => c.Name == name);
    }

    /// <summary>The bot, except that it keeps the opening hand (the position
    /// under test is in it) and every reversed action is recorded.</summary>
    public class KeepsItsHand : DispatchProxy
    {
        public IPlayerAgent Inner = null!;
        public List<string> Reversed = new();
        protected override object? Invoke(MethodInfo? m, object?[]? args)
        {
            if (m!.Name == nameof(IPlayerAgent.ChooseMulliganAsync)) return Task.FromResult(MulliganDecision.Keep);
            if (m.Name == nameof(IPlayerAgent.NotifyActionReversed))
                lock (Reversed) Reversed.Add((string)args![0]!);
            try { return m.Invoke(Inner, args); }
            catch (TargetInvocationException e) when (e.InnerException != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
                throw;
            }
        }
    }

    private static async Task<Game> Play(Side alice, Side bob, int seed = 5)
    {
        static ICard Shell(string name) => DeckCardShellBuilder.Build(Repo.GetByName(name)
            ?? throw new InvalidOperationException($"no card named {name}"));
        static List<ICard> Deck(Side s) =>
            Enumerable.Range(0, 20).Select(_ => Shell("Wastes"))
                .Concat((s.Hand ?? []).Concat(s.Battlefield ?? []).Concat(s.Graveyard ?? []).Select(Shell)).ToList();

        var facade = GameFacade.Create("Alice", "Bob", Deck(alice), Deck(bob), cardRepo: Repo);
        void Put(Player p, Side s)
        {
            var library = p.Zones.Library.GetCards().ToList();
            ICard Take(string name)
            {
                var card = library.First(c => c.Name == name);
                library.Remove(card);
                return card;
            }
            foreach (var n in s.Hand ?? []) facade.Place(p, Take(n), ZoneType.Hand);
            foreach (var n in s.Graveyard ?? []) facade.Place(p, Take(n), ZoneType.Graveyard);
            foreach (var n in s.Battlefield ?? []) facade.Place(p, Take(n), ZoneType.Battlefield);
        }
        Put(facade.Alice, alice);
        Put(facade.Bob, bob);

        var game = new Game { Facade = facade };
        var proxy = DispatchProxy.Create<IPlayerAgent, KeepsItsHand>();
        var seat = (KeepsItsHand)(object)proxy;
        seat.Inner = new BotPlayerAgent(facade.Alice, new BotConfig("Default", Strategy: "heuristic", RandomSeed: seed));
        seat.Reversed = game.Reversed;
        facade.ReplaceAliceAgent(proxy);
        facade.ReplaceBobAgent(new BotPlayerAgent(facade.Bob, new BotConfig("Default", Strategy: "heuristic", RandomSeed: seed + 1)));
        facade.EventBus.Subscribe<SpellCastEvent>(e =>
        {
            if (ReferenceEquals(e.Spell.Controller, facade.Alice)) lock (game.Cast) game.Cast.Add(e.Spell.Card.Name);
        });

        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await facade.StartFullGameAsync(firstPlayerSlot: 0, maxTurns: 1, ct: cts.Token, rng: new GameRandom(seed));
        await facade.FullGameTask!;
        return game;
    }

    [Fact]
    public async Task Delve_TheBotExilesGraveyardCardsToCastWhatItsManaCannotPay()
    {
        var g = await Play(
            new Side(Hand: new[] { "Tasigur, the Golden Fang" }, Battlefield: new[] { "Swamp", "Swamp" },
                Graveyard: new[] { "Opt", "Shock", "Opt", "Shock", "Opt" }),
            new Side());

        g.Reversed.Should().BeEmpty();
        g.Cast.Should().Contain("Tasigur, the Golden Fang", "two Swamps and the graveyard pay {5}{B}");
        g.Card("Tasigur, the Golden Fang").Zone.Should().Be(ZoneType.Battlefield);
        g.Alice.Zones.Exile.GetCards().Count().Should().BeGreaterThanOrEqualTo(4, "each exiled card paid for {1}");
    }

    [Fact]
    public async Task Improvise_TheBotTapsArtifactsToCastWhatItsManaCannotPay()
    {
        var g = await Play(
            new Side(Hand: new[] { "Kappa Cannoneer" },
                Battlefield: new[] { "Island", "Island", "Ornithopter", "Ornithopter", "Ornithopter", "Ornithopter" }),
            new Side());

        g.Reversed.Should().BeEmpty();
        g.Cast.Should().Contain("Kappa Cannoneer", "two Islands and four artifacts pay {5}{U}");
        g.Card("Kappa Cannoneer").Zone.Should().Be(ZoneType.Battlefield);
        g.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Where(p => p.Name == "Ornithopter")
            .Should().OnlyContain(p => p.IsTapped, "each tapped artifact paid for {1}");
    }

    /// <summary>The full-game gate's finding on this change: with a Lotus Bloom
    /// the bot's mana pays Whir of Invention only by naming the Bloom (auto-pay
    /// never sacrifices a source). The improvise prompt's hint must count that
    /// mana as the offer and the bot do, or the bot taps the Bloom for {1} and
    /// the cast is reversed for want of the mana it would have made.</summary>
    [Fact]
    public async Task Improvise_TheBotKeepsAManaSourceItMustNameToPayTheRest()
    {
        var g = await Play(
            new Side(Hand: new[] { "Whir of Invention" },
                Battlefield: new[] { "Island", "Island", "Lotus Bloom", "Goblin Charbelcher" }),
            new Side());

        g.Reversed.Should().BeEmpty();
        g.Cast.Should().Contain("Whir of Invention", "two Islands and Lotus Bloom's three mana pay {X}{U}{U}{U}");
    }

    [Fact]
    public async Task Convoke_TheBotTapsCreaturesAndPaysOnlyTheRest()
    {
        var g = await Play(
            new Side(Hand: new[] { "Conclave Tribunal" },
                Battlefield: new[] { "Plains", "Plains", "Grizzly Bears", "Savannah Lions" }),
            new Side(Battlefield: new[] { "Craw Wurm" }));

        g.Reversed.Should().BeEmpty();
        g.Cast.Should().Contain("Conclave Tribunal", "two Plains and two creatures pay {3}{W} (#3858)");
        g.Card("Conclave Tribunal").Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    public async Task Escape_TheBotCastsFromItsGraveyardExilingOtherCards()
    {
        var g = await Play(
            new Side(Battlefield: new[] { "Mountain", "Mountain", "Mountain", "Mountain" },
                Graveyard: new[] { "Phoenix of Ash", "Opt", "Shock", "Opt", "Shock" }),
            new Side());

        g.Reversed.Should().BeEmpty();
        g.Cast.Should().Contain("Phoenix of Ash", "the escape is on the offered list");
        var phoenix = (Permanent)g.Card("Phoenix of Ash");
        phoenix.Zone.Should().Be(ZoneType.Battlefield);
        phoenix.Counters.Count(Majik.Core.Counters.CounterType.PlusOnePlusOne).Should().Be(1, "it escaped (CR 702.138c)");
        g.Alice.Zones.Exile.GetCards().Should().HaveCount(3, "exile three other cards");
    }
}
