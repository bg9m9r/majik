using System.Text;
using FluentAssertions;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Players;
using Majik.Core.Random;
using Majik.Core.Simulation;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests.Simulation;

/// <summary>
/// #4001 — the bot's search plays simulated copies of the game, and a card's
/// abilities are shared with those copies. An effect resolving in a copy
/// must act on the copy: registrations, zone moves, events and the stack
/// all come from the game it resolves in (<see cref="Majik.Core.Abilities.ResolvingGame"/>),
/// never from services the card captured when it was built.
///
/// <para>For every bot deck: each distinct permanent of the deck on both
/// battlefields, each distinct spell in both hands, then a few turns of the
/// bot playing a simulated copy. The live game must be exactly as it was:
/// no event on its bus, the same registrations on its continuous effects,
/// replacement bus and trigger manager, the same stack, life totals, zones,
/// counters, damage, tapped state and abilities on every card.</para>
/// </summary>
public sealed class SimulatedGamesLeaveTheLiveGameAloneTests(ITestOutputHelper output)
{
    private static readonly ICardRepository Repo = new EmbeddedCardRepository();

    public static IEnumerable<object[]> Decks() =>
        Majik.Bot.Decks.BotDeckCatalog.AllArchetypes.OrderBy(d => d, StringComparer.Ordinal).Select(d => new object[] { d });

    [Theory]
    [MemberData(nameof(Decks))]
    // The copy's heuristic opponent can declare an illegal block against
    // menace (Sire of Seven Deaths in EldraziRamp); the copy's engine
    // corrects it as a contained fault (#4003). That fault is the copy's;
    // this test is about the live game.
    [ExpectsContainedFault]
    public async Task ABotPlayingASimulatedCopy_ChangesNothingInTheLiveGame(string deck)
    {
        var f = GameFacade.Create("Alice", "Bob", Cards(deck), Cards(deck), cardRepo: Repo);
        foreach (var p in new[] { f.Alice, f.Bob }) Lay(f, p);

        var before = Snapshot(f);
        var liveEvents = new List<string>();
        f.EventBus.SubscribeAll(e => { lock (liveEvents) liveEvents.Add(e.GetType().Name); });

        var sandbox = SandboxGame.From(new[] { f.Alice, f.Bob }, new GameRandom(1),
            p => new Majik.Bot.BotPlayerAgent(p, new Majik.Bot.BotConfig(deck, RandomSeed: 1)),
            cardRepo: Repo);
        int activations = 0, casts = 0, resolutions = 0;
        sandbox.Bus.Subscribe<AbilityActivatedEvent>(_ => Interlocked.Increment(ref activations));
        sandbox.Bus.Subscribe<SpellCastEvent>(_ => Interlocked.Increment(ref casts));
        sandbox.Bus.Subscribe<StackObjectResolvedEvent>(_ => Interlocked.Increment(ref resolutions));
        var alice = sandbox.State.Players.Single(p => p.Id == f.Alice.Id);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        string? fault = null;
        try
        {
            await sandbox.ResumeAsync(PhaseStateType.PreCombatMain, alice, turnNumber: 1, maxTurns: 4, cts.Token);
        }
        catch (Exception ex) { fault = ex.GetBaseException().Message; }
        output.WriteLine($"{deck}: {activations} activations, {casts} casts, {resolutions} resolutions in the copy{(fault is null ? "" : $"; the copy faulted: {fault}")}");

        var after = Snapshot(f);
        var was = before.Split('\n');
        var now = after.Split('\n');
        var changed = was.Except(now).Select(l => "- " + l.Trim()).Concat(now.Except(was).Select(l => "+ " + l.Trim())).ToList();
        foreach (var line in changed) output.WriteLine($"LEAK {deck} {line}");
        foreach (var e in liveEvents.Distinct()) output.WriteLine($"LIVE EVENT {deck} {e}");

        liveEvents.Should().BeEmpty($"nothing in the copy publishes on the live game's bus ({deck})");
        changed.Should().BeEmpty($"the live game is unchanged by the copy ({deck})");
    }

    private static List<ICard> Cards(string deck) =>
        Majik.Bot.Decks.BotDeckCatalog.Get(deck).Select(n => DeckCardShellBuilder.Build(Repo.GetByName(n)!)).ToList();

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

    private static string Snapshot(GameFacade f)
    {
        var s = new StringBuilder();
        s.AppendLine($"effects {f.ContinuousEffects.RegisteredEffects.Count} replacements {f.Replacements.Count} triggers {f.Triggers.RegisteredCount} pending {f.Triggers.PendingCount} stack {f.LiveStack.Count}");
        foreach (var p in new[] { f.Alice, f.Bob })
        {
            s.AppendLine($"{p.Name} life {p.LifeTotal} poison {p.PoisonCounters}");
            foreach (var zone in Enum.GetValues<ZoneType>().Where(z => z != ZoneType.None))
                foreach (var c in p.Zones.GetZone(zone).GetCards())
                {
                    s.Append($"  {zone} {c.InstanceId} {c.Name} abilities {c.Abilities.Count} controller {c.Controller?.Name}");
                    if (c is Permanent perm)
                    {
                        s.Append($" tapped {perm.IsTapped} counters {string.Join(",", perm.Counters.All.Where(kv => kv.Value != 0).Select(kv => $"{kv.Key}={kv.Value}"))}");
                        if (perm is Creature cr) s.Append($" damage {cr.Damage}");
                    }
                    s.AppendLine();
                }
        }
        return s.ToString();
    }
}
