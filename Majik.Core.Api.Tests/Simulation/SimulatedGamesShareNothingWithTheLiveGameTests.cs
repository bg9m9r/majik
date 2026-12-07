using System.Collections;
using System.Runtime.CompilerServices;
using FluentAssertions;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Random;
using Majik.Core.Simulation;
using Majik.Core.Zones;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests.Simulation;

/// <summary>
/// #4148 guard: a simulated copy of a game shares no behaviour with the live
/// game. For every bot deck (each distinct permanent of the deck on both
/// battlefields, each other card in both hands, the rest in the libraries),
/// a copy is made the way the bot makes it (<see cref="SandboxGame.From"/>)
/// and the object graph of every copied card and player is walked: through
/// abilities, costs, effects, delegates, the closures behind them,
/// collections and arrays, stopping at the shared services and immutable
/// values (<see cref="SimRebinder.Classify"/>).
///
/// <list type="bullet">
/// <item>No live card and no live player is reachable from the copy: a
/// cost or effect that captured the card it was built for, its controller
/// or another card acts on the copy's object, never the live one.</item>
/// <item>No mutable object (an ability, a cost, an effect, a closure, a
/// collection) is reachable from both the copy and the live game: a
/// closure's runtime state ("activated this turn", a chosen colour) changed
/// in the copy is the copy's own.</item>
/// </list>
/// The walk is generic: a new card shape, a new ability class, a new field
/// on a card is covered without being listed.
/// </summary>
public sealed class SimulatedGamesShareNothingWithTheLiveGameTests(ITestOutputHelper output)
{
    private static readonly ICardRepository Repo = new EmbeddedCardRepository();

    public static IEnumerable<object[]> Decks() =>
        Majik.Bot.Decks.BotDeckCatalog.Archetypes.OrderBy(d => d, StringComparer.Ordinal).Select(d => new object[] { d });

    [Theory]
    [MemberData(nameof(Decks))]
    public void ACopyOfTheGame_ReachesNoLiveCardPlayerOrBehaviourObject(string deck) =>
        Check(deck, () => Cards(deck), deck);

    /// <summary>#4441: the copy's casting restrictions are the copy's own too.</summary>
    [Fact]
    public void ACopyOfAGameUnderCastingRestrictions_ReachesNoLiveCardPlayerOrBehaviourObject() =>
        Check("casting restrictions", () => new[]
        {
            "Drannith Magistrate", "Eidolon of Rhetoric", "Ethersworn Canonist", "Gaddock Teeg", "Grafdigger's Cage",
            "Meddling Mage", "Sanctum Prelate", "Teferi, Time Raveler", "Voice of Victory", "Void Winnower",
        }.Select(Shell).ToList(), "Burn");

