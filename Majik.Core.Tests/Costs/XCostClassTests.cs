using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.Parsing;
using Majik.Core.Cards.Types;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.ValueObjects;
using Xunit;
using Xunit.Abstractions;
using Majik.TestSupport;

namespace Majik.Core.Tests.Costs;

/// <summary>
/// #3961 — the class "a card whose mana cost contains {X}" (CR 107.3, 601.2b):
/// every such card, permanent or not, is cast with an X prompt; each {X}
/// symbol is paid with X; a cost being paid with no {X} (a free cast) has
/// X = 0 (CR 107.3b). The rule lives in one place, <see cref="SpellX"/>, and
/// reads the cost, not a card's definition. Real games: Majik.Core.Api.Tests
/// <c>XCostsInAGameTests</c>.
/// </summary>
[Trait("Category", "Guard")]
public class XCostClassTests(ITestOutputHelper output)
{
    private readonly TestGame _game = new();
    private static readonly EmbeddedCardRepository Repo = new();

    private static int XSymbolsIn(string cost) =>
        (cost.Length - cost.Replace("{X}", "", StringComparison.Ordinal).Length) / 3;

    /// <summary>Whole cards (not split or two-faced) whose mana cost has {X}.</summary>
    private static List<CardEntity> XCards() =>
        Repo.Search(null, false, int.MaxValue)
            .Where(c => c.ManaCost is { } m && m.Contains("{X}", StringComparison.Ordinal) && !m.Contains("//", StringComparison.Ordinal))
            .OrderBy(c => c.Name, StringComparer.Ordinal).ToList();

    [Fact]
    public void EveryXCostInThePool_CountsEachXSymbol_AndPrintsAsPrinted()
    {
        var cards = XCards();
        cards.Should().HaveCountGreaterThan(300, "the pool has hundreds of X costs");
        var wrong = cards
            .Select(c => (c.Name, Printed: c.ManaCost!, Parsed: ManaCost.Parse(c.ManaCost!)))
            .Where(c => c.Parsed.XSymbols != XSymbolsIn(c.Printed) || XSymbolsIn(c.Parsed.ToBraceString()) != XSymbolsIn(c.Printed))
            .Select(c => $"{c.Name}: {c.Printed} -> {c.Parsed.ToBraceString()}").ToList();
        wrong.Should().BeEmpty("each {X} symbol is counted and shown (CR 107.3)");

        var implemented = cards.Where(c => c.IsImplemented).ToList();
        var permanents = implemented.Count(c => !IsInstantOrSorcery(c));
        output.WriteLine($"X COST CLASS: {cards.Count} cards in the pool with {{X}} in their mana cost " +
            $"({cards.Count(c => XSymbolsIn(c.ManaCost!) > 1)} with two or more), {implemented.Count} implemented " +
            $"({permanents} permanents); every one is cast with an X prompt through SpellX.");
    }

    private static bool IsInstantOrSorcery(CardEntity c) =>
        TypeLineParser.Parse(c.TypeLine).Types is var t && (t.Contains(CardType.Instant) || t.Contains(CardType.Sorcery));

    [Fact]
    public void EveryXCard_AnnouncesX_ForItsManaCost_WhateverItsDefinition()
    {
        var factory = new ScryfallCardFactory(Repo);
        var caster = _game.Alice;
        var silent = new List<string>();
        var checkedCount = 0;
        foreach (var entity in XCards())
        {
            Majik.Core.Cards.ICard card;
            try { card = factory.Create(entity.Name, caster); }
            catch (Exception) { continue; }
            checkedCount++;
            var def = factory.LookupSpellDefinition(entity.Name, caster, x => x, card: card);
            var cost = Majik.Core.Costs.CostReduction.TotalCost(card, caster, [caster]);
            if (!SpellX.IsAnnounced(def, cost) || cost.XSymbols != XSymbolsIn(entity.ManaCost!))
                silent.Add($"{entity.Name}: {entity.ManaCost} -> {cost.ToBraceString()}");
        }
        checkedCount.Should().BeGreaterThan(300, "every whole card with {X} in the pool is built and checked");
        silent.Should().BeEmpty("the X prompt is keyed on the cost being paid, so no card with {X} is cast at X = 0 unasked (#3961)");
    }

    /// <summary>Implemented instants and sorceries with {X} whose real-game
    /// definition (the one the cast-time lookup returns) does not read X: each
    /// has a factory definition that reads X but no <c>Definition(SpellBindContext)</c>,
    /// so a template that ignores X binds it. X is asked and paid for them;
    /// the effect ignores it. Filed as #4000; shrink-only.</summary>
    private static readonly string[] XSpellsWhoseDefinitionIgnoresX =
    [
        // #3538: Disrupting Shoal, Genesis Wave, Kozilek's Command and March of
        // Otherworldly Light bind by their factory definitions, which read X.
        // #4887: Chord of Calling binds by its factory's builder, which reads X,
        // now that the convoke wrapper no longer binds it with its X dropped.
        "Prismatic Ending", "Secure the Wastes",
    ];

