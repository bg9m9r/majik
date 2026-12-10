using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using Records = Majik.Core.Api.Tests.DeckValidation.DeckValidation;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// majik.project#124 — the family of printed lines that are wholly "{T}: Add
/// [mana]." (CR 605.1a): one colour, a choice of colours, more than one mana
/// of fixed colours, or one mana of any color. Every card with a definition
/// that prints such a line is played in a real game: each printed choice
/// adds exactly that mana and taps the permanent, nothing else is offered
/// for free, and a creature that came under its controller's control this
/// turn cannot pay (CR 302.6). What a mana ability is and does beyond the
/// card (no stack, the mana pays for what it can, it empties, the third
/// player) is <see cref="TapForManaFamilyInAGameTests"/>; together they are
/// the <c>family:tap-for-mana(…)</c> proof of the card's done record. A new
/// card of such a line is picked up from the card data.
/// <para>The reader takes whole lines only. A line with another cost
/// ("{1}, {T}: Add {U}{B}."), a rider ("… This land deals 1 damage to you.",
/// "Spend this mana only …") or a counted amount ("for each") is not this
/// family's, and is proved by its own test.</para>
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class TapForManaLinesInAGameTests
{
    /// <summary>The family's name in a done record's citation.</summary>
    public const string Family = "tap-for-mana";

    /// <summary>Cards whose line does not hold yet, sorted by name, each value
    /// starting with its open item. They are not claimed.</summary>
    public static readonly IReadOnlyDictionary<string, string> NotYet = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Mirrex"] = "#4954 a game builds it with no \"{T}: Add {C}.\" ability",
        ["Nightshade Dryad"] = "#5392 a game builds it with neither of its mana abilities",
        ["Spire of Industry"] = "#4954 a game builds it with no \"{T}: Add {C}.\" ability",
    };

    /// <summary>A printed line the family reads.</summary>
    /// <param name="Card">The card's name in the card data.</param>
    /// <param name="Line">The line's number in the card's done record.</param>
    /// <param name="Options">The mana of each choice the line prints, as a
    /// mana string: "G"; "B", "G", "U"; "CC"; the five colours for "any color".</param>
    /// <param name="Printed">The choices as the citation names them.</param>
    public sealed record ManaLine(string Card, int Line, IReadOnlyList<string> Options, string Printed)
    {
        /// <summary>What the done record's line says: <c>family:tap-for-mana(B or G or U)</c>,
        /// <c>family:tap-for-mana(CC)</c>, <c>family:tap-for-mana(any color)</c>. No comma.</summary>
        public string Citation => $"{CardRecords.FamilyProofPrefix}{Family}({Printed})";
    }

    private const string Symbol = @"\{[WUBRGC]\}";

    private static readonly Regex Shape = new(
        @"^\{T\}: Add (?:(?<fixed>(?:" + Symbol + @")+)"
        + @"|(?<a>" + Symbol + @") or (?<b>" + Symbol + @")"
        + @"|(?<a>" + Symbol + @"), (?<b>" + Symbol + @"), or (?<c>" + Symbol + @")"
        + @"|(?<any>one mana of any color))\.$",
        RegexOptions.CultureInvariant);

    private static readonly string[] AnyColor = ["W", "U", "B", "R", "G"];

    /// <summary>The line as the family reads it; null when it is not wholly
    /// "{T}: Add [mana]." The text is the line as a done record holds it.</summary>
    public static ManaLine? Read(string card, int line, string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var m = Shape.Match(text);
        if (!m.Success) return null;
        if (m.Groups["any"].Success) return new ManaLine(card, line, AnyColor, "any color");
        if (m.Groups["fixed"].Success)
        {
            var mana = Plain(m.Groups["fixed"].Value);
            return new ManaLine(card, line, [mana], mana);
        }
        var options = new[] { m.Groups["a"], m.Groups["b"], m.Groups["c"] }.Where(g => g.Success).Select(g => Plain(g.Value)).ToList();
        // The same colour twice is no choice the rules know.
        return options.Distinct().Count() == options.Count ? new ManaLine(card, line, options, string.Join(" or ", options)) : null;
    }

    private static string Plain(string symbols) =>
        symbols.Replace("{", "", StringComparison.Ordinal).Replace("}", "", StringComparison.Ordinal);

    /// <summary>The numbers of the lines of a card that this family reads (#5374).</summary>
    public static IEnumerable<int> LinesRead(CardEntity row) =>
        UnderNoLevelBand(Records.Lines(row)).Where(l => l.Line > 0 && Read(row.Name, l.Line, l.Text) is not null).Select(l => l.Line);

    private static readonly Lazy<IReadOnlyList<ManaLine>> Found = new(() => FamilyCards.Rows()
        // A card another rule refuses cannot be played: no game proves it.
        .Where(row => CardImplementation.IsImplementedInFull(row.Name, out _))
        .SelectMany(row => UnderNoLevelBand(Records.Lines(row)).Where(l => l.Line > 0)
            .Select(l => Read(row.Name, l.Line, l.Text)).OfType<ManaLine>())
        .OrderBy(l => l.Card, StringComparer.Ordinal).ThenBy(l => l.Line)
        .ToList());

    /// <summary>The lines before a creature's first LEVEL band (CR 711.2): a line
    /// under a band is the creature's only while it has the levels, so a
    /// level-0 game does not have it. The leveler's own test proves those.</summary>
    private static IEnumerable<(int Line, string Text)> UnderNoLevelBand(IEnumerable<(int Line, string Text)> lines) =>
        lines.TakeWhile(l => !LevelBand.IsMatch(l.Text));

    private static readonly Regex LevelBand = new(@"LEVEL \d", RegexOptions.CultureInvariant);

    /// <summary>Every line of a card with a definition that the family reads.</summary>
    public static IReadOnlyList<ManaLine> All => Found.Value;

    /// <summary>The lines this proof claims, as a done record cites them.</summary>
    public static IEnumerable<((string Card, int Line), string Citation)> Claims() =>
        All.Where(l => !NotYet.ContainsKey(l.Card)).Select(l => ((l.Card, l.Line), l.Citation));

    /// <summary>The cards the line proof below plays: every card the family
    /// reads a line of, but the ones listed as not holding yet.</summary>
    public static IReadOnlyList<string> PlayedCards =>
        All.Select(l => l.Card).Distinct().Where(c => !NotYet.ContainsKey(c)).ToList();

    public static TheoryData<string> Cards()
    {
        var data = new TheoryData<string>();
        foreach (var card in PlayedCards) data.Add(card);
        return data;
    }

    /// <summary>The mana abilities of a permanent whose whole cost is {T} and
    /// whose mana is fixed and unrestricted: what a family line builds.</summary>
    private static List<ManaAbility> Free(ICard card) =>
        card.Abilities.OfType<ManaAbility>()
            .Where(a => a.ExtraCost is null && !a.HasAdditionalCost && a.SpendRestriction is null && !a.IsDynamic)
            .ToList();

    [Theory]
    [MemberData(nameof(Cards))]
    public async Task EveryTapForManaLine_AddsExactlyThePrintedMana_AndTapsItsPermanent(string name)
    {
        var row = EmbeddedCardRepository.Shared.GetByName(name)!;
        var printed = All.Where(l => l.Card == name).SelectMany(l => l.Options).ToList();
        printed.Should().OnlyHaveUniqueItems($"{name} prints each choice once");

        foreach (var option in printed)
        {
            using var game = new TestGame();
            var card = (Permanent)game.Place(game.Alice, name);
            OtherLines.Answer(game, row);
            var mana = ManaCost.Parse(option);
            var ability = Free(card).Where(a => a.ManaGenerated == mana).ToList();
            ability.Should().ContainSingle($"{name} prints \"{{T}}: Add\" with {option} once");

            (await game.ActAsync(game.Alice, new PriorityAction.ActivateManaAbility(card, ability[0])))
                .Should().BeTrue($"{name} taps for {option}");

            game.Alice.ManaPool.Counts.Should().Be(ManaCounts.Of(mana), $"{name} adds exactly {option} (CR 605.1a, 106.4)");
            card.IsTapped.Should().BeTrue("{T} is the cost (CR 107.5)");
            card.Zone.Should().Be(ZoneType.Battlefield);
            game.Services.Stack.GetAll().Where(o => o is not ITriggeredAbility)
                .Should().BeEmpty("a mana ability does not use the stack (CR 605.3b)");
            game.Bob.ManaPool.IsEmpty.Should().BeTrue();
            (game.Alice.LifeTotal, game.Bob.LifeTotal).Should().Be((20, 20), "the line costs and does nothing else");

            // Tapped, it pays {T} for nothing more (CR 107.5, 602.5b). The game
            // drops such an activation without a word: the pool says so.
            foreach (var again in card.Abilities.OfType<IManaAbility>().ToList())
                await game.ActAsync(game.Alice, new PriorityAction.ActivateManaAbility(card, again));
            game.Alice.ManaPool.Counts.Should().Be(ManaCounts.Of(mana), $"{name} is tapped: no ability of it with {{T}} in its cost adds mana");
        }

        // Nothing the card does not print: when every "{T}: Add" line of the
        // card is the family's, these are all its free mana abilities.
        var otherTapLine = Records.Lines(row).Any(l => l.Line > 0
            && l.Text.Contains("{T}: Add", StringComparison.Ordinal) && Read(name, l.Line, l.Text) is null);
        using (var whole = new TestGame())
        {
            var free = Free(whole.Place(whole.Alice, name)).Select(a => a.ManaGenerated).ToList();
            if (!otherTapLine)
                free.Should().BeEquivalentTo(printed.Select(ManaCost.Parse), $"{name} taps for what it prints and nothing else");
        }

        await ACreatureThatJustArrived_CannotPay(row);
    }

    /// <summary>CR 302.6 — a creature's {T} ability cannot be activated unless
    /// it has been under its controller's control since their most recent turn
    /// began; haste lifts that (CR 702.10c). A land or an artifact that is no
    /// creature pays at once.</summary>
    private static async Task ACreatureThatJustArrived_CannotPay(CardEntity row)
    {
        // A permanent whose own text changes how it enters is that line's to prove.
        if ((row.OracleText ?? "").Contains("enters", StringComparison.Ordinal)) return;
        using var game = new TestGame();
        var card = (Permanent)game.Enter(game.Alice, row.Name);
        var ability = Free(card).First();
        var creature = row.TypeLine.Contains("Creature", StringComparison.Ordinal);
        var haste = row.ScryfallKeywords.Contains("Haste", StringComparer.OrdinalIgnoreCase);
        await game.ActAsync(game.Alice, new PriorityAction.ActivateManaAbility(card, ability));
        if (creature && !haste)
        {
            game.Alice.ManaPool.IsEmpty.Should().BeTrue($"{row.Name} came under its controller's control this turn (CR 302.6)");
            card.IsTapped.Should().BeFalse();
        }
        else
        {
            game.Alice.ManaPool.Counts.Should().Be(ManaCounts.Of(ability.ManaGenerated),
                $"{row.Name} pays {{T}} the turn it arrives ({(creature ? "haste, CR 702.10c" : "CR 302.6 is about creatures")})");
            card.IsTapped.Should().BeTrue();
        }
    }
}
