using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Parsing;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Events;
using Majik.Core.Keywords;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using Xunit.Abstractions;
using Records = Majik.Core.Api.Tests.DeckValidation.DeckValidation;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// #4863 — the keyword abilities a card is activated with from its owner's
/// hand or graveyard (<see cref="ZoneKeywords"/>: cycling, typecycling,
/// transmute, reinforce, unearth, scavenge, embalm, eternalize), over the
/// whole card pool.
/// <list type="bullet">
/// <item>The guard: every card that prints one is built with the ability in
/// its zone, and is offered it there and nowhere else, in the list the
/// prompt, the bot and the command check read. A card whose keyword is not
/// built is on <see cref="NotBuilt"/> with its item, and is refused.</item>
/// <item>The family proof: every such line of a card no other rule refuses
/// is played in a real game with exactly its printed cost and must do what
/// the keyword says with the printed parameters. That is what lets the
/// card's done record cite the family for the line
/// (<c>family:unearth({B})</c>); what the keyword does in every other
/// situation is <see cref="ZoneKeywordsInAGameTests"/>.</item>
/// </list>
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class ZoneKeywordLinesInAGameTests(ITestOutputHelper output)
{
    /// <summary>Cards that print one of the keywords with a cost that is not
    /// built, sorted by name, each value starting with its open item. They
    /// are refused. Shrink-only.</summary>
    public static readonly IReadOnlyDictionary<string, string> NotBuilt = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Edge of Autumn"] = "#4986 Cycling—Sacrifice a land.",
        ["Salvation Colossus"] = "#4986 Unearth—Pay eight {E}.",
    };

    /// <summary>Cards whose line is built and offered but that the family
    /// proof cannot play as it stands, sorted by name, each value starting
    /// with its open item. They are not claimed.</summary>
    public static readonly IReadOnlyDictionary<string, string> NotYet = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Vizier of Many Faces"] = "#4997 the embalmed token enters as a copy by the card's own text",
    };

    /// <summary>A printed line made only of these keywords.</summary>
    public sealed record ZoneLine(string Card, int Line, IReadOnlyList<PrintedKeyword> Keywords)
    {
        /// <summary>The line as a done record cites it; no commas.</summary>
        public string Citation => CardRecords.FamilyProofPrefix + string.Join("+", Keywords.Select(Cite));

        private static string Cite(PrintedKeyword keyword)
        {
            var family = ZoneKeywords.Family(keyword.Name)!;
            var parameter = (keyword.Parameter ?? "").TrimStart('—').Replace(", ", ";", StringComparison.Ordinal)
                .Replace("—", ";", StringComparison.Ordinal);
            return family.Name == ZoneKeywords.Typecycling
                ? $"typecycling({keyword.Name};{parameter})"
                : $"{family.Name.ToLowerInvariant()}({parameter})";
        }
    }

    private static IReadOnlyList<CardEntity> Pool() =>
        EmbeddedCardRepository.Shared.Search(q: null, implementedOnly: false, limit: int.MaxValue);

    private static IReadOnlyList<PrintedKeyword> ZoneKeywordsOf(CardEntity row) =>
        KeywordBinder.PrintedKeywords(row).Where(k => ZoneKeywords.Family(k.Name) is not null).ToList();

    private static IEnumerable<ZoneLine> LinesOf(CardEntity row) => row.Faces.Count == 0 && ZoneKeywordsOf(row).Count > 0 && ZoneKeywords.UnbuiltLine(row.OracleText) is null
        // An Aura is refused, its abilities in hand too, until its record is whole (#4895).
        && (!row.TypeLine.Contains("Aura", StringComparison.Ordinal) || UnimplementedCards.ProvedAuras.Contains(row.Name))
        ? Records.Lines(row).Where(l => l.Line > 0)
            .Select(l => (l.Line, Keywords: PrintedKeywordLines.Parse(l.Text)))
            .Where(l => l.Keywords.Count > 0 && l.Keywords.All(k => ZoneKeywords.Family(k.Name) is not null && ZoneKeywords.Reads(k)))
            .Select(l => new ZoneLine(row.Name, l.Line, l.Keywords))
        : [];

    /// <summary>The numbers of the lines of a card that this family reads (#5374).</summary>
    public static IEnumerable<int> LinesRead(CardEntity row) => LinesOf(row).Select(l => l.Line);

    private static readonly Lazy<IReadOnlyList<ZoneLine>> Found = new(() => Pool()
        // A card another rule refuses cannot be played: it joins when it is implemented.
        .Where(row => CardImplementation.IsImplementedInFull(row.Name, out _))
        .SelectMany(LinesOf)
        .OrderBy(l => l.Card, StringComparer.Ordinal).ThenBy(l => l.Line)
        .ToList());

    // "Cycling [cost]" on a card with a definition is the cycling family's
    // (CyclingLinesInAGameTests): one line has one proof.
    private static readonly Lazy<IReadOnlyList<ZoneLine>> Own = new(() =>
    {
        var cycling = CyclingLinesInAGameTests.Family.All.Select(l => (l.Card, l.Line)).ToHashSet();
        return Found.Value.Where(l => !cycling.Contains((l.Card, l.Line))).ToList();
    });

    /// <summary>The lines this proof plays: every line made only of these
    /// keywords, of the cards no other rule refuses, but the ones the cycling
    /// family plays.</summary>
    public static IReadOnlyList<ZoneLine> All => Own.Value;

    /// <summary>The lines this proof claims, as a done record cites them.</summary>
    public static IEnumerable<((string Card, int Line), string Citation)> Claims() =>
        All.Where(l => !NotYet.ContainsKey(l.Card)).Select(l => ((l.Card, l.Line), l.Citation));

    public static TheoryData<string> Cards()
    {
        var data = new TheoryData<string>();
        foreach (var card in All.Select(l => l.Card).Distinct().Where(c => !NotYet.ContainsKey(c))) data.Add(card);
        return data;
    }

    // ── the guard ───────────────────────────────────────────────────────────

    /// <summary>
    /// Guard (#4863, CR 113.6, 602.2): with every card of the pool that
    /// prints one of the keywords in its owner's hand and in the graveyard,
    /// mana for all of it, a creature to target and cards to discard, each
    /// keyword's ability is on the card, works from its zone at its timing,
    /// and is offered from that zone and from no other. A keyword that is
    /// printed and not offered fails here.
    /// </summary>
    [Fact]
    public void EveryPrintedHandOrGraveyardKeyword_IsBuilt_AndOfferedFromItsZoneOnly()
    {
        using var game = new TestGame();
        var alice = game.Alice;
        game.Place(alice, "Grizzly Bears");
        var failures = new List<string>();
        var unbuilt = new List<string>();
        var expected = new List<(ICard Card, ActivatedAbility Ability, bool Offered, string What)>();
        var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);

        foreach (var row in Pool().Where(r => r.Faces.Count == 0).OrderBy(r => r.Name, StringComparer.Ordinal))
        {
            if (ZoneKeywords.UnbuiltLine(row.OracleText) is not null)
            {
                unbuilt.Add(row.Name);
                continue;
            }
            var printed = ZoneKeywordsOf(row);
            if (printed.Count == 0) continue;

            var inHand = game.Place(alice, row.Name, ZoneType.Hand);
            var inGraveyard = game.Place(alice, row.Name, ZoneType.Graveyard);
            var playable = CardImplementation.IsPlayable(inHand, out _);
            var built = ZoneKeywords.AbilitiesOf(inHand).Count();
            if (built != printed.Count) failures.Add($"{row.Name}: prints {printed.Count} such keyword(s) and has {built} such abilities");
            foreach (var keyword in printed)
            {
                var family = ZoneKeywords.Family(keyword.Name)!;
                counts[family.Name] = counts.GetValueOrDefault(family.Name) + 1;
                foreach (var card in new[] { inHand, inGraveyard })
                {
                    var what = $"{row.Name}: {keyword.Printed} in the {card.Zone.ToString().ToLowerInvariant()}";
                    if (ZoneKeywords.AbilityOf(card, keyword.Name) is not { } ability)
                    {
                        failures.Add($"{what}: the card has no such ability");
                        continue;
                    }
                    if (ActivationZone.Of(ability) != family.Zone) failures.Add($"{what}: works from the {ActivationZone.Of(ability)}");
                    if (ability.IsSorcerySpeed != family.SorcerySpeed) failures.Add($"{what}: sorcery speed is {ability.IsSorcerySpeed}");
                    expected.Add((card, ability, playable && card.Zone == family.Zone, what));
                }
            }
        }
        foreach (var colour in new[] { "W", "U", "B", "R", "G", "C" }) game.AddMana(alice, string.Concat(Enumerable.Repeat(colour, 12)));
        game.SetTurn(alice);

        var ctx = game.Context(alice);
        var offered = PriorityLegalActions.Build(ctx).ActivatableAbilities.Select(a => (a.PermanentInstanceId, a.AbilityId)).ToHashSet();
        var bots = OfferedPriorityActions.For(ctx).OfType<PriorityAction.ActivateAbility>().Select(a => a.Ability.Id).ToHashSet();
        foreach (var (card, ability, shouldBe, what) in expected)
        {
            var isOffered = offered.Contains((card.InstanceId, ability.Id));
            if (isOffered != shouldBe) failures.Add($"{what}: offered is {isOffered}, expected {shouldBe}");
            if (bots.Contains(ability.Id) != isOffered) failures.Add($"{what}: the bot's list disagrees with the offered list");
        }

        foreach (var (family, count) in counts) output.WriteLine($"{family}: {count} printed");
        output.WriteLine($"offered from their zone: {expected.Count(e => e.Offered)}; not offered there, the card being refused by another rule: {expected.Count(e => !e.Offered) - expected.Count(e => e.Offered)}");
        foreach (var failure in failures.Take(60)) output.WriteLine(failure);
        failures.Should().BeEmpty("a printed hand or graveyard keyword ability is built, and offered from its zone only");
        counts.Keys.Should().BeEquivalentTo(ZoneKeywords.All.Select(k => k.Name), "the pool prints every keyword built here");
        expected.Count(e => e.Offered).Should().BeGreaterThan(300);

        unbuilt.Should().BeEquivalentTo(NotBuilt.Keys, "a card whose keyword is not built is listed with its item, and leaves when it is built");
        foreach (var name in unbuilt)
        {
            CardImplementation.IsImplementedInFull(name, out _).Should().BeFalse($"{name} is refused while its keyword is not built");
            NotBuilt[name].Should().StartWith($"#{UnimplementedCards.ZoneKeywordCostNotBuilt} ");
        }
    }

    [Fact]
    public void TheListsAreSorted_AndNameCardsTheProofWouldPlay()
    {
        NotBuilt.Keys.Should().BeInAscendingOrder(StringComparer.Ordinal);
        NotYet.Keys.Should().BeInAscendingOrder(StringComparer.Ordinal);
        NotYet.Values.Should().OnlyContain(v => Regex.IsMatch(v, @"^#\d+ "), "each entry starts with its open item");
        NotYet.Keys.Except(All.Select(l => l.Card)).Should().BeEmpty("an entry names a card the proof would play");
        Claims().Select(c => c.Citation).Should().OnlyContain(c => !c.Contains(','), "a citation has no comma: the record separates proofs with one");
    }

    // ── the family proof ────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(Cards))]
    public async Task EveryZoneKeywordLine_DoesWhatItsKeywordSays_ForItsPrintedCost(string name)
    {
        var row = EmbeddedCardRepository.Shared.GetByName(name)!;
        foreach (var keyword in All.Where(l => l.Card == name).SelectMany(l => l.Keywords))
            await Play(row, keyword);
    }

    private static readonly string[] Decoys = ["Grizzly Bears", "Darksteel Citadel", "Forest", "Ornithopter", "Island"];

    private static async Task Play(CardEntity row, PrintedKeyword keyword)
    {
        var family = ZoneKeywords.Family(keyword.Name)!;
        var cost = PrintedCost.Of(keyword);
        var because = $"{row.Name}: {keyword.Printed}";

        // What a search finds, under cards it must not find.
        string? sought = null;
        var deck = new List<string> { "Wastes", "Wastes", "Wastes" };
        if (family.Name == ZoneKeywords.Typecycling)
        {
            var words = keyword.Name[..^"cycling".Length].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            sought = CardOfType(words, row.Name);
            deck = [.. Decoys.Where(d => !IsOfType(EmbeddedCardRepository.Shared.GetByName(d)!, words)), sought, "Wastes"];
        }
        else if (family.Name == ZoneKeywords.Transmute)
        {
            var manaValue = row.Cmc ?? 0;
            sought = VanillaWithManaValue(manaValue, row.Name);
            deck = [VanillaWithManaValue(manaValue + 1, row.Name), "Wastes", sought, VanillaWithManaValue(manaValue + 2, row.Name)];
            if (manaValue == 0) deck.Remove("Wastes");
        }

        using var game = new TestGame(alice: new(Deck: [.. deck]), bob: new(Deck: ["Wastes", "Wastes"]));
        var (alice, bob) = (game.Alice, game.Bob);
        var bears = (Creature)game.Place(alice, "Grizzly Bears");
        var card = game.Place(alice, row.Name, family.Zone);
        var ability = ZoneKeywords.AbilityOf(card, keyword.Name);
        ability.Should().NotBeNull(because);
        ActivationZone.Of(ability!).Should().Be(family.Zone, because);
        ability!.IsSorcerySpeed.Should().Be(family.SorcerySpeed, because);
        ability.Costs.OfType<Majik.Core.Costs.ManaCostCost>().SelectMany(c => Symbols(c.Cost.ToBraceString()))
            .Should().BeEquivalentTo(Symbols(cost.Mana), $"the ability costs what is printed: {because}");
        // The card's other text may act when the keyword is used (a trigger
        // on entering, on cycling): what it does is that line's proof.
        var bare = Records.Lines(row).Where(l => l.Line > 0).All(l => Found.Value.Any(z => z.Card == row.Name && z.Line == l.Line));

        var targets = ability.TargetRequests.Count > 0 ? new object[] { bears } : [];
        const int x = 2;
        ICard? fodder = null;
        if (cost.DiscardsACard) fodder = game.Place(alice, "Wastes", ZoneType.Hand);
        var top = alice.Zones.Library.GetCards().First();
        var life = alice.LifeTotal;
        var cycled = game.Record<CardCycledEvent>();
        var revealed = game.Record<CardRevealedEvent>();

        // One mana short: not offered, and an activation is refused.
        var pool = cost.Pool(x);
        if (pool.Count > 0)
        {
            foreach (var symbol in pool.Skip(1)) game.AddMana(alice, symbol);
            PriorityLegalActions.Build(game.Context(alice)).ActivatableAbilities
                .Should().NotContain(a => a.AbilityId == ability.Id, $"one mana short: {because}");
            game.AddMana(alice, pool[0]);
        }
        PriorityLegalActions.Build(game.Context(alice)).ActivatableAbilities
            .Should().Contain(a => a.PermanentInstanceId == card.InstanceId && a.AbilityId == ability.Id, $"with its cost in the pool: {because}");

        if (cost.HasX) game.Script(alice).QueueX(x);
        if (fodder is not null) game.Script(alice).QueueFromHand(fodder);
        (await game.ActivateAsync(alice, ability, targets)).Should().BeTrue(because);

        // The costs are paid on activation (CR 602.2b).
        alice.ManaPool.Total.Should().Be(0, $"the printed cost is all of the pool: {because}");
        alice.LifeTotal.Should().Be(life - cost.Life, because);
        if (fodder is not null) fodder.Zone.Should().Be(ZoneType.Graveyard, because);
        game.Services.Stack.Count.Should().Be(1, because);
        var paidWith = family.Name switch
        {
            ZoneKeywords.Unearth => ZoneType.Graveyard,
            ZoneKeywords.Embalm or ZoneKeywords.Eternalize or ZoneKeywords.Scavenge => ZoneType.Exile,
            // Discarded; a card with madness is exiled instead (CR 702.35a).
            _ => KeywordBinder.PrintedKeywords(row).Any(k => k.Name == "Madness") ? ZoneType.Exile : ZoneType.Graveyard,
        };
        card.Zone.Should().Be(paidWith, because);
        cycled.Should().HaveCount(family.Name is ZoneKeywords.Cycling or ZoneKeywords.Typecycling ? 1 : 0, because);

        if (!bare)
        {
            // Answers for the card's other text, should it ask: no to a "you
            // may", the creature for a target.
            game.Script(alice).QueueYesNo(false);
            game.Script(alice).QueueTargets([bears]);
        }
        await game.ResolveAsync();
        game.Services.Stack.Count.Should().Be(0, because);

        var hand = alice.Zones.Hand.GetCards().ToList();
        var tokens = alice.Zones.Battlefield.GetCards().OfType<Permanent>().Where(p => p.IsToken).ToList();
        var counters = bears.Counters.Count(CounterType.PlusOnePlusOne);
        switch (family.Name)
        {
            case ZoneKeywords.Cycling:
                hand.Should().ContainSingle(because).Which.Should().BeSameAs(top, "cycling draws a card");
                break;
            case ZoneKeywords.Typecycling:
            case ZoneKeywords.Transmute:
                hand.Should().ContainSingle(because).Which.Name.Should().Be(sought, because);
                revealed.Should().ContainSingle(because).Which.Card.Name.Should().Be(sought);
                alice.Zones.Library.GetCards().Should().HaveCount(deck.Count - 1, because);
                break;
            case ZoneKeywords.Reinforce:
                counters.Should().Be(keyword.Arg ?? x, because);
                break;
            case ZoneKeywords.Scavenge:
                counters.Should().Be(int.Parse(row.Power!), $"the counters equal its printed power: {because}");
                break;
            case ZoneKeywords.Unearth:
                card.Zone.Should().Be(ZoneType.Battlefield, because);
                if (card is Creature unearthed)
                    Majik.Core.Combat.CombatAbilities.HasHaste(unearthed).Should().BeTrue(because);
                await game.BeginStepAsync(StepStateType.End);
                card.Zone.Should().Be(ZoneType.Exile, $"exiled at the beginning of the next end step: {because}");
                break;
            case ZoneKeywords.Embalm:
            case ZoneKeywords.Eternalize:
                var eternalized = family.Name == ZoneKeywords.Eternalize;
                var token = tokens.Should().ContainSingle(because).Which;
                token.Name.Should().Be(row.Name);
                CardColors.GetColors(token).Should().Equal(eternalized ? ManaColor.Black : ManaColor.White);
                token.ManaCost.Should().BeEmpty(because);
                CurrentTypes.HasSubtype(token, CardSubtype.Zombie).Should().BeTrue(because);
                CurrentTypes.Subtypes(token).Should().Contain(CurrentTypes.Subtypes(card), because);
                if (eternalized) (token.GetEffectivePower(), token.GetEffectiveToughness()).Should().Be((4, 4), because);
                else if (int.TryParse(row.Power, out var power) && int.TryParse(row.Toughness, out var toughness))
                    (token.GetEffectivePower(), token.GetEffectiveToughness()).Should().Be((power, toughness), because);
                card.Zone.Should().Be(ZoneType.Exile, because);
                break;
        }

        // Nothing the keyword does not say.
        if (!bare) return;
        if (family.Name is not (ZoneKeywords.Reinforce or ZoneKeywords.Scavenge)) counters.Should().Be(0, because);
        if (family.Name is not (ZoneKeywords.Embalm or ZoneKeywords.Eternalize)) tokens.Should().BeEmpty(because);
        if (family.Name is not (ZoneKeywords.Cycling or ZoneKeywords.Typecycling or ZoneKeywords.Transmute)) hand.Should().BeEmpty(because);
        bob.LifeTotal.Should().Be(20, because);
        bob.Zones.Battlefield.GetCards().Should().BeEmpty(because);
    }

    /// <summary>A printed keyword cost: its mana, the life it pays and whether it discards a card.</summary>
    private sealed record PrintedCost(string? Mana, int Life, bool DiscardsACard)
    {
        public bool HasX => Mana?.Contains("{X}", StringComparison.Ordinal) == true;

        public static PrintedCost Of(PrintedKeyword keyword)
        {
            var text = keyword.Parameter ?? "";
            // "Reinforce 1—{1}{W}": the cost follows the number.
            if (ZoneKeywords.Family(keyword.Name)!.Name == ZoneKeywords.Reinforce) text = text[(text.IndexOf('—') + 1)..];
            string? mana = null;
            var life = 0;
            var discards = false;
            foreach (var part in text.TrimStart('—').Split(", "))
            {
                if (part.StartsWith('{')) mana = part;
                else if (Regex.Match(part, @"^Pay (\d+) life$") is { Success: true } m) life = int.Parse(m.Groups[1].Value);
                else if (part == "Discard a card") discards = true;
                else throw new InvalidOperationException($"a cost the proof does not pay: {keyword.Printed}");
            }
            return new PrintedCost(mana, life, discards);
        }

        /// <summary>The mana that pays the cost exactly, one string for
        /// <c>AddMana</c> per mana; the last coloured one first.</summary>
        public IReadOnlyList<string> Pool(int x)
        {
            var pool = new List<string>();
            foreach (Match symbol in Regex.Matches(Mana ?? "", @"\{([^}]+)\}"))
            {
                var s = symbol.Groups[1].Value;
                if (s == "X") pool.AddRange(Enumerable.Repeat("1", x));
                else if (int.TryParse(s, out var generic)) pool.AddRange(Enumerable.Repeat("1", generic));
                else if (s.Length == 1) pool.Add(s);
                // A hybrid symbol is paid with its first colour (CR 107.4e).
                else pool.Add(s.Split('/').First(part => part.Length == 1 && "WUBRGC".Contains(part[0])));
            }
            pool.Reverse();
            return pool;
        }
    }

    private static IEnumerable<string> Symbols(string? mana) =>
        Regex.Matches(mana ?? "", @"\{[^}]+\}").Select(m => m.Value);

    private static bool IsOfType(CardEntity card, IReadOnlyList<string> words) =>
        words.All(w => Regex.IsMatch(card.TypeLine, $@"\b{Regex.Escape(w)}\b", RegexOptions.IgnoreCase));

    private static readonly Dictionary<string, string> Preferred = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Plains"] = "Plains", ["Island"] = "Island", ["Swamp"] = "Swamp", ["Mountain"] = "Mountain", ["Forest"] = "Forest",
        ["Basic land"] = "Swamp", ["Land"] = "Swamp", ["Artifact land"] = "Darksteel Citadel",
    };

    private static string CardOfType(IReadOnlyList<string> words, string notThis) =>
        Preferred.TryGetValue(string.Join(' ', words), out var known)
            ? known
            : Pool().Where(c => c.Faces.Count == 0 && c.Name != notThis && IsOfType(c, words) && !NewCards.AwaitsDefinition(c.Name))
                .OrderBy(c => c.OracleText?.Length ?? 0).ThenBy(c => c.Name, StringComparer.Ordinal).First().Name;

    private static string VanillaWithManaValue(int manaValue, string notThis) =>
        Pool().Where(c => c.Faces.Count == 0 && c.Name != notThis && (c.Cmc ?? 0) == manaValue
                && !c.TypeLine.Contains("Land", StringComparison.Ordinal))
            .OrderBy(c => c.OracleText?.Length ?? 0).ThenBy(c => c.Name, StringComparer.Ordinal).First().Name;
}