    /// <summary>Implemented spells whose definition reads X as mana while
    /// their mana cost has no {X}. Allowed only when X comes from an
    /// alternative cost: Avacyn's Judgment's madness cost is {X}{R}; cast for
    /// {1}{R} it has no X (SpellX.Unannounced) and deals 2. From Under the
    /// Floorboards likewise: madness {X}{B}{B} makes X tokens, its {3}{B}{B}
    /// cast makes three (#3538: it binds by its factory definition).</summary>
    private static readonly string[] XDefinitionsWithoutAnXCost = ["Avacyn's Judgment", "From Under the Floorboards"];

    /// <summary>The permanents whose X does nothing yet
    /// (<see cref="SpellX.PermanentsWhoseXDoesNothing"/>: a bot pays X = 0
    /// for them). Exact and shrink-only: Engineered Explosives until sunburst
    /// counts colours (#4048).</summary>
    [Fact]
    public void ThePermanentsWhoseXDoesNothing_AreExactlyTheListed()
    {
        SpellX.PermanentsWhoseXDoesNothing.Should().BeEquivalentTo(new[] { "Engineered Explosives" },
            "the list only shrinks: remove a card when its X does something");
        foreach (var name in SpellX.PermanentsWhoseXDoesNothing)
        {
            var entity = Repo.GetByName(name);
            entity.Should().NotBeNull();
            entity!.IsImplemented.Should().BeTrue();
            entity.ManaCost.Should().Contain("{X}");
        }
    }

    [Fact]
    public void XDefinitions_AgreeWithTheirCosts()
    {
        var factory = new ScryfallCardFactory(Repo);
        var caster = _game.Alice;
        var ignoresX = new List<string>();
        foreach (var entity in XCards().Where(c => c.IsImplemented && IsInstantOrSorcery(c)))
        {
            var def = factory.LookupSpellDefinition(entity.Name, caster, x => x, card: factory.Create(entity.Name, caster));
            if (def is { HasVariableX: false }) ignoresX.Add(entity.Name);
        }

        var noXCost = new List<string>();
        foreach (var entity in Repo.Search(null, false, int.MaxValue)
                     .Where(c => c.IsImplemented && IsInstantOrSorcery(c) && c.ManaCost is { } m
                         && !m.Contains("{X}", StringComparison.Ordinal) && !m.Contains("//", StringComparison.Ordinal))
                     .OrderBy(c => c.Name, StringComparer.Ordinal))
        {
            SpellDefinition? def;
            try { def = factory.LookupSpellDefinition(entity.Name, caster, x => x, card: factory.Create(entity.Name, caster)); }
            catch (Exception) { continue; }
            if (def is { HasVariableX: true, XInManaCost: true }) noXCost.Add(entity.Name);
        }

        foreach (var n in ignoresX) output.WriteLine($"ignores X: {n}");
        foreach (var n in noXCost) output.WriteLine($"X without an X cost: {n}");
        ignoresX.Should().BeEquivalentTo(XSpellsWhoseDefinitionIgnoresX, "the list is exact and shrink-only");
        noXCost.Should().BeEquivalentTo(XDefinitionsWithoutAnXCost, "the list is exact and shrink-only");
    }

    [Fact]
    public void TheRule_AsksX_FromTheCost_AndAFreeCastHasXZero()
    {
        var vanilla = SpellDefinition.Vanilla(_ => []);
        var readsX = vanilla with { HasVariableX = true };
        var payXLife = readsX with { XInManaCost = false };

        SpellX.IsAnnounced(null, ManaCost.Parse("{X}{X}")).Should().BeTrue("a permanent with {X} has no definition and still asks (CR 601.2b)");
        SpellX.IsAnnounced(vanilla, ManaCost.Parse("{X}{R}")).Should().BeTrue();
        SpellX.IsAnnounced(readsX, ManaCost.Zero).Should().BeFalse("cast without paying its mana cost, X is 0 (CR 107.3b)");
        var xCard = new ScryfallCardFactory(Repo).Create("Secure the Wastes", _game.Alice);
        var noXCard = new ScryfallCardFactory(Repo).Create("Avacyn's Judgment", _game.Alice);
        SpellX.Unannounced(readsX, xCard, null).Should().Be(0, "an {X} spell cast for a cost with no {X} has X = 0");
        SpellX.Unannounced(vanilla, xCard, null).Should().BeNull("a definition that reads no X gets none");
        SpellX.Unannounced(readsX, noXCard, null).Should().BeNull("X from an alternative cost only: cast normally it has no X");
        SpellX.IsAnnounced(payXLife, ManaCost.Parse("{1}{B}{B}")).Should().BeTrue("X sizes a non-mana cost");

        var xx = ManaCost.Parse("{X}{X}{B}");
        xx.XSymbols.Should().Be(2);
        xx.ToBraceString().Should().Be("{X}{X}{B}");
        xx.WithX(2).ToBraceString().Should().Be("{4}{B}", "each {X} is paid with X (CR 107.3)");
        xx.WithX(0).ToBraceString().Should().Be("{B}");
        ManaCost.Parse("{2}{B}").WithX(3).Should().Be(ManaCost.Parse("{2}{B}"), "a cost with no {X} pays nothing for X");
    }
}
