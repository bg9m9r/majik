using System.Text.Json;
using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckValidation;

/// <summary>
/// #4118 — line 0 of every card in the validated decks: its printed
/// characteristics (CR 109.3) and its cost (CR 601.2f-h), proven in real games
/// with deck-built cards. One proof, driven from the card data: the expected
/// values come from the embedded printed card, the observed ones from a real
/// game (<see cref="GameFacade"/>) and the client's snapshot DTO.
/// <list type="bullet">
/// <item>A spell or nonland permanent card: cast from lands that make exactly
/// its printed cost, it is accepted. On the stack and where it ends up, the
/// snapshot shows the printed name, mana cost, mana value, colours,
/// supertypes, types, subtypes, P/T and loyalty. A permanent enters the
/// battlefield; an instant or sorcery goes to the graveyard. One mana short,
/// and the right amount in the wrong colour, it is not offered and a cast is
/// refused.</item>
/// <item>A land: it is played as a land, never cast; a second land in the same
/// turn is not offered (CR 305.2). On the battlefield the snapshot shows its
/// characteristics, and each basic land type gives its mana (CR 305.6).</item>
/// <item>A legendary permanent: with a second one on the battlefield, the
/// legend rule leaves one (CR 704.5j).</item>
/// <item>A split card: in hand it has both halves' characteristics combined
/// (CR 709.4). Each half is cast on its own for exactly its cost, and on the
/// stack it has only that half's characteristics (CR 709.3b). One mana short,
/// or the wrong colour, the half is not offered.</item>
/// </list>
/// The line-0 claims of the validation tables are generated from the same
/// card list (<see cref="Claims"/>): a card claims line 0 only when it is in
/// this proof, not in <see cref="NotYet"/>, and structurally proved
/// (<see cref="PrintedStructure"/>: its built card equals the card data, face by face).
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class CharacteristicsInAGameTests
{
    /// <summary>The name the validation tables show for this proof.</summary>
    public const string ProofName = "CharacteristicsInAGameTests.EveryCard_HasItsPrintedCharacteristics_AndCost";

    /// <summary>Cards whose line 0 does not hold yet, one entry per card, sorted
    /// by name, each value starting with its open item (<c>"#1234 reason"</c>).
    /// They are not claimed (#4334).</summary>
    public static readonly IReadOnlyDictionary<string, string> NotYet = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Urza's Mine"] = "#4373 the snapshot shows the subtype \"Urzas\", not \"Urza's\"",
        ["Urza's Power Plant"] = "#4373 the snapshot shows the subtype \"Urzas\", not \"Urza's\"",
        ["Urza's Tower"] = "#4373 the snapshot shows the subtype \"Urzas\", not \"Urza's\"",
    };

    private static readonly EmbeddedCardRepository Repo = new();

    /// <summary>Every card of the validated decks, every card outside them
    /// that a <see cref="ValidatesAttribute"/> claims a line of (#4886: a
    /// card's done record needs its line 0 too), the cards whose rules text
    /// families claim in full (#4888), and the cards the engine
    /// builds with no factory (the basic lands and the vanilla creatures), and
    /// every other pool card that no rule but its record refuses and that has no
    /// rules text (#5374), and every reversible printing of one of them (#5378).</summary>
    public static IReadOnlyList<string> AllCards()
    {
        var cards = AllPrintedCards();
        return cards.Concat(Repo.Search(null, implementedOnly: false, limit: int.MaxValue)
                .Where(r => CardItPrints(r) is { } printed && cards.Contains(printed, StringComparer.Ordinal)).Select(r => r.Name))
            .Distinct().OrderBy(c => c, StringComparer.Ordinal).ToList();
    }

    /// <summary>The card a reversible printing prints on both sides (pool row "Mountain // Mountain",
    /// layout reversible_card): a game builds it as that card, so its record is that card's, and its
    /// cast-and-pass game is that card's. Null for any other row.</summary>
    public static string? CardItPrints(CardEntity row) =>
        row.Layout == "reversible_card" && row.Faces.Count >= 2 && row.Faces.All(f => f.Name == row.Faces[0].Name) && row.Name != row.Faces[0].Name
            ? row.Faces[0].Name : null;

    private static IReadOnlyList<string> AllPrintedCards() =>
        Majik.Core.Api.Tests.DeckValidation.DeckValidation.Decks
            .SelectMany(Majik.Core.Api.Tests.DeckValidation.DeckValidation.Cards)
            .Concat(Majik.Core.Api.Tests.DeckValidation.DeckValidation.Attributed().Select(a => a.Item1.Card))
            .Concat(ImplementedCardNames.InlineFallbackNames)
            .Concat(OnlyLineZero)
            .Concat(Majik.Core.Api.Tests.Families.FamilyRegistry.CardsMadeOfFamilies())
            .Concat(Majik.Core.Api.Tests.Families.FamilyCards.WithoutRulesText().Select(c => c.Name))
            .Distinct().OrderBy(c => c, StringComparer.Ordinal).ToList();

    /// <summary>Cards outside the validated decks with no rules text: line 0
    /// is all there is to prove (#4886). One entry per card, sorted.</summary>
    public static readonly string[] OnlyLineZero =
    [
        "Phyrexian Walker",
    ];

    /// <summary>The line-0 claims this proof makes.
    /// A card claims it only when its structure is proved too: every face of the card data is built, and
    /// equal to it (<see cref="PrintedStructure"/>, #5378).</summary>
    public static IEnumerable<string> Claims() => AllCards().Where(c => !NotYet.ContainsKey(c) && PrintedStructure.IsProved(c));

    public static TheoryData<string> Cards()
    {
        var data = new TheoryData<string>();
        foreach (var c in Claims()) data.Add(c);
        return data;
    }

    [Theory]
    [MemberData(nameof(Cards))]
    public async Task EveryCard_HasItsPrintedCharacteristics_AndCost(string name)
    {
        // A reversible printing is played as the card it prints twice.
        var row = Repo.GetByName(name) ?? throw new InvalidOperationException(name);
        var printed = Printed.Of(CardItPrints(row) is { } twice ? Repo.GetByName(twice)! : row);
        if (printed.Faces is { } faces)
        {
            SplitCardInHand(printed);
            foreach (var half in faces)
            {
                await CastHalfForExactlyItsCost(printed, half);
                await HalfNotCastable(printed, half, OneShort(half), "one mana short");
                if (WrongColour(half) is { } wrongHalf)
                    await HalfNotCastable(printed, half, wrongHalf, "the right amount in the wrong colour");
            }
        }
        else if (printed.Types.Contains("Land"))
        {
            await LandIsPlayedAsALand(printed);
        }
        else
        {
            await CastForExactlyItsCost(printed);
            // A Phyrexian pip may be paid with 2 life instead of mana (CR 107.4f): a cost with one is castable a mana short.
            // A card that costs {0} has no smaller payment: it is cast with no mana at all (#4910).
            if (!(printed.ManaCost ?? "").Contains("/P", StringComparison.Ordinal) && PayingLands(printed).Count > 0)
            {
                await NotCastable(printed, WithoutAlternative(printed, OneShort(printed)), "one mana short");
                if (WrongColour(printed) is { } wrong)
                    await NotCastable(printed, WithoutAlternative(printed, wrong), "the right amount in the wrong colour");
            }
        }
        if (printed.Supertypes.Contains("Legendary"))
            await LegendRuleLeavesOne(printed);
    }

    // ── spells and nonland permanents ───────────────────────────────────

    private static async Task CastForExactlyItsCost(Printed printed)
    {
        var t = Table(printed, PayingLands(printed));
        var card = t.In(t.Alice, ZoneType.Hand, printed.Name);
        // A card whose own ability changes its characteristics off the
        // battlefield (Grist, #4171) shows them in hand too.
        if (printed.OffBattlefield is not null || printed.IsFlip)
            Matches(t.Facade.GetStateFor(t.Alice.Id)!.Players.Single(p => p.Id == t.Alice.Id).Hand.Cards.Single(c => c.InstanceId == card.InstanceId),
                printed, stackX: null, where: "in hand");
        var x = printed.XSymbols > 0 ? 1 : (int?)null;
        t.XAnswer = x;
        bool? offered = null;
        CardSnapshotDto? onStack = null;
        var sent = false;
        var first = SpellToAnswer(t, printed);

        GameCommand? Alice(PromptDto p)
        {
            if (!t.AliceTurn || !t.IsMain) return null;
            if (first.Cast(t) is { } before) return before;
            if (!sent && t.StackCount == first.StackBefore)
            {
                offered = p.LegalActions?.CastableCardIds?.Contains(card.InstanceId) == true;
                sent = true;
                return LiveTable.Cast(card, x);
            }
            if (onStack is null && t.StackCount > 0)
                onStack = t.Facade.GetStateFor(t.Alice.Id)!.Stack.FirstOrDefault(s => s.Card?.InstanceId == card.InstanceId)?.Card;
            return null;
        }

        await t.RunAsync(Alice, maxTurns: 1);
        t.Problems.Should().BeEmpty($"{printed.Name} is cast for exactly its printed cost");
        first.WasAnswered(printed);
        offered.Should().BeTrue($"{printed.Name} is offered with lands that make {printed.ManaCost}");
        onStack.Should().NotBeNull($"{printed.Name} was on the stack");
        Matches(onStack!, printed, stackX: x, where: "on the stack");

        if (printed.IsPermanent)
        {
            card.Zone.Should().Be(ZoneType.Battlefield, $"{printed.Name} is a permanent spell and enters the battlefield (CR 608.3)");
            var counters = card is Permanent perm
                ? perm.Counters.Count(CounterType.PlusOnePlusOne) - perm.Counters.Count(CounterType.MinusOneMinusOne)
                : 0;
            // CR 111.10j, 613.4b: a card whose own enters ability put a Cursed Role on it
            // (Cursed Courtier) has base power and toughness 1/1 from then on.
            var cursed = card is Permanent host && host.Attachments.Any(a => a.IsToken && a.Name == Majik.Core.Tokens.PredefinedToken.CursedRole.TokenName);
            Matches(Snapshot(t, card), printed, stackX: null, where: "on the battlefield", counters: counters,
                setBase: cursed ? (1, 1) : null);
        }
        else
        {
            var (zone, why) = AfterResolving(printed);
            card.Zone.Should().Be(zone, why);
        }
    }

    /// <summary>Where an instant or sorcery goes as it resolves: its owner's
    /// graveyard (CR 608.2n), unless its own text puts it elsewhere ("Shuffle
    /// Green Sun's Zenith into its owner's library").</summary>
    private static (ZoneType Zone, string Why) AfterResolving(Printed printed)
    {
        var text = Repo.GetByName(printed.Name)?.OracleText ?? "";
        if (text.Contains($"{printed.Name} into its owner's library", StringComparison.Ordinal))
            return (ZoneType.Library, $"{printed.Name}'s own text shuffles it into its owner's library");
        if (text.Contains($"Exile {printed.Name}", StringComparison.Ordinal))
            return (ZoneType.Exile, $"{printed.Name}'s own text exiles it");
        return (ZoneType.Graveyard, $"{printed.Name} is an instant or sorcery and goes to the graveyard (CR 608.2n)");
    }

    private static async Task NotCastable(Printed printed, IReadOnlyList<string> lands, string why)
    {
        var t = Table(printed, lands);
        var card = t.In(t.Alice, ZoneType.Hand, printed.Name);
        var x = printed.XSymbols > 0 ? 1 : (int?)null;
        t.XAnswer = x;
        bool? offered = null;
        var sent = false;
        var first = SpellToAnswer(t, printed);

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain) return null;
            if (first.Cast(t) is { } before) return before;
            if (sent || t.StackCount != first.StackBefore) return null;
            sent = true;
            offered = p.LegalActions?.CastableCardIds?.Contains(card.InstanceId) == true;
            return LiveTable.Cast(card, x);
        }, maxTurns: 1);

        if (printed.XSymbols == 0 || why != "one mana short")
            offered.Should().BeFalse($"{printed.Name} is not offered: {why} ({string.Join(", ", lands)} for {printed.ManaCost})");
        // With X, one mana short still pays X = 0 (CR 107.3), so the card may
        // be offered; the cast with X = 1 is refused.
        card.Zone.Should().Be(ZoneType.Hand, $"a cast of {printed.Name} with X = {x} is refused: {why}");
        t.Problems.Where(p => !p.Contains("rejected", StringComparison.Ordinal)).Should().BeEmpty();
    }

    // ── split cards (CR 709) ────────────────────────────────────────────

    private static void SplitCardInHand(Printed whole)
    {
        var t = Table(whole, Array.Empty<string>());
        var card = t.In(t.Alice, ZoneType.Hand, whole.Faces![0].Name);
        var me = t.Facade.GetStateFor(t.Alice.Id)!.Players.Single(p => p.Id == t.Alice.Id);
        var snap = me.Hand.Cards.Single(c => c.InstanceId == card.InstanceId);
        Matches(snap, whole, stackX: null, where: "in hand (both halves combined, CR 709.4)");
    }

    private static async Task CastHalfForExactlyItsCost(Printed whole, Printed half)
    {
        var t = Table(whole, PayingLands(half), "Glorious Anthem");
        var card = t.In(t.Alice, ZoneType.Hand, whole.Faces![0].Name);
        bool? offered = null;
        CardSnapshotDto? onStack = null;
        var sent = false;

        GameCommand? Alice(PromptDto p)
        {
            if (!t.AliceTurn || !t.IsMain) return null;
            if (!sent && t.StackCount == 0)
            {
                sent = true;
                var option = HalfOption(p, card, half);
                offered = option is not null;
                return option is null ? null : new CastSpellCommand(card.InstanceId, Array.Empty<Guid>(), null, null, option.Id);
            }
            if (onStack is null && t.StackCount > 0)
                onStack = t.Facade.GetStateFor(t.Alice.Id)!.Stack.FirstOrDefault(s => s.Card?.InstanceId == card.InstanceId)?.Card;
            return null;
        }

        await t.RunAsync(Alice, maxTurns: 1);

        t.Problems.Should().BeEmpty($"{half.Name} is cast for exactly its printed cost");
        offered.Should().BeTrue($"{half.Name} is offered with lands that make {half.ManaCost}");
        onStack.Should().NotBeNull($"{half.Name} was on the stack");
        Matches(onStack!, half, stackX: null, where: "on the stack (only the cast half, CR 709.3b)");
        card.Zone.Should().Be(ZoneType.Graveyard, $"{whole.Name} is an instant or sorcery and goes to the graveyard (CR 608.2n)");
    }

    private static async Task HalfNotCastable(Printed whole, Printed half, IReadOnlyList<string> lands, string why)
    {
        var t = Table(whole, lands, "Glorious Anthem");
        var card = t.In(t.Alice, ZoneType.Hand, whole.Faces![0].Name);
        bool? offered = null;

        await t.RunAsync(p =>
        {
            if (offered is not null || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            offered = HalfOption(p, card, half) is not null;
            return null;
        }, maxTurns: 1);

        offered.Should().BeFalse($"{half.Name} is not offered: {why} ({string.Join(", ", lands)} for {half.ManaCost})");
        card.Zone.Should().Be(ZoneType.Hand);
        t.Problems.Should().BeEmpty();
    }

    private static CastOptionDto? HalfOption(PromptDto p, ICard card, Printed half) =>
        p.LegalActions?.CastOptions?.FirstOrDefault(o => o.CardInstanceId == card.InstanceId && o.Label == $"Cast {half.Name}");

    // ── lands ───────────────────────────────────────────────────────────

    private static async Task LandIsPlayedAsALand(Printed printed)
    {
        // #4999 — a land whose own enters ability returns a land returns itself
        // when it is the only one: another land is there for it to return.
        var returnsALand = (Repo.GetByName(printed.Name)?.OracleText ?? "")
            .Contains(Majik.Core.CardText.LandEntersReturnALandFamily.Line, StringComparison.Ordinal);
        var t = LiveTable.Create(
            new Seat(Hand: new[] { printed.Name, "Wastes" }, Battlefield: returnsALand ? new[] { "Wastes" } : []), new Seat());
        if (returnsALand) t.PreferTargets.Add(t.Alice.Zones.Battlefield.GetCards().Single().InstanceId);
        var land = t.In(t.Alice, ZoneType.Hand, printed.Name);
        var second = t.Alice.Zones.Hand.GetCards().First(c => c.Name == "Wastes" && c.InstanceId != land.InstanceId);
        bool? playable = null, castable = null, secondPlayable = null;
        var step = 0;

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            switch (step++)
            {
                case 0:
                    playable = p.LegalActions?.PlayableLandIds?.Contains(land.InstanceId) == true;
                    castable = p.LegalActions?.CastableCardIds?.Contains(land.InstanceId) == true;
                    return new PlayLandCommand(land.InstanceId);
                case 1:
                    secondPlayable = p.LegalActions?.PlayableLandIds?.Contains(second.InstanceId) == true;
                    return new PlayLandCommand(second.InstanceId);
                default:
                    return null;
            }
        }, maxTurns: 1);

        playable.Should().BeTrue($"{printed.Name} is played as a land (CR 305.1)");
        castable.Should().BeFalse($"{printed.Name} is a land: it is never cast (CR 305.9)");
        secondPlayable.Should().BeFalse("only one land is played each turn (CR 305.2)");
        second.Zone.Should().Be(ZoneType.Hand, "the second land play is refused");
        t.Problems.Where(p => !p.Contains("PlayLandCommand rejected", StringComparison.Ordinal)).Should().BeEmpty();

        var onBattlefield = t.Alice.Zones.Battlefield.GetCards().FirstOrDefault(c => c.InstanceId == land.InstanceId);
        if (onBattlefield is null)
        {
            // A land that leaves at once (a fetchland is still there until its
            // ability is used, so this is only a land that sacrifices itself).
            land.Zone.Should().Be(ZoneType.Battlefield, $"{printed.Name} entered the battlefield");
            return;
        }
        var snap = Snapshot(t, land);
        Matches(snap, printed, stackX: null, where: "on the battlefield");
        foreach (var (type, colour) in BasicLandMana)
            if (printed.Subtypes.Contains(type))
                snap.ProducedManaColors.Should().Contain(colour, $"{printed.Name} is a {type}: it has \"{{T}}: Add {{{colour}}}\" (CR 305.6)");
    }

    private static readonly (string Type, string Colour)[] BasicLandMana =
    {
        ("Plains", "W"), ("Island", "U"), ("Swamp", "B"), ("Mountain", "R"), ("Forest", "G"),
    };

    // ── legendary ───────────────────────────────────────────────────────

    private static async Task LegendRuleLeavesOne(Printed printed)
    {
        var t = LiveTable.Create(new Seat(Battlefield: new[] { printed.Name, printed.Name }), new Seat());

        await t.RunAsync(_ => null, maxTurns: 1);

        t.Problems.Should().BeEmpty();
        t.Alice.Zones.Battlefield.GetCards().Count(c => c.Name == printed.Name).Should().Be(1,
            $"two legendary {printed.Name} on one side: the legend rule puts one into the graveyard (CR 704.5j)");
        // Klothys's own first-main trigger then exiles that card from the graveyard.
        t.Alice.Zones.Graveyard.GetCards().Concat(t.Alice.Zones.Exile.GetCards())
            .Count(c => c.Name == printed.Name).Should().Be(1);
    }

    // ── the game ────────────────────────────────────────────────────────

    /// <summary>Alice has the card in hand and <paramref name="lands"/>; Bob
    /// has two creatures, and an enchantment when the spell aims at one, so a
    /// spell with a target has one.</summary>
    private static LiveTable Table(Printed printed, IReadOnlyList<string> lands, params string[] bobAlso)
    {
        var text = Repo.GetByName(printed.Name)?.OracleText ?? "";
        // A fight spell also needs a creature of its caster's (#4888, Prey Upon),
        // and an additional cost something to be paid with (CR 601.2f).
        var spare = text.Contains("additional cost to cast this spell, discard a card", StringComparison.Ordinal)
            ? new[] { "Wastes" } : [];
        var fodder = text.Contains("Target creature you control fights", StringComparison.Ordinal)
            || text.Contains("additional cost to cast this spell, sacrifice an artifact or creature", StringComparison.Ordinal)
            ? new[] { "Memnite" } : [];
        // A God shows its printed types only with its devotion (CR 700.5).
        var devotion = text.Contains("your devotion to white is less than five", StringComparison.Ordinal)
            ? Enumerable.Repeat("Savannah Lions", 4)
            : text.Contains("your devotion to red and green is less than seven", StringComparison.Ordinal)
                ? Enumerable.Repeat("Burning-Tree Emissary", 3) : [];
        // A spell that destroys or exiles "target enchantment" has one to aim at (#5374).
        var enchantment = text.Contains("target enchantment", StringComparison.Ordinal) ? new[] { "Glorious Anthem" } : [];
        // A spell that destroys "target blue permanent" has one to aim at (#4374).
        var blue = text.Contains("target blue permanent", StringComparison.Ordinal) ? new[] { "Merfolk Looter" } : [];
        // A spell that exiles "target card from a graveyard" has one to aim at (#4374).
        var graveyard = text.Contains("target card from a graveyard", StringComparison.Ordinal) ? new[] { "Memnite" } : [];
        var t = LiveTable.Create(
            // The deck's split card is built as a card named after its first
            // half (#4118: see NotYet), so it is placed by that name.
            new Seat(Hand: [printed.Faces?[0].Name ?? printed.Name, .. spare, .. SpellItAnswers(text) is { } spell ? new[] { spell } : []],
                Battlefield: [.. lands, .. fodder, .. devotion, .. AnsweredSpellLand(text)]),
            new Seat(Battlefield: new[] { "Hill Giant", "Memnite" }.Concat(enchantment).Concat(blue).Concat(bobAlso).ToArray(), Graveyard: graveyard));
        t.PreferTargets.Add(t.Bob.Id);
        // An enters ability that divides damage among creatures has a creature of the opponent's to aim at,
        // not the card itself (#4910, Fury).
        if (text.Contains("among any number of target creatures", StringComparison.Ordinal))
            t.PreferTargets.Add(t.Bob.Zones.Battlefield.GetCards().First(c => c.Name == "Hill Giant").InstanceId);
        if (graveyard.Length > 0) t.PreferTargets.Add(t.Bob.Zones.Graveyard.GetCards().First().InstanceId);
        // A Leyline is declined before the game (CR 103.6), to be cast from hand.
        if (text.Contains("in your opening hand, you may begin the game with", StringComparison.Ordinal))
            t.YesNoAnswer = false;
        return t;
    }

    /// <summary>A spell whose only target is a spell cannot be cast with an
    /// empty stack (CR 601.2c, #4374): its caster first casts a spell that
    /// costs {0} for it to answer. A creature spell where the text asks for
    /// one, else an artifact spell (noncreature and colourless). Null for
    /// every other card.</summary>
    private static string? SpellItAnswers(string text)
    {
        // A spell that answers only instants or instants and sorceries (Dispel, Flare of Duplication) is
        // given an instant of another colour than its own, paid with a land of its own (#4374).
        if (System.Text.RegularExpressions.Regex.IsMatch(text, @"(Counter|Copy) target instant( or sorcery)? spell")) return "Giant Growth";
        var m = System.Text.RegularExpressions.Regex.Match(text, @"Counter target (?<kind>noncreature |colorless |creature |artifact |artifact or enchantment )?spell");
        // A modal spell with a mode that needs no spell is cast with that mode (Pyroblast).
        if (!m.Success || text.StartsWith("Choose one", StringComparison.Ordinal)) return null;
        return m.Groups["kind"].Value == "creature " ? "Memnite" : "Lotus Petal";
    }

    /// <summary>The land that pays for the spell the card answers, when that spell has a cost of its own:
    /// of its colour, which the card's own lands never are (Giant Growth, {G}).</summary>
    private static string[] AnsweredSpellLand(string text) =>
        SpellItAnswers(text) == "Giant Growth" ? ["Forest"] : [];

    /// <summary>The spell cast before the card of the proof, if it needs one.</summary>
    private sealed class Answered(ICard? spell)
    {
        private bool _sent;

        /// <summary>How many objects are on the stack when the card is cast.</summary>
        public int StackBefore => spell is null ? 0 : 1;

        /// <summary>The cast of the first spell, once, with an empty stack.</summary>
        public GameCommand? Cast(LiveTable table)
        {
            if (spell is null || _sent || table.StackCount != 0) return null;
            _sent = true;
            return LiveTable.Cast(spell);
        }

        /// <summary>The spell the card answered was countered (CR 701.6a).</summary>
        public void WasAnswered(Printed printed)
        {
            if (spell is null) return;
            spell.Zone.Should().Be(ZoneType.Graveyard, $"{printed.Name} answered {spell.Name}, which ends in its owner's graveyard (CR 701.6a, 608.2n)");
        }
    }

    private static Answered SpellToAnswer(LiveTable t, Printed printed) =>
        SpellItAnswers(Repo.GetByName(printed.Name)?.OracleText ?? "") is { } name
            ? new Answered(t.In(t.Alice, ZoneType.Hand, name))
            : new Answered(null);

    private static CardSnapshotDto Snapshot(LiveTable t, ICard card)
    {
        var me = t.Facade.GetStateFor(t.Alice.Id)!.Players.Single(p => p.Id == t.Alice.Id);
        return me.Battlefield.Cards.Single(c => c.InstanceId == card.InstanceId);
    }

    private static readonly Dictionary<char, string> BasicFor = new()
    {
        ['W'] = "Plains", ['U'] = "Island", ['B'] = "Swamp", ['R'] = "Mountain", ['G'] = "Forest", ['C'] = "Wastes",
    };

    /// <summary>Basic lands that make exactly the printed cost: one per
    /// coloured pip, a Wastes per generic mana, the first colour of a hybrid
    /// pip, the colour of a Phyrexian pip, and X = 1.</summary>
    private static List<string> PayingLands(Printed printed)
    {
        var lands = new List<string>();
        foreach (var pip in printed.Pips)
        {
            if (pip == "X") { lands.Add("Wastes"); continue; }
            if (int.TryParse(pip, out var n)) { lands.AddRange(Enumerable.Repeat("Wastes", n)); continue; }
            // A hybrid pip ({W/U}, {2/R}) is paid with its first colour.
            lands.Add(BasicFor[pip.First(BasicFor.ContainsKey)]);
        }
        return lands;
    }

    /// <summary>The basic lands that stand for a printed alternative cost ("sacrifice two Mountains",
    /// "return an Island", "if you control a Swamp"), as lands of the same colour that are no basic
    /// type. A card with such an alternative cost is refused one mana short only when its lands cannot
    /// pay it either (#4910, CR 118.9, 601.2f).</summary>
    private static readonly Dictionary<string, string> NotTheBasic = new()
    {
        ["Plains"] = "Adarkar Wastes", ["Island"] = "Adarkar Wastes", ["Swamp"] = "Underground River",
        ["Mountain"] = "Sulfurous Springs", ["Forest"] = "Brushland",
    };

    private static List<string> WithoutAlternative(Printed printed, List<string> lands) =>
        (Repo.GetByName(printed.Name)?.OracleText ?? "").Contains("rather than pay this spell's mana cost", StringComparison.Ordinal)
            ? lands.Select(l => NotTheBasic.GetValueOrDefault(l, l)).ToList()
            : lands;

    private static List<string> OneShort(Printed printed)
    {
        var lands = PayingLands(printed);
        var generic = lands.LastIndexOf("Wastes");
        lands.RemoveAt(generic >= 0 ? generic : lands.Count - 1);
        return lands;
    }

    /// <summary>The same number of lands with one coloured pip paid by a
    /// Wastes; null for a cost with no coloured pip.</summary>
    private static List<string>? WrongColour(Printed printed)
    {
        var lands = PayingLands(printed);
        var coloured = lands.FindIndex(l => l != "Wastes");
        if (coloured < 0) return null;
        lands[coloured] = "Wastes";
        return lands;
    }

    // ── printed vs observed ─────────────────────────────────────────────

    private static void Matches(CardSnapshotDto snap, Printed printed, int? stackX, string where, int counters = 0,
        (int Power, int Toughness)? setBase = null)
    {
        var because = $"{printed.Name} {where} shows its printed characteristics (CR 109.3)";
        snap.Name.Should().Be(printed.Name, because);
        Normalise(snap.ManaCost).Should().Be(Normalise(printed.ManaCost), because);
        snap.ManaValue.Should().Be(printed.ManaValue + (stackX ?? 0) * printed.XSymbols,
            $"{because}; on the stack X counts as its value (CR 202.3e)");
        (snap.Colors ?? Array.Empty<string>()).Should().BeEquivalentTo(printed.Colors, because);
        (snap.Supertypes ?? Array.Empty<string>()).Should().BeEquivalentTo(printed.Supertypes, because);
        // CR 113.6 / 604.3 — "as long as ~ isn't on the battlefield, it's a P/T S creature
        // in addition to its other types" (Grist, #4171): outside the battlefield only.
        var off = printed.OffBattlefield is { } ob && !where.StartsWith("on the battlefield", StringComparison.Ordinal) ? ob : null;
        snap.Types.Should().BeEquivalentTo(printed.Types.Concat(off is null ? [] : ["Creature"]).Distinct(), because);
        (snap.Subtypes ?? Array.Empty<string>()).Should().BeEquivalentTo(printed.Subtypes.Concat(off?.Subtypes ?? []).Distinct(), because);
        if (off is not null)
        {
            snap.Power.Should().Be(off.Power, because);
            snap.Toughness.Should().Be(off.Toughness, because);
        }
        else if (where != "on the stack" || !printed.Types.Contains("Creature"))
        {
            snap.Power.Should().Be((setBase?.Power ?? printed.Power) + counters, $"{because}, with its +1/+1 counters (CR 122.1a)");
            snap.Toughness.Should().Be((setBase?.Toughness ?? printed.Toughness) + counters, $"{because}, with its +1/+1 counters (CR 122.1a)");
        }
        snap.Loyalty.Should().Be(printed.Loyalty, because);
    }

    private static string Normalise(string? cost) => (cost ?? "").Replace(" ", "");

    /// <summary>A card's printed characteristics, from the card data.</summary>
    private sealed record Printed(
        string Name, string ManaCost, int ManaValue, IReadOnlyList<string> Pips, int XSymbols,
        IReadOnlyList<string> Colors, IReadOnlyList<string> Supertypes, IReadOnlyList<string> Types,
        IReadOnlyList<string> Subtypes, int? Power, int? Toughness, int? Loyalty)
    {
        /// <summary>A split card's halves (CR 709.1); null for any other card.</summary>
        public IReadOnlyList<Printed>? Faces { get; init; }
        public bool IsFlip { get; init; }

        /// <summary>The creature body its own Oracle text gives it outside the battlefield; null for most cards.</summary>
        public OffBattlefieldBody? OffBattlefield { get; init; }

        private static readonly System.Text.RegularExpressions.Regex OffBattlefieldLine = new(
            @"[Aa]s long as [^,]+ isn't on the battlefield, it's an? (\d+)/(\d+) ([\w ]+) creature in addition to its other types",
            System.Text.RegularExpressions.RegexOptions.Compiled);

        private static readonly HashSet<string> SupertypeWords = new(StringComparer.Ordinal) { "Legendary", "Basic", "Snow", "World", "Ongoing" };
        private static readonly Dictionary<string, string> ColourName = new()
        {
            ["W"] = "White", ["U"] = "Blue", ["B"] = "Black", ["R"] = "Red", ["G"] = "Green",
        };

        public bool IsPermanent => !Types.Contains("Instant") && !Types.Contains("Sorcery");

        public static Printed Of(CardEntity e)
        {
            // CR 710.2. Only the top half is a spell and enters with the unflipped characteristics.
            if (e.Layout == "flip" && e.Faces is [var top, _])
                return Face(top.Name, top.ManaCost ?? "", top.TypeLine ?? "", new CardEntity
                {
                    Cmc = e.Cmc,
                    Colors = top.Colors is { } colors ? JsonSerializer.Serialize(colors) : e.Colors,
                    OracleText = top.OracleText,
                    Power = top.Power,
                    Toughness = top.Toughness,
                    Loyalty = top.Loyalty,
                }) with { IsFlip = true };

            if (!e.Name.Contains(" // ", StringComparison.Ordinal))
                return Face(e.Name, e.ManaCost ?? "", e.TypeLine, e);

            var names = e.Name.Split(" // ");
            var costs = (e.ManaCost ?? "").Split(" // ");
            var typeLines = e.TypeLine.Split(" // ");
            var faces = names.Select((n, i) =>
            {
                var face = Face(n, costs[i], typeLines[i], e);
                // A half's colours and mana value are its own cost's (CR 105.2, 202.3, 709.3b).
                var colours = face.Pips.SelectMany(pip => pip.Split('/')).Where(ColourName.ContainsKey)
                    .Distinct().Select(c => ColourName[c]).ToList();
                return face with { Colors = colours, ManaValue = face.Pips.Sum(PipValue) };
            }).ToList();
            // In every zone but the stack, both halves combined (CR 709.4).
            return Face(e.Name, e.ManaCost ?? "", typeLines[0], e) with
            {
                Types = faces.SelectMany(f => f.Types).Distinct().ToList(),
                Subtypes = faces.SelectMany(f => f.Subtypes).Distinct().ToList(),
                Faces = faces,
            };
        }

        private static int PipValue(string pip) =>
            int.TryParse(pip, out var n) ? n : pip == "X" ? 0 : 1;

        private static Printed Face(string name, string manaCost, string typeLine, CardEntity e)
        {
            var halves = typeLine.Split('—', 2, StringSplitOptions.TrimEntries);
            var words = halves[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var subtypes = halves.Length > 1 ? halves[1].Split(' ', StringSplitOptions.RemoveEmptyEntries) : Array.Empty<string>();
            var pips = System.Text.RegularExpressions.Regex.Matches(manaCost, @"\{([^}]+)\}").Select(m => m.Groups[1].Value).ToList();
            var colours = JsonSerializer.Deserialize<string[]>(e.Colors) ?? Array.Empty<string>();
            var offBody = e.OracleText is null ? null : OffBattlefieldLine.Match(e.OracleText);
            return new Printed(
                name, manaCost, e.Cmc ?? 0, pips, pips.Count(p => p == "X"),
                colours.Select(c => ColourName[c]).ToList(),
                words.Where(SupertypeWords.Contains).ToList(),
                words.Where(w => !SupertypeWords.Contains(w)).ToList(),
                subtypes,
                int.TryParse(e.Power, out var p) ? p : null,
                int.TryParse(e.Toughness, out var tough) ? tough : null,
                e.Loyalty)
            {
                OffBattlefield = offBody is { Success: true }
                    ? new OffBattlefieldBody(int.Parse(offBody.Groups[1].Value), int.Parse(offBody.Groups[2].Value), offBody.Groups[3].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    : null,
            };
        }
    }

    private sealed record OffBattlefieldBody(int Power, int Toughness, IReadOnlyList<string> Subtypes);
}
