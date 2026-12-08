using System.Collections.Concurrent;
using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Random;
using Majik.Core.Zones;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// Review of #3931 (R1) — the client's bot under a tax or a minimum casts only
/// what it can pay: the offer and the bot's X read the total cost with every
/// tax and minimum applied (CR 601.2f), X = 0 while X is unchosen, and the
/// bot's X is the largest whose total it can pay
/// (<see cref="Majik.Core.Costs.CostReduction.LargestAffordableX"/>). Before
/// the fix, with Trinisphere out, Wrath of the Skies, March of Wretched Sorrow
/// and Green Sun's Zenith were offered and chosen, then reversed at payment.
/// 50 real games: every built-in deck, once with Trinisphere on the
/// opponent's side and once with Damping Sphere on its own, both placed
/// before turn 1; both seats the client's bot.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class BotCastsUnderCostModifiersTests(ITestOutputHelper output)
{
    private static readonly EmbeddedCardRepository Repo = new();

    private static List<ICard> Deck(IEnumerable<string> names) =>
        names.Select(n => DeckCardShellBuilder.Build(Repo.GetByName(n)
            ?? throw new InvalidOperationException($"not in the card data: {n}"))).ToList();

    private static void PutFromLibrary(GameFacade f, Majik.Core.Players.Player p, string name)
    {
        var card = p.Zones.Library.GetCards().First(c => c.Name == name);
        p.Zones.Library.RemoveCard(card);
        StartingPosition.Put(f, p, card, ZoneType.Battlefield);
    }

    /// <summary>A suspended card's free cast (CR 702.62a) that a tax or a
    /// minimum makes cost mana: the bot answers yes to casting it without the
    /// mana, and the cast is refused at payment. Not an offer of this PR's
    /// calculation; filed as #3868. Shrink-only. The same class for cascade:
    /// Ice-Fang Coatl cascaded from Shardless Agent under Trinisphere with the
    /// lands tapped (RubyStorm vs SultaiMidrange, seed 44), #4102. Birthing
    /// Ritual is the same cascade (seeds 39 and 40; the seeds follow the deck
    /// list, which #4699 shortened).</summary>
    private static readonly string[] SuspendCastsNotYetChecked = ["Birthing Ritual", "Crashing Footfalls", "Ice-Fang Coatl", "Living End"];

    [Fact]
    public async Task UnderTrinisphereOrDampingSphere_TheBotNeverChoosesACastItCannotPay()
    {
        var decks = Majik.Bot.Decks.BotDeckCatalog.AllArchetypes.OrderBy(a => a, StringComparer.Ordinal).ToList();
        var games = decks.SelectMany((d, i) => new[] { (Deck: d, Opponent: decks[(i + 1) % decks.Count], Piece: "Trinisphere"), (Deck: d, Opponent: decks[(i + 2) % decks.Count], Piece: "Damping Sphere") }).ToList();
        games.Should().HaveCount(2 * decks.Count);
        var reversed = new ConcurrentBag<string>();
        var reasons = new ConcurrentBag<string>();
        var played = 0;

        await Parallel.ForEachAsync(games.Select((g, i) => (g, i)), new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (gi, _) =>
        {
            var ((deck, opponent, piece), seed) = gi;
            var facade = GameFacade.Create("A", "B",
                Deck(Majik.Bot.Decks.BotDeckCatalog.Get(deck).Append(piece)),
                Deck(Majik.Bot.Decks.BotDeckCatalog.Get(opponent).Append(piece)), cardRepo: Repo);
            facade.ReplaceAliceAgent(Reasons.Wrap(Majik.Bot.BotSeat.Create(facade.Alice, deck, seed), reasons));
            facade.ReplaceBobAgent(Reasons.Wrap(Majik.Bot.BotSeat.Create(facade.Bob, opponent, seed), reasons));
            // Trinisphere taxes both players from the opponent's side; Damping
            // Sphere sits on the deck's own side.
            PutFromLibrary(facade, piece == "Trinisphere" ? facade.Bob : facade.Alice, piece);

            // A card moved to the stack and back without being cast: a cast
            // reversed (the gate's NoChange|Reversed signature).
            var onStack = new HashSet<ICard>();
            facade.EventBus.Subscribe<SpellCastEvent>(e => { lock (onStack) onStack.Remove(e.Spell.Card); });
            facade.EventBus.Subscribe<CardMovedEvent>(e =>
            {
                lock (onStack)
                {
                    if (e.ToZone == ZoneType.Stack) onStack.Add(e.Card);
                    else if (e.FromZone == ZoneType.Stack && onStack.Remove(e.Card))
                        reversed.Add($"{deck} vs {opponent} ({piece}): {e.Card.Name}");
                }
            });

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            try
            {
                await facade.StartFullGameAsync(firstPlayerSlot: Majik.Bot.BotSeat.FirstPlayerSlot(seed), maxTurns: 25,
                    ct: cts.Token, rng: new GameRandom(seed));
                await facade.FullGameTask!;
            }
            catch (OperationCanceledException) { }
            Interlocked.Increment(ref played);
        });

        foreach (var r in reversed.OrderBy(r => r, StringComparer.Ordinal)) output.WriteLine(r);
        foreach (var r in reasons.Distinct().OrderBy(r => r, StringComparer.Ordinal)) output.WriteLine("reason: " + r);
        played.Should().Be(games.Count);
        reasons.Where(r => r.Contains("mana payment failed", StringComparison.Ordinal))
            .Where(r => !SuspendCastsNotYetChecked.Any(n => r.Contains(n, StringComparison.Ordinal)))
            .Should().BeEmpty("the bot is offered, and chooses, only casts whose total cost it can pay (CR 601.2f, 601.2h)");
    }

    /// <summary>Forwards every call to the bot and records why an action was reversed.</summary>
    public class Reasons : System.Reflection.DispatchProxy
    {
        private Majik.Core.Players.Agents.IPlayerAgent _inner = null!;
        private ConcurrentBag<string> _bag = null!;

        public static Majik.Core.Players.Agents.IPlayerAgent Wrap(Majik.Core.Players.Agents.IPlayerAgent inner, ConcurrentBag<string> bag)
        {
            var proxy = Create<Majik.Core.Players.Agents.IPlayerAgent, Reasons>();
            var r = (Reasons)(object)proxy;
            r._inner = inner;
            r._bag = bag;
            return proxy;
        }

        protected override object? Invoke(System.Reflection.MethodInfo? m, object?[]? args)
        {
            if (m!.Name == nameof(Majik.Core.Players.Agents.IPlayerAgent.NotifyActionReversed)) _bag.Add((string)args![0]!);
            try { return m.Invoke(_inner, args); }
            catch (System.Reflection.TargetInvocationException e) when (e.InnerException != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
                throw;
            }
        }
    }
}
