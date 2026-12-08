using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4825 — owner decision, 2026-12-07: a card with a printed way to cast
/// that the engine never offers (warp, dash, sneak and the others) or a
/// printed flashback cost it cannot pay (CR 702.34a) is refused, like every
/// partly working card. It is no longer playable for its mana cost with a
/// notice (the older #4156 reading).
/// <para>#4847 — the same decision for every card that prints one of those
/// keywords: the refusal is by keyword, read from the card data
/// (<see cref="UnimplementedCards.CastWayKeywords"/>), not by card name;
/// <see cref="UnimplementedCards.CastWays"/> keeps only the ways to cast
/// that have no keyword.</para>
/// <para>Review of #4866: splice joins the keywords (owner decision,
/// 2026-12-07, #4860; built by #4868), and so do the keyword abilities of a
/// card in hand or graveyard that no card is built with
/// (<see cref="UnimplementedCards.AbilityKeywords"/>, #4863). Delve,
/// improvise and escape stay playable (#4860).</para>
/// </summary>
public class MissingCastWaysAreRefusedTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    /// <summary>
    /// In a real game, with mana for its mana cost in the pool, the cast of a
    /// card of each mechanism is refused: nothing goes on the stack, no spell
    /// is cast and the card stays in the hand. Lightning Bolt, cast next from
    /// the same pool, is not refused. One card of each keyword that no list
    /// names (#4847), and three that #4825 listed by name. Not here: awaken,
    /// cleave and conspire (no card that prints them is otherwise castable),
    /// aftermath (a split card, below), miracle and entwine (their only
    /// castable cards need X or modes); the pool guards cover those.
    /// </summary>
    [Theory]
    [InlineData("Starfield Vocalist", "Warp", 4162)]
    [InlineData("Zurgo Bellstriker", "Dash", 4163)]
    [InlineData("Manifold Mouse", "Offspring", 4164)]
    [InlineData("Overlord of the Hauntwoods", "Impending", 4167)]
    [InlineData("Train of Thought", "Replicate", 4168)]
    [InlineData("Slickshot Lockpicker", "Plot", 3606)]
    [InlineData("Leonardo, Sewer Samurai", "Sneak", 4447)]
    [InlineData("Pinnacle Emissary", "Warp", 4162)]
    [InlineData("Ragavan, Nimble Pilferer", "Dash", 4163)]
    [InlineData("Leonardo, Cutting Edge", "Sneak", 4447)]
    // #4859 — the other keywords a player is never offered.
    [InlineData("Boon Satyr", "Bestow", 4859)]
    [InlineData("Girder Goons", "Blitz", 4859)]
    [InlineData("Basilica Stalker", "Disguise", 4859)]
    [InlineData("Baithook Angler", "Disturb", 4859)]
    [InlineData("Abundant Maw", "Emerge", 4859)]
    [InlineData("Augury Raven", "Foretell", 4859)]
    [InlineData("Brotherhood Ambushers", "Freerunning", 4859)]
    [InlineData("Mammoth Bellow", "Harmonize", 4859)]
    [InlineData("Radical Idea", "Jump-start", 4859)]
    [InlineData("Raging Goblinoids", "Mayhem", 4859)]
    [InlineData("Aerie Bowmasters", "Megamorph", 4859)]
    [InlineData("Abzan Guide", "Morph", 4859)]
    [InlineData("Cavern Whisperer", "Mutate", 4859)]
    [InlineData("Mind Rake", "Overload", 4859, true)]
    [InlineData("Combat Thresher", "Prototype", 4859)]
    [InlineData("Earwig Squad", "Prowl", 4859)]
    [InlineData("Call the Skybreaker", "Retrace", 4859)]
    [InlineData("Goblin Freerunner", "Surge", 4859)]
    [InlineData("Spider-UK", "Web-slinging", 4859)]
    [InlineData("Hamlet Glutton", "Bargain", 4859)]
    [InlineData("Whispers of the Muse", "Buyback", 4859)]
    [InlineData("A Little Chat", "Casualty", 4859)]
    [InlineData("Everflowing Chalice", "Multikicker", 4859)]
    // #4868 — splice, refused until it is built (#4860).
    [InlineData("Goryo's Vengeance", "Splice", 4868)]
    // #4863 — abilities of the card in the graveyard or the hand.
    [InlineData("Hellspark Elemental", "Unearth", 4863)]
    [InlineData("Sacred Cat", "Embalm", 4863)]
    [InlineData("Adorned Pouncer", "Eternalize", 4863)]
    [InlineData("Dreg Mangler", "Scavenge", 4863)]
    [InlineData("Mosquito Guard", "Reinforce", 4863)]
    public async Task ACardWhoseWayToCastIsNeverOffered_IsRefused_InARealGame(string name, string way, int item, bool targetsOpponent = false)
    {
        var game = new TestGame();
        var alice = game.Alice;
        var card = game.Place(alice, name, ZoneType.Hand);
        var bolt = game.Place(alice, "Lightning Bolt", ZoneType.Hand);
        foreach (var colour in new[] { "WWW", "UUU", "BBB", "RRR", "GGG" }) game.AddMana(alice, colour);
        var cast = game.Record<SpellCastEvent>();

        var targets = targetsOpponent ? new object[] { game.Bob } : [];

        (await game.CastAsync(alice, card, targets)).Should().BeFalse($"{way} is never offered, so {name} is refused");

        game.Services.Stack.Count.Should().Be(0, "a refused cast puts nothing on the stack");
        cast.Should().BeEmpty("a refused cast is not a cast");
        card.Zone.Should().Be(ZoneType.Hand);
        CardImplementation.IsPlayable(card, out var reason).Should().BeFalse();
        reason.Should().Contain(name).And.Contain(way).And.Contain($"#{item}");
        CardPlayability.Of(card).Should().Be(new CardPlayability.Verdict(false, reason, $"{way} is not supported yet."),
            "the snapshot a client shows gives the same reason, and says what is missing in plain words (majik.client#52)");

        (await game.CastAsync(alice, bolt, game.Bob)).Should().BeTrue("the control spell is cast from the same pool");
        cast.Should().ContainSingle().Which.Spell.Card.Should().BeSameAs(bolt);
    }

    /// <summary>
    /// CR 702.127a, 709.3 — a split card is cast as one of its halves, so it
    /// has no cast for the whole card to refuse: with mana for both halves in
    /// the pool, a player is offered no way to cast a card with aftermath
    /// (the half cast from the graveyard is never offered, #4859), while the
    /// control spell is offered.
    /// </summary>
    [Fact]
    public void ASplitCardWithAftermath_IsOfferedNoWayToCast_InARealGame()
    {
        using var game = new TestGame();
        var alice = game.Alice;
        var split = game.Place(alice, "Driven // Despair", ZoneType.Hand);
        var bolt = game.Place(alice, "Lightning Bolt", ZoneType.Hand);
        foreach (var colour in new[] { "WWW", "UUU", "BBB", "RRR", "GGG" }) game.AddMana(alice, colour);
        game.SetTurn(alice);

        var offered = PriorityLegalActions.Build(game.Context(alice));

        offered.CastableCardIds.Should().Contain(bolt.InstanceId, "the control spell is offered from the same pool");
        offered.CastableCardIds.Should().NotContain(split.InstanceId);
        (offered.CastOptions ?? []).Where(o => o.CardInstanceId == split.InstanceId).Should().BeEmpty("neither half is offered");
        CardImplementation.IsPlayable(split, out var reason).Should().BeFalse();
        reason.Should().Contain("Driven // Despair").And.Contain("Aftermath").And.Contain("#4859");
    }

    /// <summary>
    /// CR 702.34a — a card whose printed flashback cost has a part the engine
    /// cannot pay is refused; the same card with a flashback cost it can pay
    /// is cast. No card in the pool has an unpayable flashback cost as its
    /// only defect (each is refused for another reason too), so the printed
    /// flashback is put on a Lightning Bolt as card building records it
    /// (<c>PrintedCastOptions</c>).
    /// </summary>
    [Fact]
    public async Task ACardWhoseFlashbackCostCannotBePaid_IsRefused_InARealGame()
    {
        var game = new TestGame();
        var alice = game.Alice;
        var unpayable = game.Place(alice, "Lightning Bolt", ZoneType.Hand);
        unpayable.SetPrintedFlashback(FlashbackOracleParser.TryParse("Flashback—{1}{U}, Pay 3 life."));
        var payable = game.Place(alice, "Lightning Bolt", ZoneType.Hand);
        payable.SetPrintedFlashback(FlashbackOracleParser.TryParse("Flashback {2}{R}"));
        unpayable.PrintedFlashback!.UnsupportedCost.Should().Be("Pay 3 life");
        payable.PrintedFlashback!.UnsupportedCost.Should().BeNull();
        game.AddMana(alice, "RR");
        var cast = game.Record<SpellCastEvent>();

        (await game.CastAsync(alice, unpayable, game.Bob)).Should().BeFalse("its flashback is never offered, so the card is refused");

        game.Services.Stack.Count.Should().Be(0, "a refused cast puts nothing on the stack");
        cast.Should().BeEmpty("a refused cast is not a cast");
        unpayable.Zone.Should().Be(ZoneType.Hand);
        CardImplementation.IsPlayable(unpayable, out var reason).Should().BeFalse();
        reason.Should().Contain("flashback").And.Contain("Pay 3 life").And.Contain($"#{CardImplementation.FlashbackCostNotPayable}");
        CardPlayability.Of(unpayable).Should().Be(new CardPlayability.Verdict(false, reason, "Its flashback cost is not supported yet: \"Pay 3 life\"."));

        (await game.CastAsync(alice, payable, game.Bob)).Should().BeTrue("a flashback cost the engine can pay does not refuse the card");
        cast.Should().ContainSingle().Which.Spell.Card.Should().BeSameAs(payable);
    }

    /// <summary>
    /// Guard: the card pool's implemented flag is read by name, and the
    /// flashback rule needs the built card. So every instant or sorcery in
    /// the pool whose printed flashback cost has a part the engine cannot
    /// pay must also be refused by name, or a deck list would show as
    /// implemented a card that no game lets its owner cast. The next such
    /// card fails here until it is listed (or its cost is payable).
    /// </summary>
    [Fact]
    public void EveryPoolCardWithAFlashbackCostTheEngineCannotPay_IsNotImplementedInTheCardPool()
    {
        var reminder = new System.Text.RegularExpressions.Regex(@"\s*\([^)]*\)");
        var unpayable = Repo.Search(q: null, implementedOnly: false, limit: int.MaxValue)
            .Where(c => c.TypeLine is { } type && (type.Contains("Instant", StringComparison.Ordinal) || type.Contains("Sorcery", StringComparison.Ordinal)))
            .Where(c => (c.OracleText ?? "").Split('\n').Any(line =>
                line.StartsWith("Flashback", StringComparison.Ordinal)
                && FlashbackOracleParser.TryParse(reminder.Replace(line, "")) is { UnsupportedCost: not null }))
            .Select(c => c.Name)
            .ToList();

        unpayable.Should().Contain("Deep Analysis", "the pool has such cards (flashback—{1}{U}, pay 3 life)");
        unpayable.Where(Repo.IsImplemented).Should().BeEmpty(
            "a card whose flashback is never offered is refused in a game, so the card pool must not report it as implemented");
    }

    /// <summary>
    /// Guard: every listed card is refused by name (so the card pool reports
    /// it as not implemented) and as a game builds it (deck validation), and
    /// its reason names the mechanism's item. A card cannot be listed and
    /// playable.
    /// </summary>
    [Fact]
    public void EveryListedCard_IsRefusedByName_InTheCardPool_AndByDeckValidation()
    {
        // The list is empty since #4804 (the last three were printed alternative costs,
        // now offered); the guard holds for any entry it is given again.
        var inPool = UnimplementedCards.CastWays.Keys.Where(n => Repo.GetByName(n) is not null).ToList();
        inPool.Should().BeEquivalentTo(UnimplementedCards.CastWays.Keys, "every listed card is in the card pool");
        var byDeckValidation = CardPlayability.NotPlayableIn(inPool, Repo).Select(r => r.Name).ToList();

        foreach (var (name, way) in UnimplementedCards.CastWays)
        {
            CardImplementation.IsPlayable(name, out var reason).Should().BeFalse(name);
            reason.Should().Contain(name).And.Contain($"#{way.Issue}", name);
            Repo.IsImplemented(name).Should().BeFalse(name);
            byDeckValidation.Should().Contain(name);
        }
    }

    /// <summary>The keyword lines of the listed keywords, found without the
    /// engine's keyword parser: a line that is the keyword alone ("Retrace"),
    /// or starts with it and goes on with its cost ("Dash {1}{R}",
    /// "Impending 4—{1}{G}{G}", "Casualty 2", "Emerge from artifact {6}{U}",
    /// "Splice onto Arcane {1}{R}").
    /// A sentence that gives the keyword to other cards or uses the word
    /// ("it becomes plotted", "Dash costs you pay cost {2} less") is not one.</summary>
    private static readonly System.Text.RegularExpressions.Regex KeywordLine = new(
        "^(?<keyword>" + string.Join("|", UnimplementedCards.NeverOfferedKeywords.Select(k => k.Key)) + @")(?:$| (?:\d+|X)\b| ?—| (?:from \w+ |onto [^{—
]+?)?[{—])",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Multiline);

    private static readonly System.Text.RegularExpressions.Regex ReminderText = new(@"[ ]*\([^()]*\)");

    private static IEnumerable<string> Texts(CardEntity card) =>
        card.Faces.Select(f => f.OracleText).Prepend(card.OracleText).Where(t => t is not null)
            .Select(t => ReminderText.Replace(t!, "").Replace("\r", ""));

    /// <summary>The name a game builds the card under: a split card keeps
    /// both names, any other card with two faces has its front face's.</summary>
    private static string BuiltName(CardEntity card) =>
        card.Layout == "split" ? card.Name : card.Name.Split(" // ")[0];

    private static IReadOnlyList<CardEntity> PoolCardsWithAKeywordLine() =>
        Repo.Search(q: null, implementedOnly: false, limit: int.MaxValue)
            .Where(c => Texts(c).Any(KeywordLine.IsMatch)).ToList();

    /// <summary>
    /// Guard (#4847): the refusal is a rule over the card data, so it holds
    /// for the whole pool with no card named. Every card with a keyword line
    /// of a listed keyword is refused by name with the keyword's item (so the
    /// card pool reports it as not implemented) and as a game builds it (deck
    /// validation); and the rule refuses no other card: a card that only
    /// gives the keyword to other cards, or makes a card plotted, is not
    /// refused for it. A new card printed with the keyword is refused the
    /// day it joins the pool.
    /// </summary>
    [Fact]
    public void EveryPoolCardThatPrintsAListedKeyword_IsRefused_AndNoOtherCardIs()
    {
        var printing = PoolCardsWithAKeywordLine();
        var names = printing.Select(c => c.Name).ToList();
        foreach (var (keyword, _) in UnimplementedCards.NeverOfferedKeywords)
            printing.Should().Contain(c => Texts(c).Any(t => KeywordLine.Matches(t).Any(m => m.Groups["keyword"].Value.Equals(keyword, StringComparison.OrdinalIgnoreCase))),
                $"the pool has cards that print {keyword}; a keyword no card prints is not listed");

        var refusedByTheRule = Repo.Search(q: null, implementedOnly: false, limit: int.MaxValue)
            .Where(c => UnimplementedCards.TryGetCastWay(c.Name, out _) && !UnimplementedCards.CastWays.ContainsKey(c.Name))
            .Select(c => c.Name).ToList();
        refusedByTheRule.Should().BeEquivalentTo(names,
            "the keyword rule refuses the cards that print the keyword on a line of its own, and only those");

        var byDeckValidation = CardPlayability.NotPlayableIn(names, Repo).Select(r => r.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var card in printing)
        {
            var name = card.Name;
            UnimplementedCards.TryGetCastWay(name, out var way).Should().BeTrue(name);
            UnimplementedCards.TryGetKeywordItem(way.Text, out var item).Should().BeTrue(name);
            item.Should().Be(way.Issue, name);
            card.ScryfallKeywords.Should().Contain(way.Text, $"the card data lists {way.Text} for {name}");
            CardImplementation.IsImplementedInFull(name, out _).Should().BeFalse(name);
            Repo.IsImplemented(name).Should().BeFalse(name);
            byDeckValidation.Should().Contain(n => n == name || n == BuiltName(card), $"deck validation refuses {name}");
        }
        // Not a keyword line: the card gives plot to other cards, or plots one.
        foreach (var name in new[] { "Fblthp, Lost on the Range", "Aven Interrupter" })
            UnimplementedCards.TryGetCastWay(name, out _).Should().BeFalse(name);
        // Owner decision, 2026-12-07 (#4860): delve, improvise and escape are
        // to be offered to a player, not refused; their deck cards stay playable.
        foreach (var name in new[] { "Tasigur, the Golden Fang", "Kappa Cannoneer", "Metallic Rebuke", "Whir of Invention", "Cling to Dust" })
            UnimplementedCards.TryGetCastWay(name, out _).Should().BeFalse(name);
        foreach (var keyword in new[] { "Delve", "Improvise", "Escape" })
            UnimplementedCards.TryGetKeywordItem(keyword, out _).Should().BeFalse($"{keyword} is offered, not refused (#4860)");
        // Transmute is built and offered for some cards (#4863): no keyword rule.
        UnimplementedCards.TryGetCastWay("Drift of Phantasms", out _).Should().BeFalse();
    }

    /// <summary>
    /// Guard (#4863): an ability keyword is listed because no card is built
    /// with the ability, so a player is never offered it. In a real game, with
    /// every card of the pool that prints one in the zone its ability works
    /// from (CR 702.84a, 702.128a, 702.129a, 702.97a: the graveyard;
    /// CR 702.77a: the hand), mana for all of it and a creature to target,
    /// no ability of any of them is offered from that zone. The day one is,
    /// this fails and the keyword leaves the list. Transmute (CR 702.53a) is
    /// the control: Drift of Phantasms is offered its ability from the hand.
    /// </summary>
    [Fact]
    public void NoListedAbilityKeyword_IsOfferedForAnyCardThatPrintsIt_InARealGame()
    {
        using var game = new TestGame();
        var alice = game.Alice;
        game.Place(alice, "Grizzly Bears");
        var zoneOf = new Dictionary<string, ZoneType>(StringComparer.OrdinalIgnoreCase)
        {
            ["Unearth"] = ZoneType.Graveyard, ["Embalm"] = ZoneType.Graveyard, ["Eternalize"] = ZoneType.Graveyard,
            ["Scavenge"] = ZoneType.Graveyard, ["Reinforce"] = ZoneType.Hand,
        };
        zoneOf.Keys.Should().BeEquivalentTo(UnimplementedCards.AbilityKeywords.Keys, "each listed ability keyword has its zone here");
        var placed = new Dictionary<Guid, string>();
        foreach (var card in PoolCardsWithAKeywordLine())
            foreach (var keyword in Texts(card).SelectMany(t => KeywordLine.Matches(t)).Select(m => m.Groups["keyword"].Value).Where(zoneOf.ContainsKey).Distinct(StringComparer.OrdinalIgnoreCase))
                placed[game.Place(alice, BuiltName(card), zoneOf[keyword]).InstanceId] = $"{card.Name} ({keyword})";
        placed.Count.Should().BeGreaterThan(80);
        var drift = game.Place(alice, "Drift of Phantasms", ZoneType.Hand);
        foreach (var colour in new[] { "W", "U", "B", "R", "G" }) game.AddMana(alice, string.Concat(Enumerable.Repeat(colour, 12)));
        game.SetTurn(alice);

        var offered = PriorityLegalActions.Build(game.Context(alice)).ActivatableAbilities;

        offered.Select(a => a.PermanentInstanceId).Should().Contain(drift.InstanceId, "an ability built for the hand is offered from it (transmute)");
        offered.Where(a => placed.ContainsKey(a.PermanentInstanceId)).Select(a => placed[a.PermanentInstanceId]).Should().BeEmpty(
            "no ability of a listed keyword is built, so none is offered from its zone");
    }

    /// <summary>
    /// Guard (#4847): a keyword is listed because a player is never offered
    /// it. In a real game, with every card of the pool that prints a listed
    /// keyword in hand and mana for all of it, the ways to cast the game
    /// builds (before any refusal) hold none for a listed keyword: no option
    /// of that kind, with that label, alternative cost or additional cost.
    /// The day a keyword is offered this fails, and the keyword leaves the
    /// list, which makes every card that prints it playable again.
    /// </summary>
    [Fact]
    public void NoListedKeyword_IsOfferedForAnyCardThatPrintsIt_InARealGame()
    {
        typeof(CastOptions).GetFields().Where(f => f.IsLiteral && f.Name.EndsWith("Kind", StringComparison.Ordinal))
            .Select(f => (string)f.GetRawConstantValue()!)
            .Where(UnimplementedCards.CastWayKeywords.ContainsKey).Should().BeEmpty(
                "a keyword with a cast option kind is offered: it leaves CastWayKeywords");

        using var game = new TestGame();
        var alice = game.Alice;
        // In hand, and in the graveyard for the keywords cast from there
        // (aftermath, disturb, jump-start, retrace, harmonize, mayhem).
        var inHand = PoolCardsWithAKeywordLine()
            .SelectMany(c => new[] { ZoneType.Hand, ZoneType.Graveyard }.Select(zone => game.Place(alice, BuiltName(c), zone).InstanceId))
            .ToHashSet();
        inHand.Count.Should().BeGreaterThan(150);
        foreach (var colour in new[] { "W", "U", "B", "R", "G" }) game.AddMana(alice, string.Concat(Enumerable.Repeat(colour, 12)));
        game.SetTurn(alice);

        var options = CastOptions.Candidates(alice, game.Context(alice)).Where(o => inHand.Contains(o.Card.InstanceId)).ToList();

        options.Select(o => o.Card.InstanceId).Distinct().Count().Should().BeGreaterThan(150, "the cards are castable for their mana cost, so the options are built");
        // A pitch option's label names another card, and a card's name may
        // hold a keyword's word (Aquamorph Entity): names are left out.
        var offered = options.Where(o => new[] { o.Kind, o.Kind == CastOptions.PitchKind ? null : o.Label.Replace(o.Card.Name, ""), o.Alternative?.GetType().Name }
                .Concat((o.Additional ?? []).Select(a => a.GetType().Name))
                .Any(text => text is not null && UnimplementedCards.CastWayKeywords.Keys.Any(k => text.Contains(k, StringComparison.OrdinalIgnoreCase))))
            .Select(o => $"{o.Card.Name}: {o.Kind} ({o.Label})").ToList();
        offered.Should().BeEmpty("no way to cast for a listed keyword is built for a player");
        // A keyword offered under another option's name (jump-start as a
        // flashback, multikicker as a kicker) would pass the check above:
        // today the only way built for any of these cards is the cast for its
        // mana cost. A card that also prints a working keyword (kicker,
        // evoke) may be named here when the pool gets one.
        options.Where(o => o.Kind != CastOptions.NormalKind).Select(o => $"{o.Card.Name}: {o.Kind} ({o.Label})").Should().BeEmpty(
            "the only way to cast built for a card that prints a listed keyword is its mana cost");
    }

    /// <summary>
    /// Shrink-only: the keyword list only falls, or stays level. A keyword
    /// leaves when a real game offers it; a new
    /// keyword refuses cards that are playable today, so it needs the owner's
    /// decision. Raised once, from none, by the owner's decision of
    /// 2026-12-07 (#4847): the eight keywords of the 44 cards #4825 listed by
    /// name, and the 29 other cast keywords a player is never offered
    /// (#4859). Splice added by the owner's decision of the same day (#4860),
    /// in the review of #4866; ninjutsu left when it was built (#4865): 37.
    /// </summary>
    [Fact]
    public void TheKeywordList_OnlyShrinks()
    {
        Entries(Ratchet.Working, "CastWayKeywords").Should().Be(UnimplementedCards.CastWayKeywords.Count,
            "the count read from the source is the list's length");
        Rises("keywords", "CastWayKeywords").Should().BeEmpty("a keyword is not added without the owner's decision");
    }

    /// <summary>
    /// Shrink-only, as <see cref="TheKeywordList_OnlyShrinks"/>: the ability
    /// keywords of #4863 (unearth, embalm, eternalize, scavenge, reinforce),
    /// set once in the review of #4866 under the owner's rule of 2026-12-07.
    /// </summary>
    [Fact]
    public void TheAbilityKeywordList_OnlyShrinks()
    {
        Entries(Ratchet.Working, "AbilityKeywords").Should().Be(UnimplementedCards.AbilityKeywords.Count,
            "the count read from the source is the list's length");
        Rises("ability keywords", "AbilityKeywords").Should().BeEmpty("a keyword is not added without the owner's decision");
        UnimplementedCards.AbilityKeywords.Keys.Intersect(UnimplementedCards.CastWayKeywords.Keys, StringComparer.OrdinalIgnoreCase)
            .Should().BeEmpty("a keyword is listed once");
    }

    /// <summary>
    /// Shrink-only: the list only falls, or stays level, against its length on
    /// main (#4869: no number is checked in). An entry leaves when its way to
    /// cast works in a real game; a new entry needs the owner (a card playable
    /// today is not added to a refusal list without the owner's decision) and a
    /// row in <c>ratchet-growth.tsv</c>.
    /// </summary>
    [Fact]
    public void TheList_OnlyShrinks()
    {
        Entries(Ratchet.Working, "CastWays").Should().Be(UnimplementedCards.CastWays.Count,
            "the count read from the source is the list's length");
        Rises("entries", "CastWays").Should().BeEmpty(
            "a card with a way to cast that is never offered is not added without the owner's decision");
    }

    private const string Source = "Majik.Core/CardData/UnimplementedCards.cs";

    /// <summary>The entries of one of the lists of <c>UnimplementedCards</c>,
    /// read from its source in a tree (#4869): the working tree's, or main's.</summary>
    private static int Entries(Ratchet.ITree tree, string list)
    {
        var text = tree.Read(Source) ?? string.Empty;
        var start = text.IndexOf($" {list} = ", StringComparison.Ordinal);
        if (start < 0) return 0;
        var body = text[start..text.IndexOf("};", start, StringComparison.Ordinal)];
        return System.Text.RegularExpressions.Regex.Matches(body, @"^\s*\[""", System.Text.RegularExpressions.RegexOptions.Multiline).Count;
    }

    /// <summary>What rose in a list against main (no number is checked in).</summary>
    private static IReadOnlyList<string> Rises(string key, string list) =>
        Ratchet.Rises("unimplemented-cast-ways", tree => new Dictionary<string, int> { [key] = Entries(tree, list) });
}
