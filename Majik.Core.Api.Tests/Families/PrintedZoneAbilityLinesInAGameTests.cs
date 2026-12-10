using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Combat;
using Majik.Core.Counters;
using Majik.Core.Events;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.Tokens;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using Records = Majik.Core.Api.Tests.DeckValidation.DeckValidation;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// #5068 — the activated abilities a card prints with an effect of its own for
/// its owner's hand or graveyard (<see cref="PrintedZoneAbilities"/>): channel,
/// bloodrush, renew, forecast (CR 702.57), "Discard this card: …", "Exile this
/// card from your graveyard: …" and "…: Return this card from your graveyard …".
/// <para>The reader below takes a printed line on its own, not through the
/// engine's reading: what each part of the cost needs, what each "activate
/// only" clause needs and what the effect must do. Every card all of whose
/// lines are covered (this family's, a combat keyword, "enters tapped") is played in a real game: not offered one mana short, outside its
/// timing or with its condition unmet; then activated for exactly its printed
/// cost, and the effect is what is printed.</para>
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class PrintedZoneAbilityLinesInAGameTests
{
    /// <summary>Cards the reader takes whose game does not hold yet, sorted by
    /// name, each value starting with its open item. They are not claimed.</summary>
    public static readonly IReadOnlyDictionary<string, string> NotYet = new Dictionary<string, string>(StringComparer.Ordinal)
    {
    };

    private const string FamilyName = "zone-ability";

    /// <summary>Lines beside the family's own that a test of the card proves
    /// (<see cref="LinesBesidePrintedZoneAbilitiesInAGameTests"/>).</summary>
    private static readonly IReadOnlySet<(string Card, int Line)> ProvedBeside =
        new HashSet<(string, int)> { ("Spirit en-Dal", 1) };

    private static readonly Regex Reminder = new(@"\s*\([^()]*\)", RegexOptions.CultureInvariant);

    /// <summary>One printed line of a card the proof plays.</summary>
    public sealed record Line(string Card, int Number, string Text, Reading Ability)
    {
        /// <summary>The line as a done record cites it; no commas.</summary>
        public string Citation => $"{CardRecords.FamilyProofPrefix}{FamilyName}({Ability.Zone.ToString().ToLowerInvariant()};{Ability.Cost.Replace(", ", ";", StringComparison.Ordinal)})";
    }

    /// <summary>The numbers of the lines of a card that this family reads (#5374).</summary>
    public static IEnumerable<int> LinesRead(CardEntity row) =>
        row.Faces.Count == 0 && PrintedZoneAbilities.LinesOf(row.OracleText).Count > 0 && !row.TypeLine.Contains("Aura", StringComparison.Ordinal)
            ? Covered(row).Select(l => l.Number) : [];

    private static readonly Lazy<IReadOnlyList<Line>> Found = new(() => EmbeddedCardRepository.Shared
        .Search(q: null, implementedOnly: false, limit: int.MaxValue)
        .Where(row => row.Faces.Count == 0 && PrintedZoneAbilities.LinesOf(row.OracleText).Count > 0)
        // A card another rule refuses cannot be played; an Aura waits for its own proof (#4895).
        .Where(row => CardImplementation.IsImplementedInFull(row.Name, out _) && !row.TypeLine.Contains("Aura", StringComparison.Ordinal))
        .SelectMany(Covered)
        .OrderBy(l => l.Card, StringComparer.Ordinal).ThenBy(l => l.Number)
        .ToList());

    // The card's lines when every one of them is covered, else none.
    private static IReadOnlyList<Line> Covered(CardEntity row)
    {
        var lines = new List<Line>();
        foreach (var (number, text) in Records.Lines(row).Where(l => l.Line > 0).Select(l => (l.Line, l.Text)))
        {
            var bare = Reminder.Replace(text, "").Trim();
            if (Reading.Of(bare) is { } ability) lines.Add(new Line(row.Name, number, bare, ability));
            else if (CombatKeywordLinesInAGameTests.Family.Read(row, text) is null && !EntersTappedLinesInAGameTests.Reads(text)
                && !ProvedBeside.Contains((row.Name, number))) return [];
        }
        return lines;
    }

    /// <summary>Every card the proof plays.</summary>
    public static IReadOnlyList<string> PlayedCards =>
        Found.Value.Select(l => l.Card).Distinct().Where(c => !NotYet.ContainsKey(c)).ToList();

    /// <summary>The lines this proof claims, as a done record cites them.</summary>
    public static IEnumerable<((string Card, int Line), string Citation)> Claims() =>
        Found.Value.Where(l => !NotYet.ContainsKey(l.Card)).Select(l => ((l.Card, l.Number), l.Citation));

    public static TheoryData<string> Cards()
    {
        var data = new TheoryData<string>();
        foreach (var card in PlayedCards) data.Add(card);
        return data;
    }

    [Fact]
    public void TheListsAreSorted_AndTheProofPlaysCards()
    {
        NotYet.Keys.Should().BeInAscendingOrder(StringComparer.Ordinal);
        NotYet.Values.Should().OnlyContain(v => Regex.IsMatch(v, @"^#\d+ "), "each entry starts with its open item");
        NotYet.Keys.Except(Found.Value.Select(l => l.Card)).Should().BeEmpty("an entry names a card the proof would play");
        Claims().Select(c => c.Citation).Should().OnlyContain(c => !c.Contains(','), "a citation has no comma: the record separates proofs with one");
        PlayedCards.Should().HaveCountGreaterThan(40);
    }

    [Theory]
    [MemberData(nameof(Cards))]
    public async Task EveryPrintedZoneAbility_WorksForItsPrintedCost_AndDoesWhatItSays(string name)
    {
        var row = EmbeddedCardRepository.Shared.GetByName(name)!;
        foreach (var line in Found.Value.Where(l => l.Card == name))
            await Play(row, line.Ability, $"{name}: {line.Text}");
    }

    private static async Task Play(CardEntity row, Reading reading, string because)
    {
        // Each "activate only" clause, unmet in a game that has everything else.
        foreach (var clause in reading.Riders.Where(c => c != "once each turn"))
        {
            var (unready, held, _) = await Table(row, reading, unmet: clause);
            using var disposedUnready = unready;
            Offered(unready, held).Should().BeFalse($"activate only {clause}: {because}");
        }
        // One mana short.
        if (reading.Pool().Count > 0)
        {
            var (poor, held, _) = await Table(row, reading, manaShort: true);
            using var disposedPoor = poor;
            Offered(poor, held).Should().BeFalse($"one mana short: {because}");
        }

        // CR 508.1 — with no creature attacking, "target attacking creature"
        // has no target.
        if (reading.Effect.StartsWith("Target attacking creature", StringComparison.Ordinal))
        {
            var (idle, held, _) = await Table(row, reading);
            using var disposedIdle = idle;
            LiveAttack.End(idle.Game.Alice);
            Offered(idle, held).Should().BeFalse($"nothing attacks: {because}");
        }
        // CR 702.57b — only the owner's upkeep.
        if (reading.Forecast)
        {
            var (theirs, held, _) = await Table(row, reading);
            using var disposedTheirs = theirs;
            theirs.Game.SetTurn(theirs.Game.Bob, StepStateType.Upkeep);
            Offered(theirs, held).Should().BeFalse($"an opponent's upkeep: {because}");
        }

        var (table, subject, outcome) = await Table(row, reading);
        using var disposed = table;
        var revealed = table.Game.Record<CardRevealedEvent>();
        var (game, alice, bob) = (table.Game, table.Game.Alice, table.Game.Bob);
        Offered(table, subject).Should().BeTrue($"with its cost and conditions: {because}");
        var ability = table.Ability(subject);
        ability.IsSorcerySpeed.Should().Be(reading.Riders.Contains("as a sorcery"), because);

        var life = alice.LifeTotal;
        if (reading.HasX) game.Script(alice).QueueX(Reading.X);
        (await game.ActivateAsync(alice, ability, outcome.Targets)).Should().BeTrue(because);

        // CR 602.2b — the costs are paid on activation.
        alice.ManaPool.Total.Should().Be(0, $"the printed cost is all of the pool: {because}");
        alice.LifeTotal.Should().Be(life - reading.Life, because);
        subject.Zone.Should().Be(reading.PaysWithItself, because);
        // One more than the cost asks was there: exactly the printed number is paid.
        foreach (var (cards, zone, count) in table.CostCards)
        {
            cards.Should().HaveCount(count + 1, because);
            var paid = zone == ZoneType.Battlefield
                ? cards.Count(c => ((Permanent)c).IsTapped)
                : cards.Count(c => c is Permanent { IsToken: true } ? c.Zone != ZoneType.Battlefield : c.Zone == zone);
            paid.Should().Be(count, $"paid for the cost: {because}");
        }
        game.Services.Stack.Count.Should().Be(1, because);
        if (reading.Forecast)
            revealed.Should().ContainSingle(because).Which.Card.Should().BeSameAs(subject);

        var handBefore = alice.Zones.Hand.GetCards().ToList();
        await game.ResolveAsync();
        game.Services.Stack.Count.Should().Be(0, because);
        // CR 602.5b — once each turn, whatever mana is there; again next turn.
        if (reading.Riders.Contains("once each turn"))
        {
            foreach (var symbol in reading.Pool()) game.AddMana(alice, symbol);
            Offered(table, subject).Should().BeFalse($"once each turn: {because}");
            game.SetTurn(alice, StepStateType.Upkeep, turn: 3);
            Offered(table, subject).Should().BeTrue($"the next turn: {because}");
        }
        await outcome.Check(handBefore, because);
        bob.LifeTotal.Should().Be(table.BobLife, because);
    }

    private static bool Offered(Board board, Card card) =>
        PriorityLegalActions.Build(board.Game.Context(board.Game.Alice)).ActivatableAbilities
            .Any(a => a.PermanentInstanceId == card.InstanceId);

    /// <summary>A game set up for one activation.</summary>
    internal sealed class Board : IDisposable
    {
        public required TestGame Game { get; init; }

        /// <summary>For each part of the cost, the cards it can take (one more
        /// than it asks), where a paid one must be afterwards (the battlefield
        /// for what it taps) and how many it takes.</summary>
        public List<(IReadOnlyList<ICard> Cards, ZoneType Zone, int Count)> CostCards { get; } = [];

        public int BobLife { get; set; } = 20;

        public ActivatedAbility Ability(Card card) =>
            card.Abilities.OfType<ActivatedAbility>().Single(a => a.KeywordName is null && ActivationZone.IsOffBattlefield(a));

        public void Dispose() => Game.Dispose();
    }

    private static async Task<(Board Board, Card Card, Outcome Outcome)> Table(CardEntity row, Reading reading, string? unmet = null, bool manaShort = false)
    {
        string[] library = ["Grizzly Bears", "Wastes", "Swamp", "Wastes", "Wastes", "Wastes"];
        var game = new TestGame(alice: new(Deck: library), bob: new(Deck: ["Wastes", "Wastes", "Wastes", "Wastes"]));
        var board = new Board { Game = game };
        var (alice, bob) = (game.Alice, game.Bob);
        var card = game.Place(alice, row.Name, reading.Zone);
        foreach (var part in reading.CostParts) part.Arrange(board);
        game.SetTurn(alice);

        var outcome = Outcome.Of(reading.Effect, row, board, card)
            ?? throw new InvalidOperationException($"no check for the effect: {row.Name}");
        foreach (var clause in reading.Riders) await Meet(board, clause, met: clause != unmet);

        var pool = reading.Pool();
        foreach (var symbol in manaShort ? pool.Skip(1) : pool) game.AddMana(alice, symbol);
        return (board, card, outcome);
    }

    private static async Task Meet(Board board, string clause, bool met)
    {
        var game = board.Game;
        var (alice, bob) = (game.Alice, game.Bob);
        void Put(string name, int count, ZoneType zone = ZoneType.Battlefield)
        {
            for (var i = 0; i < count; i++) game.Place(alice, name, zone);
        }

        switch (clause)
        {
            case "as a sorcery":
                if (!met) game.SetTurn(alice, StepStateType.Upkeep);
                break;
            case "during your turn":
                if (!met) game.SetTurn(bob);
                break;
            case "during your upkeep":
                if (met) game.SetTurn(alice, StepStateType.Upkeep);
                break;
            case "once each turn":
                break;
            case "if an opponent lost life this turn":
            case "if an opponent was dealt damage this turn":
                if (!met) break;
                var shock = game.Place(alice, "Shock", ZoneType.Hand);
                game.AddMana(alice, "R");
                (await game.CastAsync(alice, shock, bob)).Should().BeTrue();
                await game.ResolveAsync();
                board.BobLife = bob.LifeTotal;
                break;
            case "if an opponent has three or more poison counters":
                bob.AddPoisonCounters(met ? 3 : 2);
                break;
            case "if you have one or fewer cards in hand":
                if (!met) Put("Wastes", 2, ZoneType.Hand);
                break;
            case "if you control an enchantment":
                if (met) Put("Glorious Anthem", 1);
                break;
            case "if you control a legendary creature":
                Put(met ? "Isamaru, Hound of Konda" : "Grizzly Bears", 1);
                break;
            case "if you control three or more artifacts":
                Put("Ornithopter", met ? 3 : 2);
                break;
            case "if you control a Vivien planeswalker":
                Put(met ? "Vivien Reid" : "Jace Beleren", 1);
                break;
            case "if there are four or more card types among cards in your graveyard":
                // The card itself is a creature card.
                Put("Wastes", 1, ZoneType.Graveyard);
                Put("Lightning Bolt", 1, ZoneType.Graveyard);
                if (met) Put("Glorious Anthem", 1, ZoneType.Graveyard);
                break;
            case "if there are eight or more permanent cards in your graveyard":
                Put("Wastes", met ? 7 : 6, ZoneType.Graveyard);
                break;
            default:
                throw new InvalidOperationException($"a clause the proof does not set up: {clause}");
        }
    }

    // ── reading a printed line ──────────────────────────────────────────────

    /// <summary>One part of a printed cost other than mana and the card
    /// itself: what the game needs so it can be paid.</summary>
    internal sealed record CostPart(Action<Board> Arrange);

    /// <summary>A printed line of the family.</summary>
    public sealed record Reading(ZoneType Zone, string Cost, string Effect, IReadOnlyList<string> Riders)
    {
        internal const int X = 2;

        private static readonly Regex Shape = new(
            "^(?:(?:Channel|Delirium|Metalcraft|Corrupted|Descend 8|Bloodrush|Renew|Dinosaur Formula|Forecast) — )?(?<cost>[^:\"•—]+): (?<effect>.+?)(?: Activate only (?<riders>[^.]+)\\.)?$",
            RegexOptions.CultureInvariant);

        private static readonly Regex Clause = new(
            "^(?:as a sorcery|once each turn|during your turn|during your upkeep|if an opponent (?:lost life|was dealt damage) this turn"
            + "|if an opponent has three or more poison counters|if you have one or fewer cards in hand"
            + "|if you control (?:an enchantment|a legendary creature|three or more artifacts|a Vivien planeswalker)"
            + "|if there are (?:four or more card types among cards|eight or more permanent cards) in your graveyard)$",
            RegexOptions.CultureInvariant);

        private static readonly Regex ManaSymbols = new(@"^(?:\{(?:\d+|X|[WUBRGC]|[WUBRG]/[WUBRG])\})+$", RegexOptions.CultureInvariant);

        public bool HasX => Cost.Contains("{X}", StringComparison.Ordinal);

        /// <summary>CR 702.57 — the one family line that reveals the card.</summary>
        public bool Forecast => Cost.Split(", ").Any(IsReveal);

        private static bool IsReveal(string part) => part is "Reveal this card from your hand" or "Reveal this creature from your hand";

        public int Life => Regex.Match(Cost, @"Pay (\d+) life") is { Success: true } m ? int.Parse(m.Groups[1].Value) : 0;

        /// <summary>Where the card is once the cost is paid.</summary>
        public ZoneType PaysWithItself =>
            Cost.Contains("Discard this card", StringComparison.Ordinal) ? ZoneType.Graveyard
            : Cost.Contains("Exile this card from your graveyard", StringComparison.Ordinal) ? ZoneType.Exile
            : Forecast ? ZoneType.Hand
            : ZoneType.Graveyard;

        internal IReadOnlyList<CostPart> CostParts => Cost.Split(", ").Select(Part).OfType<CostPart>().ToList();

        /// <summary>The mana that pays the cost exactly, one entry per mana; a
        /// coloured one first.</summary>
        public IReadOnlyList<string> Pool()
        {
            var pool = new List<string>();
            foreach (var part in Cost.Split(", ").Where(p => ManaSymbols.IsMatch(p)))
            {
                foreach (Match symbol in Regex.Matches(part, @"\{([^}]+)\}"))
                {
                    var s = symbol.Groups[1].Value;
                    if (s == "X") pool.AddRange(Enumerable.Repeat("1", X));
                    else if (int.TryParse(s, out var generic)) pool.AddRange(Enumerable.Repeat("1", generic));
                    // A hybrid symbol is paid with its first colour (CR 107.4e).
                    else pool.Add(s.Split('/')[0]);
                }
            }
            pool.Reverse();
            return pool;
        }

        /// <summary>The line's reading, or null when a part of it is one the
        /// proof does not play.</summary>
        public static Reading? Of(string bare)
        {
            if (Shape.Match(bare) is not { Success: true } m) return null;
            var cost = m.Groups["cost"].Value;
            var effect = m.Groups["effect"].Value;
            var parts = cost.Split(", ");
            ZoneType zone;
            if (parts.Contains("Discard this card") || parts.Any(IsReveal)) zone = ZoneType.Hand;
            else if (parts.Contains("Exile this card from your graveyard")
                || effect.Contains("this card from your graveyard", StringComparison.Ordinal)) zone = ZoneType.Graveyard;
            else return null;
            if (parts.Any(p => !ManaSymbols.IsMatch(p) && !IsReveal(p) && p is not ("Discard this card" or "Exile this card from your graveyard") && Part(p) is null))
                return null;
            var riders = m.Groups["riders"].Success ? m.Groups["riders"].Value.Split(" and only ") : [];
            // CR 702.57b — forecast's restriction is the keyword's, not printed on its line.
            if (parts.Any(IsReveal))
            {
                if (!bare.StartsWith("Forecast — ", StringComparison.Ordinal) || riders.Length > 0) return null;
                riders = ["during your upkeep", "once each turn"];
            }
            if (riders.Any(r => !Clause.IsMatch(r)) || !Outcome.Reads(effect)) return null;
            return new Reading(zone, cost, effect, riders);
        }

        private static CostPart? Part(string part)
        {
            static CostPart Of(Action<Board> arrange) => new(arrange);
            static CostPart Holds(string name, int count, ZoneType from, ZoneType to) => Of(board =>
            {
                var cards = new List<ICard>();
                for (var i = 0; i <= count; i++) cards.Add(board.Game.Place(board.Game.Alice, name, from));
                board.CostCards.Add((cards, to, count));
            });
            static CostPart Tokens(PredefinedToken token, int count) => Of(board =>
            {
                using var scope = board.Game.Game.EnterScope();
                var made = TokenFactory.CreatePredefined(token, board.Game.Alice, count + 1, zones: board.Game.Services.Zones);
                board.CostCards.Add((made.Cast<ICard>().ToList(), ZoneType.Graveyard, count));
            });

            var battlefield = ZoneType.Battlefield;
            var graveyard = ZoneType.Graveyard;
            var handZone = ZoneType.Hand;
            return part switch
            {
                "Pay 3 life" => Of(static _ => { }),
                "Discard a card" => Holds("Wastes", 1, handZone, graveyard),
                "Discard two cards" => Holds("Wastes", 2, handZone, graveyard),
                "Discard three cards" => Holds("Wastes", 3, handZone, graveyard),
                "Discard a creature card" => Holds("Grizzly Bears", 1, handZone, graveyard),
                "Sacrifice a creature" => Holds("Grizzly Bears", 1, battlefield, graveyard),
                "Sacrifice a Food" => Tokens(PredefinedToken.Food, 1),
                "Sacrifice three Foods" => Tokens(PredefinedToken.Food, 3),
                "Sacrifice two Treasures" => Tokens(PredefinedToken.Treasure, 2),
                "Sacrifice two Blood tokens" => Tokens(PredefinedToken.Blood, 2),
                "Sacrifice two artifacts" => Holds("Ornithopter", 2, battlefield, graveyard),
                "Sacrifice two enchantments" => Holds("Glorious Anthem", 2, battlefield, graveyard),
                "Tap three untapped Vampires you control" => Holds("Vampire Interloper", 3, battlefield, battlefield),
                "Exile seven other cards from your graveyard" => Holds("Wastes", 7, graveyard, ZoneType.Exile),
                "Exile two other creature cards from your graveyard" => Holds("Grizzly Bears", 2, graveyard, ZoneType.Exile),
                "Exile three artifact cards from your graveyard" => Holds("Ornithopter", 3, graveyard, ZoneType.Exile),
                "Exile an instant or sorcery card from your graveyard" => Holds("Lightning Bolt", 1, graveyard, ZoneType.Exile),
                _ => null,
            };
        }
    }

    // ── what an effect must do ──────────────────────────────────────────────

    private sealed record Outcome(object[] Targets, Func<IReadOnlyList<ICard>, string, Task> Check)
    {
        private const string Returns = @"^Return this card from your graveyard to (?:(?<hand>your hand)|the battlefield(?<tapped> tapped)?(?: with (?<n>a|two) (?<kind>finality|\+1/\+1) counters? on it)?)\.(?<lose> You lose 1 life\.)?$";
        private const string Library = @"^Put this card from your graveyard (?:(?<top>on top of your library)|into your library (?<nth>second|third) from the top)\.$";
        private const string TokenShape = @"^Create (?<n>a|two) (?<p>\d+)/(?<t>\d+) (?<colors>[a-z]+(?: and [a-z]+)?) (?<types>(?:[A-Z][a-z]+ )+)(?<artifact>artifact )?creature tokens?(?<flying> with flying)?\.$";
        private const string Treasure = @"^Create a Treasure token\.$";
        private const string Draw = @"^Draw a card\.$";
        private const string DrawDiscard = @"^Draw two cards, then discard a card\.$";
        private const string Gain = @"^You gain (?<n>\d+) life\.$";
        private const string GainSurveil = @"^You gain 2 life\. Surveil 1\.$";
        private const string Scry = @"^Scry 2\.$";
        private const string CountersOnTarget = @"^Put (?<n>a|two) \+1/\+1 counters? on target creature\.(?: It gains (?<kw>flying|deathtouch) until end of turn\.)?$";
        private const string CountersOnEach = @"^Put a \+1/\+1 counter on each creature you control\. Draw a card\.$";
        private const string Pump = @"^Target (?<attacking>attacking )?creature(?: gets \+(?<p>\d+)/\+(?<t>\d+))?(?:(?: and)? gains (?<kw>flying|haste|first strike|double strike|deathtouch|trample|reach|shadow))? until end of turn\.$";
        private const string CounterItem = @"(?:a|two) (?:\+1/\+1|flying|deathtouch|lifelink|trample|reach) counters?";
        private const string KeywordCounters = @"^Put (?<list>" + CounterItem + "(?:(?:, and |, | and )" + CounterItem + @")*) on target creature\.$";
        private const string BecomesType = @"^Until end of turn, target creature you control gets \+(?<p>\d+)/\+(?<t>\d+) and becomes a (?<type>[A-Z][a-z]+) in addition to its other types\.$";
        private const string DestroyFlyer = @"^Destroy target creature with flying\.$";
        private const string BasicLand = @"^Search your library for a basic land card, put it onto the battlefield tapped, then shuffle\.$";

        private static readonly string[] Shapes =
        [
            Returns, Library, TokenShape, Treasure, Draw, DrawDiscard, Gain, GainSurveil, Scry,
            CountersOnTarget, CountersOnEach, Pump, DestroyFlyer, BasicLand, KeywordCounters, BecomesType,
        ];

        public static bool Reads(string effect) => Shapes.Any(s => Regex.IsMatch(effect, s));

        private static Outcome Sync(object[] targets, Action<IReadOnlyList<ICard>, string> check) =>
            new(targets, (hand, because) =>
            {
                check(hand, because);
                return Task.CompletedTask;
            });

        public static Outcome? Of(string effect, CardEntity row, Board board, Card card)
        {
            var game = board.Game;
            var (alice, bob) = (game.Alice, game.Bob);
            Match m;
            bool Is(string shape) => (m = Regex.Match(effect, shape)).Success;
            List<ICard> Hand() => alice.Zones.Hand.GetCards().ToList();
            List<Permanent> NewTokens(HashSet<ICard> before) =>
                alice.Zones.Battlefield.GetCards().OfType<Permanent>().Where(p => p.IsToken && !before.Contains(p)).ToList();

            if (Is(Returns))
            {
                var back = m;
                var life = alice.LifeTotal - (back.Groups["lose"].Success ? 1 : 0);
                return new Outcome([], async (before, because) =>
                {
                    if (back.Groups["hand"].Success)
                    {
                        card.Zone.Should().Be(ZoneType.Hand, because);
                        return;
                    }
                    card.Zone.Should().Be(ZoneType.Battlefield, because);
                    var permanent = (Permanent)card;
                    var tapped = back.Groups["tapped"].Success
                        || Records.Lines(row).Any(l => EntersTappedLinesInAGameTests.Reads(l.Text));
                    permanent.IsTapped.Should().Be(tapped, because);
                    var finality = back.Groups["kind"].Value == "finality" ? 1 : 0;
                    permanent.Counters.Count(CounterType.Finality).Should().Be(finality, because);
                    permanent.Counters.Count(CounterType.PlusOnePlusOne)
                        .Should().Be(back.Groups["kind"].Value == "+1/+1" ? (back.Groups["n"].Value == "two" ? 2 : 1) : 0, because);
                    alice.LifeTotal.Should().Be(life, because);
                    if (finality == 0) return;
                    // CR 122.1h — with a finality counter it is exiled instead of dying.
                    var murder = game.Place(alice, "Murder", ZoneType.Hand);
                    game.AddMana(alice, "1BB");
                    (await game.CastAsync(alice, murder, card)).Should().BeTrue(because);
                    await game.ResolveAsync();
                    card.Zone.Should().Be(ZoneType.Exile, because);
                });
            }
            if (Is(Library))
            {
                var index = m.Groups["top"].Success ? 0 : m.Groups["nth"].Value == "second" ? 1 : 2;
                return Sync([], (_, because) => alice.Zones.Library.GetCards().ElementAt(index).Should().BeSameAs(card, because));
            }
            if (Is(TokenShape) || Is(Treasure))
            {
                var shape = Regex.Match(effect, TokenShape);
                var before = alice.Zones.Battlefield.GetCards().ToHashSet();
                return Sync([], (_, because) =>
                {
                    var made = NewTokens(before);
                    if (!shape.Success)
                    {
                        made.Should().ContainSingle(because).Which.Name.Should().Be("Treasure");
                        return;
                    }
                    made.Should().HaveCount(shape.Groups["n"].Value == "two" ? 2 : 1, because);
                    var colors = shape.Groups["colors"].Value.Split(" and ").Where(c => c != "colorless")
                        .Select(c => Enum.Parse<ManaColor>(c, ignoreCase: true)).ToList();
                    foreach (var token in made)
                    {
                        (token.GetEffectivePower(), token.GetEffectiveToughness())
                            .Should().Be((int.Parse(shape.Groups["p"].Value), int.Parse(shape.Groups["t"].Value)), because);
                        CardColors.GetColors(token).Should().BeEquivalentTo(colors, because);
                        foreach (var type in shape.Groups["types"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                            CurrentTypes.HasSubtype(token, Enum.Parse<CardSubtype>(type)).Should().BeTrue(because);
                        CurrentTypes.HasType(token, CardType.Artifact).Should().Be(shape.Groups["artifact"].Success, because);
                        CombatAbilities.HasFlying(token).Should().Be(shape.Groups["flying"].Success, because);
                    }
                });
            }
            if (Is(Draw))
                return Sync([], (before, because) => Hand().Should().HaveCount(before.Count + 1, because));
            if (Is(DrawDiscard))
            {
                var buried = alice.Zones.Graveyard.GetCards().Count();
                return Sync([], (before, because) =>
                {
                    Hand().Should().HaveCount(before.Count + 1, because);
                    // The card itself went to exile to pay; the discard is the one new card there.
                    alice.Zones.Graveyard.GetCards().Should().HaveCount(buried, because);
                    alice.Zones.Library.GetCards().Should().HaveCount(4, because);
                });
            }
            if (Is(Gain))
            {
                var life = alice.LifeTotal + int.Parse(m.Groups["n"].Value);
                return Sync([], (_, because) => alice.LifeTotal.Should().Be(life, because));
            }
            if (Is(GainSurveil))
            {
                var life = alice.LifeTotal + 2;
                var top = alice.Zones.Library.GetCards().First();
                game.Script(alice).QueueSurveilDecision(new SurveilAction.SurveilDecision([top], []));
                return Sync([], (_, because) =>
                {
                    alice.LifeTotal.Should().Be(life, because);
                    top.Zone.Should().Be(ZoneType.Graveyard, because);
                });
            }
            if (Is(Scry))
            {
                var seen = alice.Zones.Library.GetCards().Take(2).ToList();
                game.Script(alice).QueueScryDecision(new ScryAction.ScryDecision(seen, []));
                return Sync([], (_, because) =>
                    alice.Zones.Library.GetCards().TakeLast(2).Should().BeEquivalentTo(seen, because));
            }
            if (Is(CountersOnTarget))
            {
                var bears = (Creature)game.Place(alice, "Grizzly Bears");
                var count = m.Groups["n"].Value == "two" ? 2 : 1;
                var keyword = m.Groups["kw"];
                return new Outcome([bears], async (_, because) =>
                {
                    bears.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(count, because);
                    if (!keyword.Success) return;
                    CombatAbilities.HasKeyword(bears, keyword.Value).Should().BeTrue(because);
                    await game.RunTurnAsync(bob);
                    CombatAbilities.HasKeyword(bears, keyword.Value).Should().BeFalse($"until end of turn: {because}");
                });
            }
            if (Is(CountersOnEach))
            {
                var mine = (Creature)game.Place(alice, "Grizzly Bears");
                var theirs = (Creature)game.Place(bob, "Grizzly Bears");
                return Sync([], (before, because) =>
                {
                    mine.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1, because);
                    theirs.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(0, because);
                    Hand().Should().HaveCount(before.Count + 1, because);
                });
            }
            if (Is(KeywordCounters))
            {
                var bears = (Creature)game.Place(alice, "Grizzly Bears");
                var other = (Creature)game.Place(alice, "Grizzly Bears");
                var items = Regex.Matches(m.Groups["list"].Value, @"(a|two) (\+1/\+1|[a-z]+) counters?")
                    .Select(i => (Count: i.Groups[1].Value == "two" ? 2 : 1, Kind: i.Groups[2].Value)).ToList();
                return new Outcome([bears], async (_, because) =>
                {
                    var plus = items.Where(i => i.Kind == "+1/+1").Sum(i => i.Count);
                    foreach (var turnPassed in new[] { false, true })
                    {
                        // Counters stay (CR 122.1), with the keywords they give (CR 122.1b).
                        if (turnPassed) await game.RunTurnAsync(bob);
                        (bears.GetEffectivePower(), bears.GetEffectiveToughness()).Should().Be((2 + plus, 2 + plus), because);
                        foreach (var (count, kind) in items.Where(i => i.Kind != "+1/+1"))
                        {
                            bears.Counters.All.Single(c => string.Equals(c.Key.Name, kind, StringComparison.OrdinalIgnoreCase))
                                .Value.Should().Be(count, because);
                            CombatAbilities.HasKeyword(bears, kind).Should().BeTrue(because);
                            CombatAbilities.HasKeyword(other, kind).Should().BeFalse(because);
                        }
                    }
                });
            }
            if (Is(BecomesType))
            {
                var bears = (Creature)game.Place(alice, "Grizzly Bears");
                var type = Enum.Parse<CardSubtype>(m.Groups["type"].Value);
                var (power, toughness) = (int.Parse(m.Groups["p"].Value), int.Parse(m.Groups["t"].Value));
                return new Outcome([bears], async (_, because) =>
                {
                    (bears.GetEffectivePower(), bears.GetEffectiveToughness()).Should().Be((2 + power, 2 + toughness), because);
                    CurrentTypes.HasSubtype(bears, type).Should().BeTrue(because);
                    CurrentTypes.HasSubtype(bears, CardSubtype.Bear).Should().BeTrue($"in addition to its other types: {because}");
                    await game.RunTurnAsync(bob);
                    (bears.GetEffectivePower(), bears.GetEffectiveToughness()).Should().Be((2, 2), $"until end of turn: {because}");
                    CurrentTypes.HasSubtype(bears, type).Should().BeFalse($"until end of turn: {because}");
                });
            }
            if (Is(Pump))
            {
                var bears = (Creature)game.Place(alice, "Grizzly Bears");
                Creature? bystander = null;
                if (m.Groups["attacking"].Success)
                {
                    bystander = (Creature)game.Place(alice, "Grizzly Bears");
                    game.SetTurn(alice, StepStateType.DeclareAttackers);
                    LiveAttack.Declare(alice, bob, bears);
                }
                var power = m.Groups["p"].Success ? int.Parse(m.Groups["p"].Value) : 0;
                var toughness = m.Groups["t"].Success ? int.Parse(m.Groups["t"].Value) : 0;
                var keyword = m.Groups["kw"];
                return new Outcome([bears], async (_, because) =>
                {
                    (bears.GetEffectivePower(), bears.GetEffectiveToughness()).Should().Be((2 + power, 2 + toughness), because);
                    if (keyword.Success) CombatAbilities.HasKeyword(bears, keyword.Value).Should().BeTrue(because);
                    if (bystander is not null)
                    {
                        (bystander.GetEffectivePower(), bystander.GetEffectiveToughness()).Should().Be((2, 2), because);
                        LiveAttack.End(alice);
                    }
                    await game.RunTurnAsync(bob);
                    (bears.GetEffectivePower(), bears.GetEffectiveToughness()).Should().Be((2, 2), $"until end of turn: {because}");
                    if (keyword.Success) CombatAbilities.HasKeyword(bears, keyword.Value).Should().BeFalse($"until end of turn: {because}");
                });
            }
            if (Is(DestroyFlyer))
            {
                var crow = (Creature)game.Place(bob, "Storm Crow");
                var bears = (Creature)game.Place(bob, "Grizzly Bears");
                return Sync([crow], (_, because) =>
                {
                    crow.Zone.Should().Be(ZoneType.Graveyard, because);
                    bears.Zone.Should().Be(ZoneType.Battlefield, because);
                });
            }
            if (Is(BasicLand))
            {
                var swamp = alice.Zones.Library.GetCards().First(c => c.Name == "Swamp");
                game.Script(alice).QueueLibraryPick(found => found.First(c => c.Name == "Swamp"));
                return Sync([], (_, because) =>
                {
                    swamp.Zone.Should().Be(ZoneType.Battlefield, because);
                    ((Permanent)swamp).IsTapped.Should().BeTrue(because);
                });
            }
            return null;
        }
    }
}
