using System.Reflection;
using FluentAssertions;
using Majik.Core.Api;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Players.Agents;
using Majik.Core.Random;
using Xunit;

namespace Majik.Bot.Tests.Search;

/// <summary>
/// #3673 — the built-in bot (<see cref="BotPlayerAgent"/>) proposes only the
/// casts the engine offers (the list a person's client receives), so it never
/// proposes a cast its mana cannot pay. Before the fix it counted untapped
/// sources colour-blind: Fatal Push with only Islands, Faithless Looting with
/// only an Island, a {2}{C} creature off a single Eldrazi Temple; each was
/// reversed at payment (CR 601.2h). Real games, deck-built cards, both seats
/// the client's bot.
/// </summary>
public sealed class BotCastsWhatTheEngineOffersTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    private static List<ICard> Deck(params (string Name, int Count)[] cards) =>
        cards.SelectMany(c => Enumerable.Range(0, c.Count)
                .Select(_ => DeckCardShellBuilder.Build(Repo.GetByName(c.Name)
                    ?? throw new InvalidOperationException($"no card named {c.Name}"))))
            .ToList();

    /// <summary>Forwards every call to the bot and records each reversed action.</summary>
    public class Recorder : DispatchProxy
    {
        public IPlayerAgent Inner = null!;
        public List<string> Reversed = new();
        protected override object? Invoke(MethodInfo? m, object?[]? args)
        {
            if (m!.Name == nameof(IPlayerAgent.NotifyActionReversed))
                lock (Reversed) Reversed.Add((string)args![0]!);
            try { return m.Invoke(Inner, args); }
            catch (TargetInvocationException e) when (e.InnerException != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
                throw;
            }
        }
    }

    private static async Task<(List<string> Reversed, List<string> Cast)> Play(List<ICard> alice, List<ICard> bob, int seed,
        List<(string Name, int Paid)>? paid = null, List<string>? sacrificed = null)
    {
        var facade = GameFacade.Create("Alice", "Bob", alice, bob, cardRepo: Repo);
        var proxy = DispatchProxy.Create<IPlayerAgent, Recorder>();
        var recorder = (Recorder)(object)proxy;
        recorder.Inner = new BotPlayerAgent(facade.Alice, new BotConfig("Default", Strategy: "heuristic", RandomSeed: seed));
        facade.ReplaceAliceAgent(proxy);
        facade.ReplaceBobAgent(new BotPlayerAgent(facade.Bob, new BotConfig("Default", Strategy: "heuristic", RandomSeed: seed + 1)));
        var cast = new List<string>();
        // The mana each of Alice's casts used: lands tapped since the last
        // mark, plus floating mana spent (the pool since the last mark).
        var taps = 0;
        var poolMark = 0;
        int Pool() => facade.Alice.ManaPool.Total + facade.Alice.ManaPool.Colorless;
        facade.EventBus.Subscribe<PermanentTappedEvent>(e =>
        {
            if (e.Permanent is Land && ReferenceEquals(e.Permanent.Controller, facade.Alice)) taps++;
        });
        facade.EventBus.Subscribe<StackObjectResolvedEvent>(_ => poolMark = Pool());
        facade.EventBus.Subscribe<Majik.Core.Events.PermanentSacrificedEvent>(e =>
        {
            if (ReferenceEquals(e.SacrificingPlayer, facade.Alice)) sacrificed?.Add(e.SacrificedCard.Name);
        });
        facade.EventBus.Subscribe<Majik.Core.Events.StepStartedEvent>(_ => { poolMark = Pool(); taps = 0; });
        facade.EventBus.Subscribe<SpellCastEvent>(e =>
        {
            if (!ReferenceEquals(e.Spell.Controller, facade.Alice)) return;
            lock (cast) cast.Add(e.Spell.Card.Name);
            paid?.Add((e.Spell.Card.Name, taps + poolMark - Pool()));
            taps = 0;
            poolMark = Pool();
        });

        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await facade.StartFullGameAsync(maxTurns: 8, ct: cts.Token, rng: new GameRandom(seed));
        await facade.FullGameTask!;
        return (recorder.Reversed, cast);
    }

    [Theory]
    [InlineData(11)]
    [InlineData(13)]
    [InlineData(7)]
    public async Task OffColourSpells_AreNotProposed_AndOnColourOnesAreCast(int seed)
    {
        // Only Islands: Fatal Push {B}, Lightning Bolt {R} and Llanowar
        // Elves {G} can never be paid; Snapcaster Mage {1}{U} can.
        var (reversed, cast) = await Play(
            Deck(("Island", 20), ("Fatal Push", 5), ("Lightning Bolt", 5), ("Llanowar Elves", 5), ("Snapcaster Mage", 15)),
            Deck(("Forest", 20), ("Grizzly Bears", 20)),
            seed);

        reversed.Should().NotContain(r => r.Contains("mana payment failed"),
            "the bot proposes only casts the engine offers, which it can pay (CR 601.2g-h)");
        cast.Should().NotContain(new[] { "Fatal Push", "Lightning Bolt", "Llanowar Elves" });
        cast.Should().Contain("Snapcaster Mage", "an on-colour spell the engine offers is still cast");
    }

    [Fact]
    public async Task ColourlessCost_IsProposedOnlyWhenColourlessManaCanPayIt()
    {
        // Glaring Fleshraker {2}{C}: needs a colourless source for {C}; with
        // only Forests and Eldrazi Temple it is castable only with the Temple
        // untapped. Llanowar Elves {G} needs a Forest.
        var (reversed, cast) = await Play(
            Deck(("Forest", 12), ("Eldrazi Temple", 8), ("Glaring Fleshraker", 10), ("Llanowar Elves", 10)),
            Deck(("Forest", 20), ("Grizzly Bears", 20)),
            seed: 5);

        reversed.Should().NotContain(r => r.Contains("mana payment failed"));
        cast.Should().NotBeEmpty("the bot casts what it can pay");
    }

    /// <summary>
    /// Hybrid costs: each hybrid pip is paid by one of its halves (CR
    /// 107.4e). Kitchen Finks {1}{G/W}{G/W}, Fulminator Mage {1}{B/R}{B/R}
    /// and Manamorphose {1}{R/G} were offered and then reversed at payment
    /// (#3673); then they were cast for one land (#3718). Each cast spends
    /// exactly its mana value.
    /// </summary>
    [Theory]
    [InlineData("Kitchen Finks", "Plains", "Forest")]
    [InlineData("Fulminator Mage", "Mountain", "Swamp")]
    [InlineData("Burning-Tree Emissary", "Mountain", "Forest")]
    public async Task HybridCosts_AreCastWithTheSourcesTheBotNames(string spell, string land1, string land2)
    {
        var paid = new List<(string Name, int Paid)>();
        var (reversed, cast) = await Play(
            Deck((land1, 10), (land2, 10), (spell, 20)),
            Deck(("Forest", 20), ("Grizzly Bears", 20)),
            seed: 3, paid);

        reversed.Should().NotContain(r => r.Contains("mana payment failed"));
        cast.Should().Contain(spell, "the hybrid cost is paid (CR 601.2h)");
        var manaValue = Repo.GetByName(spell)!.Cmc;
        paid.Where(p => p.Name == spell).Should().OnlyContain(p => p.Paid == manaValue,
            $"every cast of {spell} spends its mana value, {manaValue} (CR 107.4e, 202.3)");
    }

    /// <summary>
    /// Review of #3905: the bot's own source search filtered by source, so a
    /// Phyrexian Tower (which also taps for {C}) could be named and its
    /// sacrifice ability chosen, giving up a creature. Hybrid costs are now
    /// auto-paid, and auto-pay never picks an ability whose cost sacrifices
    /// (#3683, CR 601.2g). Kitchen Finks and Ornithopter, with a Tower.
    /// </summary>
    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(9)]
    public async Task HybridCosts_WithAPhyrexianTower_NeverSacrificeACreature(int seed)
    {
        var sacrificed = new List<string>();
        var paid = new List<(string Name, int Paid)>();
        var (reversed, cast) = await Play(
            Deck(("Forest", 7), ("Plains", 7), ("Phyrexian Tower", 6), ("Ornithopter", 10), ("Kitchen Finks", 10)),
            Deck(("Forest", 20), ("Grizzly Bears", 20)),
            seed, paid, sacrificed);

        reversed.Should().NotContain(r => r.Contains("mana payment failed"));
        cast.Should().Contain("Kitchen Finks");
        sacrificed.Should().BeEmpty("no cost here sacrifices, and the bot does not choose the Tower's sacrifice ability");
        paid.Where(p => p.Name == "Kitchen Finks").Should().OnlyContain(p => p.Paid == 3);
    }

    /// <summary>
    /// X spells: the bot's X was its land count, tapped lands included, so
    /// every X spell was reversed at payment. X is now the largest the cost
    /// can be paid with (CR 107.3a). Wrath of the Skies {X}{W}{W}, Green
    /// Sun's Zenith {X}{G}, Blaze {X}{R} (March of Wretched Sorrow {X}{B} is not
    /// playable until #4236, #4156).
    /// </summary>
    [Theory]
    [InlineData("Green Sun's Zenith", "Forest", "Grizzly Bears")]
    // Memnite (mana value 0): a Wrath of the Skies that reaches no permanent is
    // not cast by the bot (#4318), so the filler is one even X = 0 reaches.
    [InlineData("Wrath of the Skies", "Plains", "Memnite")]
    [InlineData("Blaze", "Mountain", "Grizzly Bears")]
    public async Task XSpells_AreCastWithAnXTheBotCanPay(string spell, string land, string filler)
    {
        var (reversed, cast) = await Play(
            Deck((land, 18), (spell, 12), (filler, 10)),
            Deck(("Forest", 20), ("Grizzly Bears", 20)),
            seed: 3);

        reversed.Should().NotContain(r => r.Contains("mana payment failed"));
        cast.Should().Contain(spell, "the X chosen is one the bot's mana pays (CR 107.3a, 601.2f)");
    }
}
