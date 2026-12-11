using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Tests.NodePilot;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.CardText;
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
[PlaysFamily("tap-for-mana")]
public sealed class TapForManaLinesInAGameTests
{
    /// <summary>Cards whose line does not hold yet, sorted by name, each value
    /// starting with its open item. They are not claimed.</summary>
    public static readonly IReadOnlyDictionary<string, string> NotYet = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Mirrex"] = "#4954 a game builds it with no \"{T}: Add {C}.\" ability",
        ["Nightshade Dryad"] = "#5392 a game builds it with neither of its mana abilities",
        ["Spire of Industry"] = "#4954 a game builds it with no \"{T}: Add {C}.\" ability",
    };

    /// <summary>The family: the reader and the render are the engine's.</summary>
    public static readonly WholeLineFamily Family = FamilyRegistry.LineFamily("tap-for-mana");

    public static TheoryData<string> Cards() => Family.Cards();

    /// <summary>The mana of each choice a line prints, as a mana string: "G"; "B", "G", "U"; "CC"; the five
    /// colours for "any color".</summary>
    private static IReadOnlyList<string> Options(FoundLine line) => TapForManaFamily.OptionsOf(line.Parameters);

    /// <summary>The lines before a creature's first LEVEL band (CR 711.2): a line
    /// under a band is the creature's only while it has the levels, so a
    /// level-0 game does not have it. The leveler's own test proves those.</summary>
    private static bool Plays(CardEntity card, PrintedLine line) =>
        PrintedLines.Of(card).TakeWhile(l => !LevelBand.IsMatch(l.RecordText)).Any(l => l.Number == line.Number);

    private static readonly Regex LevelBand = new(@"LEVEL \d", RegexOptions.CultureInvariant);

    /// <summary>The mana abilities of a permanent whose whole cost is {T} and
    /// whose mana is fixed and unrestricted: what a family line builds.</summary>
    private static List<ManaAbility> Free(ICard card) =>
        card.Abilities.OfType<ManaAbility>()
            .Where(a => a.ExtraCost is null && !a.HasAdditionalCost && a.SpendRestriction is null && !a.IsDynamic)
            .ToList();

    [Theory]
    [MemberData(nameof(Cards))]
    [ProvesFamily("line.tap-for-mana", Scenario.Baseline)]
    public Task EveryTapForManaLine_AddsExactlyThePrintedMana_AndTapsItsPermanent(string name) => Plays(name, Variant.Plain);

    /// <summary>The family's games of one card, under a generated scenario.</summary>
    internal static async Task Plays(string name, Variant variant)
    {
        var row = EmbeddedCardRepository.Shared.GetByName(name)!;
        var printed = Family.LinesOf(name).SelectMany(Options).ToList();
        printed.Should().OnlyHaveUniqueItems($"{name} prints each choice once");
        var snow = IsSnow(row);

        foreach (var option in printed)
        {
            using var game = Table.New(variant);
            var table = Table.Of(game);
            var you = table.You;
            var card = table.Put(name);
            OtherLines.Answer(game, row, you, table.Foe);
            var mana = ManaCost.Parse(option);
            var ability = Free(card).Where(a => a.ManaGenerated == mana).ToList();
            ability.Should().ContainSingle($"{name} prints \"{{T}}: Add\" with {option} once");

            (await game.ActAsync(you, new PriorityAction.ActivateManaAbility(card, ability[0])))
                .Should().BeTrue($"{name} taps for {option}");

            you.ManaPool.Counts.Should().Be(ManaCounts.Of(mana, snow), $"{name} adds exactly {option} (CR 605.1a, 106.4)");
            card.IsTapped.Should().BeTrue("{T} is the cost (CR 107.5)");
            card.Zone.Should().Be(ZoneType.Battlefield);
            game.Services.Stack.GetAll().Where(o => o is not ITriggeredAbility)
                .Should().BeEmpty("a mana ability does not use the stack (CR 605.3b)");
            foreach (var other in game.Players.Where(p => !ReferenceEquals(p, you)))
                other.ManaPool.IsEmpty.Should().BeTrue("only its controller gets the mana (CR 109.5)");
            game.Players.Should().OnlyContain(p => p.LifeTotal == 20, "the line costs and does nothing else");

            // Tapped, it pays {T} for nothing more (CR 107.5, 602.5b). The game
            // drops such an activation without a word: the pool says so.
            foreach (var again in card.Abilities.OfType<IManaAbility>().ToList())
                await game.ActAsync(you, new PriorityAction.ActivateManaAbility(card, again));
            you.ManaPool.Counts.Should().Be(ManaCounts.Of(mana, snow), $"{name} is tapped: no ability of it with {{T}} in its cost adds mana");
        }

        // Nothing the card does not print: when every "{T}: Add" line of the
        // card is the family's, these are all its free mana abilities.
        var otherTapLine = Records.Lines(row).Any(l => l.Line > 0
            && l.Text.Contains("{T}: Add", StringComparison.Ordinal) && !Family.Reads(row, l.Text));
        using (var whole = Table.New(variant))
        {
            var free = Free(Table.Of(whole).Put(name)).Select(a => a.ManaGenerated).ToList();
            if (!otherTapLine)
                free.Should().BeEquivalentTo(printed.Select(ManaCost.Parse), $"{name} taps for what it prints and nothing else");
        }

        await ACreatureThatJustArrived_CannotPay(row, variant);
    }

    /// <summary>CR 107.4h — a snow permanent's mana is snow mana.</summary>
    private static bool IsSnow(CardEntity row) => row.TypeLine.StartsWith("Snow ", StringComparison.Ordinal)
        || row.TypeLine.Contains(" Snow ", StringComparison.Ordinal);

    /// <summary>CR 302.6 — a creature's {T} ability cannot be activated unless
    /// it has been under its controller's control since their most recent turn
    /// began; haste lifts that (CR 702.10c). A land or an artifact that is no
    /// creature pays at once.</summary>
    private static async Task ACreatureThatJustArrived_CannotPay(CardEntity row, Variant variant)
    {
        // A permanent whose own text changes how it enters is that line's to prove.
        if ((row.OracleText ?? "").Contains("enters", StringComparison.Ordinal)) return;
        using var game = Table.New(variant);
        var table = Table.Of(game);
        var you = table.You;
        // Cast or entering for a card of your own; taken or copied now under those scenarios.
        var card = variant is Variant.ControlChange or Variant.Copy ? table.Arrive(row.Name) : (Permanent)game.Enter(you, row.Name);
        var ability = Free(card).First();
        var creature = row.TypeLine.Contains("Creature", StringComparison.Ordinal);
        var haste = row.ScryfallKeywords.Contains("Haste", StringComparer.OrdinalIgnoreCase);
        await game.ActAsync(you, new PriorityAction.ActivateManaAbility(card, ability));
        if (creature && !haste)
        {
            you.ManaPool.IsEmpty.Should().BeTrue($"{row.Name} came under its controller's control this turn (CR 302.6)");
            card.IsTapped.Should().BeFalse();
        }
        else
        {
            you.ManaPool.Counts.Should().Be(ManaCounts.Of(ability.ManaGenerated, IsSnow(row)),
                $"{row.Name} pays {{T}} the turn it arrives ({(creature ? "haste, CR 702.10c" : "CR 302.6 is about creatures")})");
            card.IsTapped.Should().BeTrue();
        }
    }
}
