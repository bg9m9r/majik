using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.ValueObjects;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// #4766 — a card's colour identity is the seed's <c>colorIdentity</c>
/// (<see cref="CardEntity.Identity"/>). This recomputes it by rule (CR 903.4
/// to 903.4e, with the basic land types of CR 903.5d) for every row of the
/// pool and for the cases the rule lists, and fails on a difference, so a seed
/// error cannot pass unnoticed into the Commander deck check.
/// </summary>
[Trait("Category", "Guard")]
public class ColorIdentityByRuleTests
{
    private static readonly ICardRepository Cards = EmbeddedCardRepository.Shared;

    [Fact]
    public void EveryRowOfThePool_HasTheIdentityTheRuleGives()
    {
        var pool = Cards.Search(null, implementedOnly: false, limit: int.MaxValue);
        pool.Count.Should().BeGreaterThan(20_000);

        var different = pool
            .Where(c => !IsMeldedBack(c) && c.Identity != ByRule(c))
            .Select(c => $"{c.Name}: seed {c.Identity.Symbols()}, by rule {ByRule(c).Symbols()}")
            .ToList();

        different.Should().BeEmpty();
    }

    [Theory]
    // CR 903.4: mana symbols in the mana cost.
    [InlineData("Lightning Bolt", ColorSet.Red)]
    [InlineData("Omnath, Locus of Creation", ColorSet.Red | ColorSet.Green | ColorSet.White | ColorSet.Blue)]
    // A hybrid symbol is both of its colours; a Phyrexian symbol has its colour.
    [InlineData("Kitchen Finks", ColorSet.Green | ColorSet.White)]
    [InlineData("Boros Reckoner", ColorSet.Red | ColorSet.White)]
    [InlineData("Dismember", ColorSet.Black)]
    // Mana symbols in the rules text.
    [InlineData("Noble Hierarch", ColorSet.Green | ColorSet.White | ColorSet.Blue)]
    [InlineData("Memnarch", ColorSet.Blue)]
    [InlineData("Kenrith, the Returned King",
        ColorSet.White | ColorSet.Blue | ColorSet.Black | ColorSet.Red | ColorSet.Green)]
    // CR 903.4c: reminder text is ignored (extort's {W/B}).
    [InlineData("Blind Obedience", ColorSet.White)]
    [InlineData("Crypt Ghast", ColorSet.Black)]
    // CR 903.4: a colour indicator; a card with no mana cost.
    [InlineData("Dryad Arbor", ColorSet.Green)]
    [InlineData("Ancestral Vision", ColorSet.Blue)]
    [InlineData("Pact of Negation", ColorSet.Blue)]
    // CR 903.4d: the back face, by its indicator.
    [InlineData("Archangel Avacyn // Avacyn, the Purifier", ColorSet.White | ColorSet.Red)]
    // CR 903.4e: an adventure.
    [InlineData("Callous Sell-Sword // Burn Together", ColorSet.Black | ColorSet.Red)]
    // CR 903.5d: basic land types.
    [InlineData("Forest", ColorSet.Green)]
    [InlineData("Stomping Ground", ColorSet.Red | ColorSet.Green)]
    // A card whose own text keeps its defined colours out of its identity.
    [InlineData("Fallaji Wayfarer", ColorSet.Green)]
    // Colourless.
    [InlineData("Wastes", ColorSet.Colorless)]
    [InlineData("Emrakul, the Aeons Torn", ColorSet.Colorless)]
    public void ACardOfEachCaseTheRuleLists(string name, ColorSet expected)
    {
        var card = Cards.GetByName(name)!;

        ByRule(card).Should().Be(expected, "the rule");
        card.Identity.Should().Be(expected, "the seed");
    }

