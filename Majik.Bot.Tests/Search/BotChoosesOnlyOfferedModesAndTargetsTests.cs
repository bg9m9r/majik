using FluentAssertions;
using Majik.Core.Api;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Players.Agents;
using Majik.Core.Random;
using Xunit;

namespace Majik.Bot.Tests.Search;

/// <summary>
/// #3900 - the bot chooses only from the engine's own legal-choice sets: the
/// modes the engine offers (a mode whose targets have no legal pick is not
/// offered, CR 700.2 / 601.2c) and, for a spell with several target slots, a
/// pick for which every later slot still has a legal choice ("target creature
/// that player controls", CR 601.2c / 115.1). Real games with the client's bot
/// on both seats: over modal and multi-target cards the engine never has to
/// reverse a cast for a mode or target it did not offer.
/// </summary>
public sealed class BotChoosesOnlyOfferedModesAndTargetsTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    private static List<ICard> Deck(params (string Name, int Count)[] cards) =>
        cards.SelectMany(c => Enumerable.Range(0, c.Count)
                .Select(_ => DeckCardShellBuilder.Build(Repo.GetByName(c.Name)
                    ?? throw new InvalidOperationException($"no card named {c.Name}"))))
            .ToList();

    private static async Task<(List<string> Reversed, int Casts)> Play(
        string spell, (string Land, int Count)[] lands, int seed)
    {
        var alice = Deck(lands.Concat(new[] { (spell, 24) }).ToArray());
        var bob = Deck(("Mountain", 12), ("Grizzly Bears", 12), ("Llanowar Elves", 6), ("Lightning Bolt", 6), ("Forest", 4));
        var facade = GameFacade.Create("Alice", "Bob", alice, bob, cardRepo: Repo);
        var proxy = System.Reflection.DispatchProxy.Create<IPlayerAgent, BotCastsWhatTheEngineOffersTests.Recorder>();
        var recorder = (BotCastsWhatTheEngineOffersTests.Recorder)(object)proxy;
        recorder.Inner = new BotPlayerAgent(facade.Alice, new BotConfig("Default", Strategy: "heuristic", RandomSeed: seed));
        facade.ReplaceAliceAgent(proxy);
        facade.ReplaceBobAgent(new BotPlayerAgent(facade.Bob, new BotConfig("Default", Strategy: "heuristic", RandomSeed: seed + 1)));
        var casts = 0;
        facade.EventBus.Subscribe<SpellCastEvent>(e =>
        {
            if (ReferenceEquals(e.Spell.Controller, facade.Alice) && e.Spell.Card.Name == spell) casts++;
        });
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await facade.StartFullGameAsync(maxTurns: 10, ct: cts.Token, rng: new GameRandom(seed));
        await facade.FullGameTask!;
        return (recorder.Reversed, casts);
    }

    [Theory]
    [InlineData("Searing Blaze", "Mountain", null)]
    [InlineData("Boros Charm", "Mountain", "Plains")]
    [InlineData("Brotherhood's End", "Mountain", null)]
    [InlineData("Prismari Charm", "Mountain", "Island")]
    [InlineData("Drown in the Loch", "Island", "Swamp")]
    [InlineData("Kozilek's Command", "Wastes", null)]
    public async Task ModalAndMultiTargetSpells_AreNeverReversedForAChoiceTheEngineDidNotOffer(
        string spell, string land1, string? land2)
    {
        var lands = land2 is null
            ? new[] { (land1, 16) }
            : new[] { (land1, 8), (land2, 8) };
        var reversed = new List<string>();
        var casts = 0;
        foreach (var seed in new[] { 3, 5, 8, 13, 21, 34 })
        {
            var (r, c) = await Play(spell, lands, seed);
            reversed.AddRange(r);
            casts += c;
        }

        casts.Should().BeGreaterThan(0, "the bot casts the spell when it has a legal choice");
        reversed.Should().NotContain(r => r.Contains(spell),
            "the bot picks only modes and targets the engine offers (CR 700.2, 601.2c)");
    }

    private static GameContext Ctx(Majik.Core.Players.Player self, Majik.Core.Players.Player other) =>
        new(self, new[] { self, other }, self, 1, Majik.Core.StateMachine.StepStateType.PreCombatMain,
            new Majik.Core.Stack.Stack());

    private static Creature BearOf(Majik.Core.Players.Player p)
    {
        var bear = new Creature("Grizzly Bears", "{1}{G}", 2, 2);
        bear.ChangeOwner(p);
        bear.ChangeController(p);
        p.Zones.Battlefield.AddCard(bear);
        return bear;
    }

    private static TargetRequest[] SearingBlazeSlots(
        Majik.Core.Players.Player alice, Majik.Core.Players.Player bob, params Creature[] creatures) => new[]
    {
        new TargetRequest("target player or planeswalker", 1, 1, new object[] { alice, bob }),
        new TargetRequest("target creature", 1, 1, creatures.Cast<object>().ToArray(), ControlledByRequest: 0),
    };

    [Fact]
    public async Task SearingBlaze_TheBotDoesNotNameAPlayerWhoControlsNoCreature()
    {
        // Bob is the bot's usual aim, but only Alice controls a creature, so the
        // second slot ("creature that player controls") has no legal choice for Bob.
        var alice = new Majik.Core.Players.Player("Alice", 20);
        var bob = new Majik.Core.Players.Player("Bob", 20);
        var aliceBear = BearOf(alice);
        var ctx = Ctx(alice, bob);
        var bot = new BotPlayerAgent(alice, new BotConfig("Default", Strategy: "heuristic", RandomSeed: 1));

        var picks = await Majik.Core.Targeting.TargetCollection.CollectAsync(
            SearingBlazeSlots(alice, bob, aliceBear), null, ctx, bot, throwOnInsufficient: true);

        picks[0].Should().ContainSingle().Which.Should().BeSameAs(alice);
        picks[1].Should().ContainSingle().Which.Should().BeSameAs(aliceBear);
    }

    [Fact]
    public async Task SearingBlaze_TheBotStillAimsAtTheOpponentWhoControlsACreature()
    {
        var alice = new Majik.Core.Players.Player("Alice", 20);
        var bob = new Majik.Core.Players.Player("Bob", 20);
        var aliceBear = BearOf(alice);
        var bobBear = BearOf(bob);
        var ctx = Ctx(alice, bob);
        var bot = new BotPlayerAgent(alice, new BotConfig("Default", Strategy: "heuristic", RandomSeed: 1));

        var picks = await Majik.Core.Targeting.TargetCollection.CollectAsync(
            SearingBlazeSlots(alice, bob, aliceBear, bobBear), null, ctx, bot, throwOnInsufficient: true);

        picks[0].Should().ContainSingle().Which.Should().BeSameAs(bob);
        picks[1].Should().ContainSingle().Which.Should().BeSameAs(bobBear);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    public async Task ModalSpell_TheBotNeverPicksAModeTheEngineMarksUnavailable(int unavailable, int expected)
    {
        // "Destroy target creature" scores highest; when it has no legal target
        // the engine marks it unavailable and the bot takes the other mode.
        var alice = new Majik.Core.Players.Player("Alice", 20);
        var bot = new BotPlayerAgent(alice, new BotConfig("Default", Strategy: "heuristic", RandomSeed: 1));
        var modes = unavailable == 0
            ? new[] { "Destroy target creature.", "Draw a card." }
            : new[] { "Draw a card.", "Destroy target creature." };
        var reasons = new string?[] { null, null };
        reasons[unavailable] = "No legal target: target creature.";
        var ctx = Ctx(alice, new Majik.Core.Players.Player("Bob", 20));

        var single = await bot.ChooseModeAmongAsync(ctx, modes, reasons);
        var multi = await bot.ChooseModesAmongAsync(ctx, modes, 1, 1, reasons);

        single.Should().Be(expected);
        multi.Should().Equal(expected);
    }
}