    private void Check(string deck, Func<List<ICard>> cards, string botDeck)
    {
        // A game's own registries, as in a running game: what Lay registers is this game's.
        using var scope = Majik.Core.Game.GameRegistryScope.PushForGame();
        var f = GameFacade.Create("Alice", "Bob", cards(), cards(), cardRepo: Repo);
        foreach (var p in new[] { f.Alice, f.Bob }) Lay(f, p);
        var live = new[] { f.Alice, f.Bob };

        var sandbox = SandboxGame.From(live, new GameRandom(1),
            p => new Majik.Bot.BotPlayerAgent(p, new Majik.Bot.BotConfig(botDeck, RandomSeed: 1)), cardRepo: Repo);
        var copy = sandbox.State.Players;
        // #4508: the copy's services are a live game's, composed again.
        ServiceGraph.ShouldMatch(sandbox.Game.Services, f.Services);
        // A library card is bound when first needed (Card.RebindBehaviourWhenNeeded);
        // bind them all, as the copy would on first use, and check the result.
        foreach (var p in copy)
            foreach (var c in p.Zones.Library.GetCards()) ((Card)c).MaterializeBehaviour();

        var liveWalk = Walk(live);
        var copyWalk = Walk(copy);

        // The copy's own cards are the cards in its zones; any other card or
        // player reached (a live one, or one in no zone) is not the copy's.
        var copyCards = copyWalk.Cards; var copyPlayers = copy.ToHashSet();
        var copyServices = sandbox.Services.All().ToHashSet(ReferenceEqualityComparer.Instance);
        var copyZones = ZonesOf(copy); var liveZones = ZonesOf(live);
        var leaks = new List<string>();
        // Every copied card is held by the copy's zone it is in, not a duplicate of it.
        foreach (var p in copy)
            foreach (var zt in Enum.GetValues<ZoneType>().Where(z => z != ZoneType.None))
            {
                var zone = p.Zones.GetZone(zt);
                foreach (var c in zone.GetCards())
                    if (c is Card card && !ReferenceEquals(card.HeldBy, zone))
                        leaks.Add($"{(card.HeldBy is { } h && liveZones.Contains(h) ? "live" : "other")} HeldBy {card.Name}: in {zt}");
            }
        foreach (var (obj, path) in copyWalk.Paths)
        {
            var kind = SimRebinder.Classify(obj.GetType());
            if (obj is Card c && !copyCards.Contains(c)) leaks.Add($"{(liveWalk.Cards.Contains(c) ? "live" : "outside")} card {c.Name}: {path}");
            else if (obj is Player p && !copyPlayers.Contains(p)) leaks.Add($"live player {p.Name}: {path}");
            else if (kind == SimRebinder.Kind.Service && !copyServices.Contains(obj)) leaks.Add($"live service {obj.GetType().Name}: {path}");
            else if (kind == SimRebinder.Kind.Zone && !copyZones.Contains(obj)) leaks.Add($"{(liveZones.Contains(obj) ? "live" : "duplicated")} zone {obj.GetType().Name}: {path}");
            else if (kind == SimRebinder.Kind.Unknown) leaks.Add($"unclassified type {obj.GetType().FullName}: {path}");
            // Inside an immutable value, sharing is by design; only what is
            // checked above (a live card, player, service or zone) counts there.
            else if (kind is SimRebinder.Kind.Copy or SimRebinder.Kind.Array or SimRebinder.Kind.Hashed
                     && liveWalk.Objects.Contains(obj) && !copyWalk.InsideImmutable.Contains(obj))
                leaks.Add($"shared {obj.GetType().Name}: {path}");
        }
        var distinct = leaks.Select(l => l.Split(':')[0] + ": " + Shape(l)).Distinct().OrderBy(l => l, StringComparer.Ordinal).ToList();
        output.WriteLine($"{deck}: {copyWalk.Objects.Count} objects walked in the copy, {leaks.Count} reach the live game");
        foreach (var l in distinct.Take(60)) output.WriteLine($"SHARE {deck} {l}");
        leaks.Should().BeEmpty($"a copy of the game owns its behaviour ({deck})");
    }

    /// <summary>The players' zone managers and zones.</summary>
    private static HashSet<object> ZonesOf(IEnumerable<Player> players)
    {
        var set = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (var p in players)
        {
            set.Add(p.Zones);
            foreach (var zt in Enum.GetValues<ZoneType>().Where(z => z != ZoneType.None))
                try { set.Add(p.Zones.GetZone(zt)); } catch (KeyNotFoundException) { }
        }
        return set;
    }

    /// <summary>The path's shape without ids, for a short report.</summary>
    private static string Shape(string leak) => leak[(leak.IndexOf(':') + 1)..].Trim();

    private static List<ICard> Cards(string deck) =>
        Majik.Bot.Decks.BotDeckCatalog.Get(deck).Select(Shell).ToList();

    private static ICard Shell(string name) => DeckCardShellBuilder.Build(Repo.GetByName(name)!);

    /// <summary>One of each permanent on the battlefield, one of each other card in hand.</summary>
    private static void Lay(GameFacade f, Player p)
    {
        foreach (var name in p.Zones.Library.GetCards().Select(c => c.Name).Distinct().ToList())
        {
            var card = p.Zones.Library.GetCards().First(c => c.Name == name);
            p.Zones.Library.RemoveCard(card);
            StartingPosition.Put(f, p, card, card is Permanent ? ZoneType.Battlefield : ZoneType.Hand);
        }
    }

    internal sealed class GraphWalk
    {
        public HashSet<object> Objects { get; } = new(ReferenceEqualityComparer.Instance);
        public HashSet<Card> Cards { get; } = new(ReferenceEqualityComparer.Instance);
        public List<(object Obj, string Path)> Paths { get; } = [];
        /// <summary>Objects first reached through an object judged immutable.</summary>
        public HashSet<object> InsideImmutable { get; } = new(ReferenceEqualityComparer.Instance);
    }