    [Fact]
    public void TheRuleItself_OnRowsThePoolCannotShow()
    {
        // A devoid card is colourless and keeps the identity of its cost.
        ByRule(new CardEntity { ManaCost = "{2}{R}", OracleText = "Devoid (This card has no color.)" })
            .Should().Be(ColorSet.Red);
        // Reminder text alone gives nothing.
        ByRule(new CardEntity { ManaCost = "{2}", OracleText = "Extort (You may pay {W/B}.)" })
            .Should().Be(ColorSet.Colorless);
        // Each face counts.
        ByRule(new CardEntity
        {
            ManaCost = "{G}",
            Faces = [new("Front", "{G}", "Creature — Elf"), new("Back", "{1}{U}", "Instant — Adventure", "{B}: Draw.")],
        }).Should().Be(ColorSet.Green | ColorSet.Blue | ColorSet.Black);
    }

    [Fact]
    public void TheEntityReadsItsIdentityOnceFromTheSeedValue()
    {
        new CardEntity().Identity.Should().Be(ColorSet.Colorless);
        new CardEntity { ColorIdentity = "[\"R\",\"W\"]" }.Identity.Should().Be(ColorSet.Red | ColorSet.White);
        (ColorSet.Red | ColorSet.White).Symbols().Should().Be("{W}{R}");
        ColorSet.Red.IsWithin(ColorSet.Red | ColorSet.Green).Should().BeTrue();
        (ColorSet.Red | ColorSet.Blue).IsWithin(ColorSet.Red | ColorSet.Green).Should().BeFalse();
    }

    /// <summary>The back of a meld pair (CR 712.5) is a row of the seed but
    /// never a card of a deck; it has no cost or indicator of its own and the
    /// seed gives it the identity of its two fronts.</summary>
    private static bool IsMeldedBack(CardEntity card) => card.Layout == "meld" && card.ManaCost is null;

    // ----- CR 903.4, written out -----

    private static ColorSet ByRule(CardEntity card)
    {
        var set = Part(card.ManaCost, card.OracleText, ColorSets.Parse(card.Colors), card.TypeLine);
        foreach (var face in card.Faces)
        {
            set |= Part(face.ManaCost, face.OracleText, ColorSets.Of(face.Colors), face.TypeLine);
        }
        return set;
    }

    /// <param name="colors">The card's colours: those of its cost, of a
    /// colour indicator and of a characteristic-defining ability (CR 903.4).</param>
    private static ColorSet Part(string? manaCost, string? text, ColorSet colors, string? typeLine)
    {
        var rules = Reminder.Replace(text ?? "", "");
        // Card text overrides the rule (CR 101.1): its defined colours then add nothing.
        if (rules.Contains("This ability doesn't affect its color identity", StringComparison.Ordinal))
        {
            colors = ColorSet.Colorless;
        }
        return Symbols(manaCost) | Symbols(rules) | colors | BasicLandTypes(typeLine);
    }

    private static ColorSet Symbols(string? text)
    {
        var set = ColorSet.Colorless;
        foreach (Match symbol in Symbol.Matches(text ?? ""))
        {
            // {W}, {W/U}, {2/W}, {G/P}: every part that is a colour letter.
            foreach (var part in symbol.Groups[1].Value.Split('/'))
            {
                if (part.Length == 1) set |= ColorSets.OfLetter(part[0]);
            }
        }
        return set;
    }

    private static ColorSet BasicLandTypes(string? typeLine)
    {
        var set = ColorSet.Colorless;
        foreach (var face in (typeLine ?? "").Split("//"))
        {
            var halves = face.Split('—', 2);
            if (halves.Length < 2 || !halves[0].Contains("Land", StringComparison.Ordinal)) continue;
            foreach (var subtype in halves[1].Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                set |= subtype switch
                {
                    "Plains" => ColorSet.White,
                    "Island" => ColorSet.Blue,
                    "Swamp" => ColorSet.Black,
                    "Mountain" => ColorSet.Red,
                    "Forest" => ColorSet.Green,
                    _ => ColorSet.Colorless,
                };
            }
        }
        return set;
    }

    private static readonly Regex Symbol = new(@"\{([^}]+)\}", RegexOptions.Compiled);
    private static readonly Regex Reminder = new(@"\([^)]*\)", RegexOptions.Compiled);
}
