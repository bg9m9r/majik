using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Random;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// CR 701.6a / 400.1 — cards that counter (or exile) a spell do it in a real
/// game. Every card is built the production way (deck shells bound by the
/// facade), so the factories run without a captured stack. Issue 3585: these
/// factories fell back to listing the card in the graveyard or exile while
/// the spell stayed on the stack and resolved anyway.
/// </summary>
public class CounterFactoriesInAGameTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    private sealed record Step(bool Alice, string Card, Func<bool> When);

    private sealed class Table
    {
        public required GameFacade Facade { get; init; }
        public Card Get(string name) =>
            (Card)Facade.Alice.Zones.Hand.GetCards().Concat(Facade.Bob.Zones.Hand.GetCards())
                .First(c => c.Name == name);
    }

    private static Table Build(string[] aliceHand, CardSubtype[] aliceLands, string[] bobHand, CardSubtype[] bobLands,
        Func<ICard>? aliceFiller = null)
    {
        List<ICard> Deck(string[] real, Func<ICard> filler) => Enumerable.Range(0, 20).Select(_ => filler())
            .Concat(real.Select(n => DeckCardShellBuilder.Build(Repo.GetByName(n)!)))
            .ToList();
        ICard Wastes() => new Land("Wastes");
        var facade = GameFacade.Create("Alice", "Bob", Deck(aliceHand, aliceFiller ?? Wastes), Deck(bobHand, Wastes), cardRepo: Repo);
        void Seat(Player p, string[] hand, CardSubtype[] lands)
        {
            foreach (var name in hand)
            {
                var built = p.Zones.Library.GetCards().First(c => c.Name == name);
                p.Zones.Library.RemoveCard(built);
                p.Zones.Hand.AddCard(built);
                built.SetZone(ZoneType.Hand);
            }
            foreach (var sub in lands)
            {
                var land = new Land(sub.ToString(), supertypes: new[] { CardSupertype.Basic }, subtypes: new[] { sub });
                land.SetOwner(p); land.ChangeController(p);
                land.SetZone(ZoneType.Battlefield);
                OracleManaBinder.BindBasicLandMana(land, p);
                p.Zones.Battlefield.AddCard(land);
            }
        }
        Seat(facade.Alice, aliceHand, aliceLands);
        Seat(facade.Bob, bobHand, bobLands);
        return new Table { Facade = facade };
    }

    /// <summary>Plays the game, casting each step's card when its seat has
    /// priority, the condition holds and the card is castable; every other
    /// decision takes the first legal answer (targets: a spell on the stack,
    /// else the opponent).</summary>
    private static Task Play(Table t, int maxTurns, int firstSlot, params Step[] steps) =>
        Play(t, maxTurns, firstSlot, observe: null, steps);

    /// <summary><see cref="Play(Table, int, int, Step[])"/>, with
    /// <paramref name="observe"/> shown every priority prompt before it is
    /// answered; a command it returns answers that prompt instead.</summary>
    private static async Task Play(Table t, int maxTurns, int firstSlot, Func<PromptDto, GameCommand?>? observe, params Step[] steps)
    {
        var f = t.Facade;
        var done = new HashSet<Step>();
        var unanswered = new List<string>();
        var seen = new List<string>();
        using var sub = f.SubscribePrompts(p =>
        {
            try { Answer(p); }
            catch (Exception ex) { lock (unanswered) unanswered.Add($"script threw on {string.Join("/", p.ExpectedKinds)}: {ex.Message}"); }
        });
        void Answer(PromptDto p)
        {
            var alice = p.PlayerId == f.Alice.Id;
            lock (seen) seen.Add($"{(alice ? "A" : "B")}:{string.Join("/", p.ExpectedKinds)}:{p.Label}");
            var me = alice ? f.Alice : f.Bob;
            var them = alice ? f.Bob : f.Alice;
            GameCommand? answer = null;
            if (p.ExpectedKinds.Contains(nameof(MulliganCommand))) answer = new MulliganCommand(Keep: true);
            else if (p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand)))
                answer = new ChooseTargetsCommand(new[]
                {
                    p.StackCandidates is { Count: > 0 } s ? s[0].Id
                    : p.PlayerCandidates is { Count: > 0 } pl ? pl.First(c => c.Id == them.Id).Id
                    : p.Candidates![0].InstanceId,
                });
            else if (p.ExpectedKinds.Contains(nameof(ChooseManaCommand)))
                answer = new ChooseManaCommand(me.Zones.Battlefield.GetCards().OfType<Land>()
                    .Where(l => !l.IsTapped).Select(l => l.InstanceId).ToList());
            else if (p.ExpectedKinds.Contains(nameof(ChooseXCommand))) answer = new ChooseXCommand(0);
            else if (CleanupDiscardAnswer.For(p) is { } discard) answer = discard;
            else if (p.ExpectedKinds.Contains(nameof(ChooseYesNoCommand))) answer = new ChooseYesNoCommand(true);
            else if (p.ExpectedKinds.Contains(nameof(PassPriorityCommand)))
            {
                var observed = observe?.Invoke(p);
                Step? step;
                lock (done)
                    step = steps.FirstOrDefault(s => s.Alice == alice && !done.Contains(s) && s.When()
                        && p.LegalActions?.CastableCardIds.Contains(t.Get(s.Card).InstanceId) == true);
                if (observed != null) answer = observed;
                else if (step != null)
                {
                    lock (done) done.Add(step);
                    answer = new CastSpellCommand(t.Get(step.Card).InstanceId, Array.Empty<Guid>(), null, null);
                }
                else answer = new PassPriorityCommand();
            }
            else if (p.ExpectedKinds.Contains(nameof(DeclareAttackersCommand))) answer = new DeclareAttackersCommand(Array.Empty<AttackerDeclarationDto>());
            else if (p.ExpectedKinds.Contains(nameof(DeclareBlockersCommand))) answer = new DeclareBlockersCommand(Array.Empty<BlockerDeclarationDto>());
            else lock (unanswered) unanswered.Add(string.Join("/", p.ExpectedKinds));
            if (answer != null)
            {
                var sent = answer with { PlayerId = p.PlayerId };
                _ = f.SubmitAsync(sent).ContinueWith(r =>
                {
                    lock (unanswered) unanswered.Add($"{sent.GetType().Name} rejected: {r.Exception!.InnerException!.Message}");
                }, TaskContinuationOptions.OnlyOnFaulted);
            }
        }
        await f.StartFullGameAsync(firstPlayerSlot: firstSlot, maxTurns: maxTurns, rng: new GameRandom(1));
        var game = f.FullGameTask!;
        var finished = await Task.WhenAny(game, Task.Delay(TimeSpan.FromSeconds(30))) == game;
        unanswered.Should().BeEmpty("the script answers every prompt");
        finished.Should().BeTrue($"the game reaches its turn limit (last prompts: {string.Join(" | ", seen.TakeLast(8))}; scripted cards: {string.Join(", ", steps.Select(s => $"{s.Card}@{Zone(t, s.Card)}"))})");
        await game;
        done.Should().HaveCount(steps.Length, "every scripted cast happened");
    }

    private static string Zone(Table t, string name) =>
        string.Join("+", new[] { t.Facade.Alice, t.Facade.Bob }
            .SelectMany(p => Enum.GetValues<ZoneType>().Where(z => z != ZoneType.None).Where(z => z != ZoneType.Sideboard && z != ZoneType.Command)
                .Select(z => (z, p.Zones.GetZone(z))))
            .Where(x => x.Item2.GetCards().Any(c => c.Name == name))
            .Select(x => x.z.ToString()).Distinct());

    private static void ShouldBeOnlyIn(Player owner, ICard card, ZoneType zone)
    {
        card.Zone.Should().Be(zone);
        foreach (var z in new[] { ZoneType.Stack, ZoneType.Battlefield, ZoneType.Graveyard, ZoneType.Exile, ZoneType.Hand })
            owner.Zones.GetZone(z).GetCards().Contains(card).Should().Be(z == zone,
                $"CR 400.1 — {card.Name} is listed in the {zone} only (checked {z})");
    }

    [Fact]
    public async Task Counterbalance_CountersAnOpponentsSpell_WhoseManaValueMatchesTheRevealedCard()
    {
        var t = Build(new[] { "Counterbalance" }, new[] { CardSubtype.Island, CardSubtype.Island },
            new[] { "Lightning Bolt" }, new[] { CardSubtype.Mountain },
            // Every card in Alice's library has mana value 1, so whichever is
            // on top when Counterbalance reveals matches Bolt (CR 202.3).
            aliceFiller: () => new Instant("Opt", "{U}"));
        var counterbalance = t.Get("Counterbalance");
        var bolt = t.Get("Lightning Bolt");

        await Play(t, 1, 0,
            new Step(true, "Counterbalance", () => true),
            new Step(false, "Lightning Bolt", () => counterbalance.Zone == ZoneType.Battlefield));

        t.Facade.Alice.LifeTotal.Should().Be(20, "the countered Bolt does not resolve");
        ShouldBeOnlyIn(t.Facade.Bob, bolt, ZoneType.Graveyard);
    }

    // ── #3752 Spell Snare: "Counter target spell with mana value 2." ──────

    [Fact]
    public async Task SpellSnare_CountersASpellWithManaValueTwo()
    {
        var t = Build(new[] { "Spell Snare" }, new[] { CardSubtype.Island },
            new[] { "Searing Spear" }, new[] { CardSubtype.Mountain, CardSubtype.Mountain });
        var spear = t.Get("Searing Spear");
        var snare = t.Get("Spell Snare");

        await Play(t, 1, 0,
            new Step(false, "Searing Spear", () => true),
            new Step(true, "Spell Snare", () => spear.Zone == ZoneType.Stack));

        t.Facade.Alice.LifeTotal.Should().Be(20, "Searing Spear (mana value 2) was countered");
        ShouldBeOnlyIn(t.Facade.Bob, spear, ZoneType.Graveyard);
        ShouldBeOnlyIn(t.Facade.Alice, snare, ZoneType.Graveyard);
    }

    [Theory]
    [InlineData("Lightning Bolt", 1)]
    [InlineData("Skewer the Critics", 3)]
    public async Task SpellSnare_IsNotOffered_AndAForcedCastRewinds_AgainstOtherManaValues(string spell, int manaValue)
    {
        var t = Build(new[] { "Spell Snare" }, new[] { CardSubtype.Island },
            new[] { spell }, new[] { CardSubtype.Mountain, CardSubtype.Mountain, CardSubtype.Mountain });
        var theirs = t.Get(spell);
        var snare = t.Get("Spell Snare");
        var sawItOnTheStack = false;
        var offered = false;
        var forced = false;

        // Bob's turn first, so he can cast a sorcery.
        await Play(t, 1, 1, p =>
        {
            if (p.PlayerId != t.Facade.Alice.Id || theirs.Zone != ZoneType.Stack) return null;
            sawItOnTheStack = true;
            offered |= p.LegalActions?.CastableCardIds.Contains(snare.InstanceId) == true;
            if (forced || p.LegalActions is null) return null;
            // A scripted cast aimed at it anyway finds no legal target and is
            // rewound (CR 601.2c, 732.2), as any forced cast with none is.
            forced = true;
            return new CastSpellCommand(snare.InstanceId, new[] { theirs.InstanceId }, null, null);
        }, new Step(false, spell, () => true));

        sawItOnTheStack.Should().BeTrue();
        offered.Should().BeFalse($"{spell} has mana value {manaValue}, not 2 (CR 202.3, 601.2c)");
        forced.Should().BeTrue("control: the forced cast was submitted");
        snare.Zone.Should().Be(ZoneType.Hand, "the cast is rewound: Spell Snare has no legal target");
        t.Facade.Alice.LifeTotal.Should().Be(17, $"{spell} resolved");
    }

    // ── #3752 the class: "counter target [type] spell with mana value N
    // [or less / or greater]" (CR 202.3, 601.2c, 608.2b) ─────────────────

    [Theory]
    [InlineData("Disdainful Stroke", 2, "Thundermaw Hellkite", "Lightning Bolt")]
    [InlineData("Thoughtbind", 3, "Lightning Bolt", "Thundermaw Hellkite")]
    [InlineData("Horribly Awry", 2, "Goblin Guide", "Thundermaw Hellkite")]
    [InlineData("Minor Misstep", 1, "Lightning Bolt", "Searing Spear")]
    public async Task ManaValueCounter_CountersAQualifyingSpell(string counter, int islands, string qualifying, string _)
    {
        var t = Build(new[] { counter }, Enumerable.Repeat(CardSubtype.Island, islands).ToArray(),
            new[] { qualifying }, Enumerable.Repeat(CardSubtype.Mountain, 5).ToArray());
        var theirs = t.Get(qualifying);
        var mine = t.Get(counter);

        // Bob's turn first, so he can cast a creature.
        await Play(t, 1, 1,
            new Step(false, qualifying, () => true),
            new Step(true, counter, () => theirs.Zone == ZoneType.Stack));

        ShouldBeOnlyIn(t.Facade.Alice, mine, ZoneType.Graveyard);
        // Horribly Awry: "If that spell is countered this way, exile it instead."
        ShouldBeOnlyIn(t.Facade.Bob, theirs, counter == "Horribly Awry" ? ZoneType.Exile : ZoneType.Graveyard);
        t.Facade.Alice.LifeTotal.Should().Be(20, $"{qualifying} was countered");
    }

    [Theory]
    [InlineData("Disdainful Stroke", 2, "Thundermaw Hellkite", "Lightning Bolt")]
    [InlineData("Thoughtbind", 3, "Lightning Bolt", "Thundermaw Hellkite")]
    [InlineData("Horribly Awry", 2, "Goblin Guide", "Thundermaw Hellkite")]
    [InlineData("Horribly Awry", 2, "Goblin Guide", "Lightning Bolt")]
    [InlineData("Minor Misstep", 1, "Lightning Bolt", "Searing Spear")]
    public async Task ManaValueCounter_IsNotOfferedAgainstOtherSpells(string counter, int islands, string _, string other)
    {
        var t = Build(new[] { counter }, Enumerable.Repeat(CardSubtype.Island, islands).ToArray(),
            new[] { other }, Enumerable.Repeat(CardSubtype.Mountain, 5).ToArray());
        var theirs = t.Get(other);
        var mine = t.Get(counter);
        var sawItOnTheStack = false;
        var offered = false;

        await Play(t, 1, 1, p =>
        {
            if (p.PlayerId != t.Facade.Alice.Id || theirs.Zone != ZoneType.Stack) return null;
            sawItOnTheStack = true;
            offered |= p.LegalActions?.CastableCardIds.Contains(mine.InstanceId) == true;
            return null;
        }, new Step(false, other, () => true));

        sawItOnTheStack.Should().BeTrue();
        offered.Should().BeFalse($"{counter} cannot target {other} (CR 601.2c)");
        mine.Zone.Should().Be(ZoneType.Hand);
        theirs.Zone.Should().NotBe(ZoneType.Stack, $"{other} resolved");
    }

    [Fact]
    public async Task FrilledMystic_CountersTheTargetSpell()
    {
        var t = Build(new[] { "Frilled Mystic" },
            new[] { CardSubtype.Forest, CardSubtype.Forest, CardSubtype.Island, CardSubtype.Island },
            new[] { "Lightning Bolt" }, new[] { CardSubtype.Mountain });
        var bolt = t.Get("Lightning Bolt");

        await Play(t, 1, 0,
            new Step(false, "Lightning Bolt", () => true),
            new Step(true, "Frilled Mystic", () => bolt.Zone == ZoneType.Stack));

        t.Facade.Alice.LifeTotal.Should().Be(20, "the countered Bolt does not resolve");
        ShouldBeOnlyIn(t.Facade.Bob, bolt, ZoneType.Graveyard);
    }

    [Fact]
    public async Task SpellstutterSprite_CountersATargetSpellWithManaValueUpToItsFaeries()
    {
        var t = Build(new[] { "Spellstutter Sprite" }, new[] { CardSubtype.Island, CardSubtype.Island },
            new[] { "Lightning Bolt" }, new[] { CardSubtype.Mountain });
        var bolt = t.Get("Lightning Bolt");

        await Play(t, 1, 0,
            new Step(false, "Lightning Bolt", () => true),
            new Step(true, "Spellstutter Sprite", () => bolt.Zone == ZoneType.Stack));

        t.Facade.Alice.LifeTotal.Should().Be(20, "the countered Bolt does not resolve");
        ShouldBeOnlyIn(t.Facade.Bob, bolt, ZoneType.Graveyard);
    }

    [Fact]
    public async Task SpellQueller_ExilesTheTargetSpell()
    {
        var t = Build(new[] { "Spell Queller" },
            new[] { CardSubtype.Plains, CardSubtype.Island, CardSubtype.Island },
            new[] { "Lightning Bolt" }, new[] { CardSubtype.Mountain });
        var bolt = t.Get("Lightning Bolt");

        await Play(t, 1, 0,
            new Step(false, "Lightning Bolt", () => true),
            new Step(true, "Spell Queller", () => bolt.Zone == ZoneType.Stack));

        t.Facade.Alice.LifeTotal.Should().Be(20, "the exiled Bolt does not resolve");
        ShouldBeOnlyIn(t.Facade.Bob, bolt, ZoneType.Exile);
    }

    [Fact]
    public async Task VoraciousGreatshark_CountersACreatureSpell()
    {
        var t = Build(new[] { "Voracious Greatshark" },
            Enumerable.Repeat(CardSubtype.Island, 5).ToArray(),
            new[] { "Grizzly Bears" }, new[] { CardSubtype.Forest, CardSubtype.Forest });
        var bears = t.Get("Grizzly Bears");

        await Play(t, 1, 1,
            new Step(false, "Grizzly Bears", () => true),
            new Step(true, "Voracious Greatshark", () => bears.Zone == ZoneType.Stack));

        ShouldBeOnlyIn(t.Facade.Bob, bears, ZoneType.Graveyard);
    }

    // ── "If that spell is countered this way, ... instead" (issue 3604) ──

    [Fact]
    public async Task ForceOfNegation_ExilesTheSpellItCounters()
    {
        var t = Build(new[] { "Force of Negation" },
            new[] { CardSubtype.Island, CardSubtype.Island, CardSubtype.Island },
            new[] { "Lightning Bolt" }, new[] { CardSubtype.Mountain });
        var bolt = t.Get("Lightning Bolt");

        await Play(t, 1, 1,
            new Step(false, "Lightning Bolt", () => true),
            new Step(true, "Force of Negation", () => bolt.Zone == ZoneType.Stack));

        t.Facade.Alice.LifeTotal.Should().Be(20, "the countered Bolt does not resolve");
        ShouldBeOnlyIn(t.Facade.Bob, bolt, ZoneType.Exile);
    }

    [Fact]
    public async Task NoMoreLies_ExilesTheSpell_WhoseControllerCannotPay()
    {
        var t = Build(new[] { "No More Lies" }, new[] { CardSubtype.Plains, CardSubtype.Island },
            new[] { "Lightning Bolt" }, new[] { CardSubtype.Mountain });
        var bolt = t.Get("Lightning Bolt");

        await Play(t, 1, 1,
            new Step(false, "Lightning Bolt", () => true),
            new Step(true, "No More Lies", () => bolt.Zone == ZoneType.Stack));

        t.Facade.Alice.LifeTotal.Should().Be(20, "Bob has no mana left to pay {3}");
        ShouldBeOnlyIn(t.Facade.Bob, bolt, ZoneType.Exile);
    }

    [Fact]
    public async Task Remand_ReturnsTheSpellToItsOwnersHand_AndDrawsACard()
    {
        var t = Build(new[] { "Remand" }, new[] { CardSubtype.Island, CardSubtype.Island },
            new[] { "Lightning Bolt" }, new[] { CardSubtype.Mountain });
        var bolt = t.Get("Lightning Bolt");
        var remand = t.Get("Remand");
        var aliceLibrary = t.Facade.Alice.Zones.Library.Count;

        await Play(t, 1, 1,
            new Step(false, "Lightning Bolt", () => true),
            new Step(true, "Remand", () => bolt.Zone == ZoneType.Stack));

        t.Facade.Alice.LifeTotal.Should().Be(20);
        remand.Zone.Should().Be(ZoneType.Graveyard);
        ShouldBeOnlyIn(t.Facade.Bob, bolt, ZoneType.Hand);
        t.Facade.Alice.Zones.Library.Count.Should().Be(aliceLibrary - 7 - 1,
            "Alice draws her opening seven, then Remand's card (she is not the active player, so she has no draw step)");
    }
}
