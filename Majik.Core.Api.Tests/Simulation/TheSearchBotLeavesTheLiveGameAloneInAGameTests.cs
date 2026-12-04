using System.Collections.Concurrent;
using System.Reflection;
using System.Text;
using FluentAssertions;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Players.Agents;
using Majik.Core.Random;
using Majik.Core.Zones;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests.Simulation;

/// <summary>
/// #4148 — real games: the client's bot seat with the search policy
/// (<c>BotSeat.Create(..., strategy: "mcts")</c>) plays Bob, a bot seat
/// plays Alice. The live game is snapshotted when Bob is asked for a decision
/// and again when his answer comes back, before the engine applies it, so
/// any difference was made by his search's simulated games. The live bus
/// must receive nothing while he thinks.
///
/// <para>The card under test starts on both battlefields (placed before
/// turn 1), so the search's copies use it from the first decision:
/// Sunbaked Canyon ("{T}, Pay 1 life: Add {R} or {W}": the live Canyon was
/// tapped and the live players paid the life), Fulminator Mage (sacrifice
/// as a cost: the live Mage went to the graveyard), Psychic Frog (discard a
/// card as a cost, a +1/+1 counter: the live hand lost a card and the live
/// Frog got the counter; its combat-damage draw moved a live library card
/// to hand).</para>
///
/// <para>One seed, four turns, 20 search iterations a decision: on main each
/// case fails at every seed tried (1 to 3) with these settings, and search-bot
/// games are the costliest tests in CI (#4209).</para>
/// </summary>
public sealed class TheSearchBotLeavesTheLiveGameAloneInAGameTests(ITestOutputHelper output)
{
    private static readonly EmbeddedCardRepository Repo = new();

