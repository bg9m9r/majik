using FluentAssertions;
using Majik.Bot.Tests.FullGameGate;
using Majik.Core.Api;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Random;
using Majik.Core.ValueObjects;
using Xunit;

namespace Majik.Bot.Tests.Invariants;

/// <summary>
/// #4610 — whole games in which both chaos seats keep giving answers their
/// questions do not allow. The decisions channel refuses every one of them, so
/// none reaches the engine, and the games go on.
/// </summary>
public class IllegalAnswersAreRefusedTests
{
    private static readonly ICardRepository Repo = new EmbeddedCardRepository();

    private static List<ICard> Deck(string archetype) => Majik.Bot.Decks.BotDeckCatalog.Get(archetype)
        .Select(name => (ICard)DeckCardShellBuilder.Build(Repo.GetByName(name)!))
        .ToList();

    /// <summary>One game ends after a handful of questions and another after
    /// hundreds, so several seeds are played and the answers counted over all
    /// of them.</summary>
    [Theory]
    [InlineData("Yawg", "Burn")]
    [InlineData("EldraziRamp", "EldraziTron")]
    [InlineData("AzoriusControl", "LivingEnd")]
    public async Task EveryIllegalAnswer_IsRefused_AndTheGamePlaysOn(string deckA, string deckB)
    {
        var spoiled = 0;
        var kinds = new HashSet<string>(StringComparer.Ordinal);
        for (var seed = 1; seed <= 14; seed++)
        {
            var (alice, bob) = await PlayAsync(deckA, deckB, seed);
            spoiled += alice.Spoiled.Values.Sum() + bob.Spoiled.Values.Sum();
            kinds.UnionWith(alice.Spoiled.Keys.Concat(bob.Spoiled.Keys));
        }

        spoiled.Should().BeGreaterThan(50, "the seats must have tried");
        kinds.Count.Should().BeGreaterThan(4, "and with more than one kind of question: " + string.Join(", ", kinds));
    }

    private static async Task<(SaboteurAgent Alice, SaboteurAgent Bob)> PlayAsync(string deckA, string deckB, int seed)
    {
        using var ids = DeterministicIdScope.Push(new DeterministicIdSource(seed));
        var invariants = new InvariantMonitor();
        var facade = GameFacade.Create(new GameSetup(
            [new SeatSetup($"{deckA}-A", Deck(deckA)), new SeatSetup($"{deckB}-B", Deck(deckB))],
            Repo,
            new GameOptions { Observers = [invariants] }));
        var (aliceAgent, alice) = SaboteurAgent.Over(new ChaosAgent(facade, facade.Alice, seed * 31 + 1), seed);
        var (bobAgent, bob) = SaboteurAgent.Over(new ChaosAgent(facade, facade.Bob, seed * 31 + 2), seed + 1);
        facade.ReplaceAliceAgent(invariants.Watch(aliceAgent, facade.Alice));
        facade.ReplaceBobAgent(invariants.Watch(bobAgent, facade.Bob));

        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        await facade.StartFullGameAsync(maxTurns: 20, ct: timeout.Token, rng: new GameRandom(seed));
        await facade.FullGameTask!;

        invariants.AnswersRefused.Should().Be(alice.Spoiled.Values.Sum() + bob.Spoiled.Values.Sum(),
            $"seed {seed}: every spoiled answer is refused once and no honest one is: "
            + string.Join("; ", invariants.UnansweredOrRefused.Values));
        invariants.UnansweredOrRefused.Keys.Should().OnlyContain(
            key => key.StartsWith("IllegalAnswer|Remote|", StringComparison.Ordinal),
            $"seed {seed}: no decision took its fallback");
        return (alice, bob);
    }
}