    /// <summary>
    /// Every card and player reachable from <paramref name="players"/>' cards
    /// and the players themselves, and every non-shared object reachable from
    /// them, with the first path that reached it.
    /// </summary>
    internal static GraphWalk Walk(IReadOnlyList<Player> players)
    {
        var w = new GraphWalk();
        var queue = new Queue<(object Obj, string Path, bool Inside)>();
        foreach (var p in players)
        {
            foreach (var zone in Enum.GetValues<ZoneType>().Where(z => z != ZoneType.None))
                foreach (var c in p.Zones.GetZone(zone).GetCards())
                    if (c is Card card && w.Cards.Add(card))
                        foreach (var fi in SimRebinder.Fields(card.GetType()))
                            Enqueue(fi.GetValue(card), $"{card.Name}.{fi.Name}");
            foreach (var fi in SimRebinder.Fields(p.GetType()))
            {
                if (fi.Name.Contains("Zones", StringComparison.Ordinal) || fi.Name.Contains("zones", StringComparison.Ordinal)) continue;
                Enqueue(fi.GetValue(p), $"player {p.Name}.{fi.Name}");
            }
        }
        while (queue.Count > 0)
        {
            var (o, path, inside) = queue.Dequeue();
            var t = o.GetType();
            if (inside && !t.IsValueType && !w.Objects.Contains(o)) w.InsideImmutable.Add(o);
            switch (SimRebinder.Classify(t))
            {
                case SimRebinder.Kind.Leaf:
                    // Shared, so never recorded as shared state; but walked
                    // through: a type wrongly judged immutable that holds a
                    // live card, player or service is found behind it.
                    if (!WalkThroughLeaf(o, t)) continue;
                    if (!w.Objects.Add(o)) continue;
                    foreach (var fi in SimRebinder.Fields(t)) Enqueue(fi.GetValue(o), $"{path}.{Short(fi.Name)}", true);
                    continue;
                case SimRebinder.Kind.Card:
                case SimRebinder.Kind.Player:
                case SimRebinder.Kind.Service:
                case SimRebinder.Kind.Zone:
                case SimRebinder.Kind.Unknown:
                    // Checked by the caller; never walked into (a service holds the whole game).
                    w.Paths.Add((o, path));
                    continue;
            }
            if (o is Array { Length: 0 }) continue; // an empty array cannot change
            // A delegate cannot change; what it closes over can (its target, walked).
            var record = !t.IsValueType && o is not Delegate;
            if (!t.IsValueType && !w.Objects.Add(o)) continue;
            if (record) w.Paths.Add((o, path));
            switch (o)
            {
                case Delegate d:
                    foreach (var part in d.GetInvocationList())
                        if (part.Target is { } target) Enqueue(target, $"{path} -> {part.Method.DeclaringType?.Name}.{part.Method.Name}", inside);
                    continue;
                case Array a:
                    var i = 0;
                    foreach (var e in a) Enqueue(e, $"{path}[{i++}]", inside);
                    continue;
            }
            if (SimRebinder.Classify(t) == SimRebinder.Kind.Hashed)
            {
                foreach (var e in (IEnumerable)o) Enqueue(e, $"{path}{{}}", inside);
                continue;
            }
            foreach (var fi in SimRebinder.Fields(t)) Enqueue(fi.GetValue(o), $"{path}.{Short(fi.Name)}", inside);
        }
        return w;

        void Enqueue(object? o, string path, bool inside = false)
        {
            if (o is not null) queue.Enqueue((o, path, inside));
        }
    }

    /// <summary>An engine object judged immutable (not the card repository, not a plain value).</summary>
    private static bool WalkThroughLeaf(object o, Type t) =>
        !t.IsPrimitive && !t.IsEnum && o is not string && o is not Majik.Core.CardData.ICardRepository
        && t.Assembly == typeof(SimRebinder).Assembly && SimRebinder.Fields(t).Length > 0;

    private static string Short(string field) =>
        field.StartsWith('<') && field.Contains(">k__BackingField", StringComparison.Ordinal) ? field[1..field.IndexOf('>')] : field;
}