    [Theory]
    [InlineData("Burn", "Sunbaked Canyon")]
    [InlineData("BorosLandDestruction", "Fulminator Mage")]
    [InlineData("DimirMidrange", "Psychic Frog")]
    [InlineData("DimirMidrange", "Agna Qel'a")]
    public async Task WhileTheSearchBotThinks_TheLiveGameDoesNotChange(string deck, string card)
    {
        var changes = new List<string>();
        var events = new ConcurrentBag<string>();
        var asked = 0;
        for (var seed = 1; seed <= 1; seed++)
        {
            var f = GameFacade.Create("Alice", "Bob", Cards(deck), Cards(deck), cardRepo: Repo);
            foreach (var p in new[] { f.Alice, f.Bob })
            {
                var c = p.Zones.Library.GetCards().First(x => x.Name == card);
                p.Zones.Library.RemoveCard(c);
                StartingPosition.Put(f, p, c, ZoneType.Battlefield);
            }
            var thinking = false;
            f.EventBus.SubscribeAll(e => { if (Volatile.Read(ref thinking)) events.Add($"seed {seed}: {e.GetType().Name}"); });
            f.ReplaceAliceAgent(Majik.Bot.BotSeat.Create(f.Alice, deck, seed));
            var bob = Majik.Bot.BotSeat.Create(f.Bob,
                Majik.Bot.BotSeat.ConfigFor(deck, seed, "mcts") with { MaxMctsIterations = 20, SearchConcurrency = 1 });
            f.ReplaceBobAgent(Watch.Wrap(bob, () => Snapshot(f), on => Volatile.Write(ref thinking, on),
                (m, diff) => { lock (changes) changes.Add($"seed {seed} {m}: {diff}"); }, () => Interlocked.Increment(ref asked)));
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(180));
            try
            {
                await f.StartFullGameAsync(firstPlayerSlot: Majik.Bot.BotSeat.FirstPlayerSlot(seed), maxTurns: 4,
                    ct: cts.Token, rng: new GameRandom(seed), logicalClock: StartingPosition.ClockFor(f));
                await f.FullGameTask!;
            }
            catch (OperationCanceledException) { }
        }
        output.WriteLine($"{deck} / {card}: {asked} decisions asked of the search bot");
        foreach (var c in changes.Take(20)) output.WriteLine("CHANGED " + c);
        foreach (var e in events.Distinct().Take(20)) output.WriteLine("LIVE EVENT " + e);
        asked.Should().BeGreaterThan(0);
        changes.Should().BeEmpty($"the search's simulated games act on their own copies, never the live game ({card})");
        events.Should().BeEmpty("nothing in a simulated game publishes on the live game's bus");
    }

    private static List<ICard> Cards(string deck) =>
        Majik.Bot.Decks.BotDeckCatalog.Get(deck).Select(n => DeckCardShellBuilder.Build(Repo.GetByName(n)!)).ToList();

    /// <summary>Life, poison, and every card's zone, controller, tapped state, counters and damage.</summary>
    private static string Snapshot(GameFacade f)
    {
        var s = new StringBuilder();
        foreach (var p in new[] { f.Alice, f.Bob })
        {
            s.AppendLine($"{p.Name} life {p.LifeTotal} poison {p.PoisonCounters}");
            foreach (var zone in Enum.GetValues<ZoneType>().Where(z => z != ZoneType.None))
                foreach (var c in p.Zones.GetZone(zone).GetCards())
                {
                    s.Append($"{p.Name} {zone} {c.Name} {c.InstanceId} controller {c.Controller?.Name}");
                    if (c is Permanent perm)
                        s.Append($" tapped {perm.IsTapped} counters {string.Join(",", perm.Counters.All.Where(kv => kv.Value != 0).Select(kv => $"{kv.Key}={kv.Value}"))}");
                    if (c is Creature cr) s.Append($" damage {cr.Damage}");
                    s.AppendLine();
                }
        }
        return s.ToString();
    }

    /// <summary>Forwards every call to the bot; around each decision, snapshots the live game.</summary>
    public class Watch : DispatchProxy
    {
        private IPlayerAgent _inner = null!;
        private Func<string> _snap = null!;
        private Action<bool> _thinking = null!;
        private Action<string, string> _changed = null!;
        private Action _asked = null!;

        public static IPlayerAgent Wrap(IPlayerAgent inner, Func<string> snap, Action<bool> thinking,
            Action<string, string> changed, Action asked)
        {
            var proxy = Create<IPlayerAgent, Watch>();
            var w = (Watch)(object)proxy;
            (w._inner, w._snap, w._thinking, w._changed, w._asked) = (inner, snap, thinking, changed, asked);
            return proxy;
        }

        protected override object? Invoke(MethodInfo? m, object?[]? args)
        {
            var decision = !m!.Name.StartsWith("Notify", StringComparison.Ordinal) && m.ReturnType != typeof(void);
            var before = decision ? _snap() : null;
            if (decision) { _asked(); _thinking(true); }
            object? r;
            try { r = m.Invoke(_inner, args); }
            catch (TargetInvocationException e) when (e.InnerException != null)
            {
                _thinking(false);
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
                throw;
            }
            if (!decision) return r;
            void Done()
            {
                _thinking(false);
                var after = _snap();
                if (after == before) return;
                var was = before!.Split('\n'); var now = after.Split('\n');
                _changed(m.Name, string.Join(" | ", was.Except(now).Select(l => "- " + l.Trim()).Concat(now.Except(was).Select(l => "+ " + l.Trim()))));
            }
            if (r is Task t && m.ReturnType.IsGenericType)
                return typeof(Watch).GetMethod(nameof(After), BindingFlags.NonPublic | BindingFlags.Static)!
                    .MakeGenericMethod(m.ReturnType.GetGenericArguments()[0]).Invoke(null, [t, (Action)Done]);
            if (r is Task t2) return t2.ContinueWith(_ => Done(), TaskContinuationOptions.ExecuteSynchronously);
            Done();
            return r;
        }

        private static async Task<T> After<T>(Task<T> t, Action done)
        {
            var r = await t.ConfigureAwait(false);
            done();
            return r;
        }
    }
}
