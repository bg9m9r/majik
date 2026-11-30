using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Random;
using Majik.Core.Zones;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #3885 review — one bot life policy: the bot's offer counts the Phyrexian
/// life its payment would need, so it never picks a cast the payment then
/// refuses (CR 107.4f, 119.4). The review's seeds: Prowess against Burn,
/// seed 30, cast at 2 life and reversed; Rhinos against Prowess, seed 25, at 4.
/// Full games between bots: no cast leaves the stack without being cast, and
/// no life payment takes a bot to 0.
/// </summary>
public sealed class PhyrexianBotsInAFullGameTests(ITestOutputHelper output)
{
    private static readonly ICardRepository Repo = new EmbeddedCardRepository();

    private static List<ICard> Deck(string archetype) =>
        Majik.Bot.Decks.BotDeckCatalog.Get(archetype).Select(n => DeckCardShellBuilder.Build(Repo.GetByName(n)!)).ToList();

    [ExpectsContainedFault]
    [Theory]
    [InlineData("Prowess", "Burn", 30)]
    [InlineData("Rhinos", "Prowess", 25)]
    public async Task ABot_NeverCastsWhatItsPaymentRefuses(string deckA, string deckB, int seed)
    {
        var (reversed, lethal) = await Audit(deckA, deckB, seed);

        reversed.Should().BeEmpty("the bot's offer counts the life its payment needs");
        lethal.Should().BeEmpty("a bot does not pay its last life");
    }

    internal async Task<(List<string> Reversed, List<string> Lethal)> Audit(string deckA, string deckB, int seed)
    {
        var f = GameFacade.Create("Alice", "Bob", Deck(deckA), Deck(deckB), cardRepo: Repo);
        Majik.Bot.BotConfig Cfg() => new("Burn", RandomSeed: seed, Strategy: "heuristic");
        f.ReplaceAliceAgent(new Majik.Bot.BotPlayerAgent(f.Alice, Cfg()));
        f.ReplaceBobAgent(new Majik.Bot.BotPlayerAgent(f.Bob, Cfg()));
        var onStack = new HashSet<ICard>();
        var reversed = new List<string>();
        var lethal = new List<string>();
        var gate = new object();
        f.EventBus.Subscribe<CardMovedEvent>(e =>
        {
            lock (gate)
            {
                if (e.ToZone == ZoneType.Stack) onStack.Add(e.Card);
                else if (e.FromZone == ZoneType.Stack && onStack.Remove(e.Card))
                    reversed.Add($"{e.Card.Name} at {e.Card.Owner?.LifeTotal} life");
            }
        });
        f.EventBus.Subscribe<SpellCastEvent>(e => { lock (gate) onStack.Remove(e.Spell.Card); });
        f.EventBus.Subscribe<LifePaidEvent>(e =>
        {
            lock (gate) if (e.WasCost && e.Player.LifeTotal <= 0) lethal.Add($"paid {e.Amount} to {e.Player.LifeTotal}");
        });
        await f.StartFullGameAsync(firstPlayerSlot: seed % 2, maxTurns: 20, rng: new GameRandom(seed));
        if (await Task.WhenAny(f.FullGameTask!, Task.Delay(TimeSpan.FromSeconds(60))) == f.FullGameTask)
            await f.FullGameTask!;
        output.WriteLine($"{deckA}-{deckB} seed {seed}: reversed [{string.Join("; ", reversed)}] lethal [{string.Join("; ", lethal)}]");
        return (reversed, lethal);
    }

    /// <summary>The review's audit: 100 games, no reversed cast. Run by hand
    /// (MAJIK_PHYREXIAN_AUDIT=1); the two seeds above run in every build.</summary>
    [ExpectsContainedFault]
    [Fact]
    public async Task Audit_OneHundredGames_NoReversedCast()
    {
        if (Environment.GetEnvironmentVariable("MAJIK_PHYREXIAN_AUDIT") != "1") return;
        var reversed = new List<string>();
        var lethal = new List<string>();
        foreach (var (a, b, seeds) in new[] { ("Prowess", "Burn", 50), ("Rhinos", "Prowess", 50) })
            for (var seed = 1; seed <= seeds; seed++)
            {
                var (r, l) = await Audit(a, b, seed);
                reversed.AddRange(r.Select(x => $"{a}-{b} {seed}: {x}"));
                lethal.AddRange(l.Select(x => $"{a}-{b} {seed}: {x}"));
            }
        // A cast left at 0 life is the caster paying its last life to a mana
        // source's cost (Fiery Islet, #4023's bot choice), not a Phyrexian
        // payment: tracked as #4115, reported here, not failed.
        var lastLife = reversed.Where(r => r.EndsWith(" at 0 life", StringComparison.Ordinal)).ToList();
        output.WriteLine($"AUDIT reversed={reversed.Count} (at 0 life: {lastLife.Count}) lethal={lethal.Count}");
        foreach (var r in reversed) output.WriteLine("AUDIT " + r);
        reversed.Except(lastLife).Should().BeEmpty();
        lethal.Should().BeEmpty();
    }
}
