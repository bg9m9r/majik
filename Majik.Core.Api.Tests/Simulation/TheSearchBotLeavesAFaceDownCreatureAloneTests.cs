using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.Random;
using Majik.Core.Zones;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests.Simulation;

/// <summary>
/// Issue 4757 — a real game with a face-down creature in it (CR 708.2): Bob,
/// the client's bot seat with the search policy, has manifested a creature
/// card of his deck (CR 701.40) before turn 1, so every copy of the game his
/// search plays holds a face-down permanent and the card it represents. In
/// those copies the 2/2 attacks, blocks, dies (the card it represents is then
/// moved, CR 708.9) and is turned face up (CR 708.8).
///
/// <para>The live game is read when Bob is asked for a decision and again when
/// his answer comes back, before the engine applies it: every card's zone,
/// controller and status, the face-down permanent, the card it represents
/// (which is in no zone, face down to everyone but Bob), and the game's id
/// sequence and clock, which a replay depends on. Any difference was made by
/// his search. The live bus must receive nothing while he thinks.</para>
///
/// <para>One seed, four turns, 20 search iterations a decision, as
/// <see cref="TheSearchBotLeavesTheLiveGameAloneInAGameTests"/>.</para>
/// </summary>
public sealed class TheSearchBotLeavesAFaceDownCreatureAloneTests(ITestOutputHelper output)
{
    private static readonly EmbeddedCardRepository Repo = new();

    [Theory]
    [InlineData("Burn", "Monastery Swiftspear")]
    [InlineData("DimirMidrange", "Psychic Frog")]
    public async Task WhileTheSearchBotThinks_ItsFaceDownCreatureAndTheCardItRepresentsDoNotChange(string deck, string card)
    {
        const int seed = 1;
        var changes = new List<string>();
        var events = new ConcurrentBag<string>();
        var asked = 0;
        var askedWhileFaceDown = 0;

        var f = GameFacade.Create("Alice", "Bob", Cards(deck), Cards(deck), cardRepo: Repo);
        var faceDown = ManifestForBob(f, card);
        var represented = (Card)faceDown.UnderlyingCard;

        var thinking = false;
        f.EventBus.SubscribeAll(e => { if (Volatile.Read(ref thinking)) events.Add(e.GetType().Name); });
        f.ReplaceAliceAgent(Majik.Bot.BotSeat.Create(f.Alice, deck, seed));
        var bob = Majik.Bot.BotSeat.Create(f.Bob,
            Majik.Bot.BotSeat.ConfigFor(deck, seed, "mcts") with { MaxMctsIterations = 20, SearchConcurrency = 1 });
        f.ReplaceBobAgent(TheSearchBotLeavesTheLiveGameAloneInAGameTests.Watch.Wrap(bob,
            () => Snapshot(f, faceDown, represented),
            on => Volatile.Write(ref thinking, on),
            (m, diff) => { lock (changes) changes.Add($"{m}: {diff}"); },
            () =>
            {
                Interlocked.Increment(ref asked);
                if (faceDown.IsFaceDown && faceDown.Zone == ZoneType.Battlefield) Interlocked.Increment(ref askedWhileFaceDown);
            }));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(180));
        try
        {
            await f.StartFullGameAsync(firstPlayerSlot: Majik.Bot.BotSeat.FirstPlayerSlot(seed), maxTurns: 4,
                ct: cts.Token, rng: new GameRandom(seed));
            await f.FullGameTask!;
        }
        catch (OperationCanceledException) { }

        output.WriteLine($"{deck} / {card}: {asked} decisions asked of the search bot, {askedWhileFaceDown} with the face-down creature on the battlefield");
        foreach (var c in changes.Take(20)) output.WriteLine("CHANGED " + c);
        foreach (var e in events.Distinct().Take(20)) output.WriteLine("LIVE EVENT " + e);
        askedWhileFaceDown.Should().BeGreaterThan(0, "the search plays copies that hold the face-down creature");
        changes.Should().BeEmpty("the search's copies hold their own face-down creature and their own card under it");
        events.Should().BeEmpty("nothing in a simulated game publishes on the live game's bus");
    }

    /// <summary>CR 701.40 — Bob manifests <paramref name="card"/> from his
    /// library before turn 1, by the game's own zone service.</summary>
    private static ManifestedCreature ManifestForBob(GameFacade f, string card)
    {
        using var scope = f.Game.EnterScope();
        // The seats' services, as a run or a placement has them.
        using var seats = GameRegistries.InstallSeatLookups();
        Majik.Core.Game.Game.RegisterSeatServices(f.Game.Players, f.Services.EventBus, f.Services.Zones, f.Services.Effects, f.Services.Triggers);
        var top = f.Bob.Zones.Library.GetCards().First(c => c.Name == card);
        f.Bob.Zones.Library.RemoveCard(top);
        return ManifestEffect.ManifestCard(f.Bob, top, f.Services.Zones);
    }

    private static List<ICard> Cards(string deck) =>
        Majik.Bot.Decks.BotDeckCatalog.Get(deck).Select(n => DeckCardShellBuilder.Build(Repo.GetByName(n)!)).ToList();

    /// <summary>Every card's zone, controller and status; the face-down
    /// permanent and the card it represents; the game's id sequence and clock.</summary>
    private static string Snapshot(GameFacade f, ManifestedCreature faceDown, Card represented)
    {
        var s = new StringBuilder();
        foreach (var p in f.Game.Players)
        {
            s.AppendLine($"{p.Name} life {p.LifeTotal} poison {p.PoisonCounters}");
            foreach (var zone in Enum.GetValues<ZoneType>().Where(z => z != ZoneType.None))
                foreach (var c in p.Zones.GetZone(zone).GetCards())
                    s.AppendLine($"{p.Name} {zone} {Describe((Card)c)}");
        }

        s.AppendLine($"face-down {Describe(faceDown)} represents #{RuntimeHelpers.GetHashCode(faceDown.UnderlyingCard)}");
        s.AppendLine($"represented {Describe(represented)} zone {represented.Zone} held {Held(represented)} ref {represented.Ref}");
        s.AppendLine($"ids {Counter(f.Game.IdSource)} clock {Counter(f.Game.Clock)}");
        return s.ToString();
    }

    private static string Describe(Card c)
    {
        var s = new StringBuilder($"{c.Name} {c.InstanceId} #{RuntimeHelpers.GetHashCode(c)} owner {c.Owner?.Name} controller {c.Controller?.Name} abilities {c.Abilities.Count}");
        if (c is Permanent perm)
            s.Append($" face-down {perm.IsFaceDown} tapped {perm.IsTapped} attached to {perm.AttachedTo?.InstanceId} counters {string.Join(",", perm.Counters.All.Where(kv => kv.Value != 0).Select(kv => $"{kv.Key}={kv.Value}"))}");
        if (c is Creature cr) s.Append($" damage {cr.Damage}");
        return s.ToString();
    }

    private static string Held(Card c) => c.HeldBy is Zone zone ? zone.Name : "by no zone";

    /// <summary>How far an id source or a clock has got (its private counter).</summary>
    private static string Counter(object? source) =>
        source?.GetType().GetField("_counter", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(source)?.ToString() ?? "none";
}
