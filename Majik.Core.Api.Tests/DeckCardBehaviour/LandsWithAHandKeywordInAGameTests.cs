using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using Validates = Majik.Core.Api.Tests.DeckValidation.ValidatesAttribute;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4863 — the lines beside the hand keyword (cycling, transmute) of the
/// lands that print one, each in a real game: the land enters tapped
/// (CR 614.1c), taps for the mana its line names (CR 605.1a), and a
/// Landscape, sacrificed, finds a basic land of one of its three types
/// (CR 701.23). The keyword line itself is proved by its family
/// (<c>ZoneKeywordLinesInAGameTests</c>), so these lands' records are whole.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class LandsWithAHandKeywordInAGameTests
{
    private static Task<bool> Tap(TestGame game, Player player, ICard land, IManaAbility ability) =>
        game.ActAsync(player, new PriorityAction.ActivateManaAbility(land, ability));

    private static int Of(ManaPool pool, char colour) => colour switch
    {
        'W' => pool.White, 'U' => pool.Blue, 'B' => pool.Black, 'R' => pool.Red, 'G' => pool.Green,
        _ => throw new ArgumentOutOfRangeException(nameof(colour)),
    };

    /// <summary>The control for "enters tapped": a land that does not say so
    /// is played untapped in the same game.</summary>
    [Fact]
    public async Task ABasicLand_PlayedTheSameWay_EntersUntapped()
    {
        using var game = new TestGame();
        var forest = game.Place(game.Alice, "Forest", ZoneType.Hand);
        game.SetTurn(game.Alice);

        (await game.ActAsync(game.Alice, new PriorityAction.PlayLand(forest))).Should().BeTrue();

        forest.Zone.Should().Be(ZoneType.Battlefield);
        ((Permanent)forest).IsTapped.Should().BeFalse();
    }

    /// <summary>
    /// "This land enters tapped." and "{T}: Add {X}.": played from the hand
    /// the land is tapped; one that was already there taps for exactly one
    /// mana of the colour its line names, and has no other mana ability.
    /// </summary>
    [Theory]
    [InlineData("Barren Moor", 'B')]
    [InlineData("Forgotten Cave", 'R')]
    [InlineData("Lonely Sandbar", 'U')]
    [InlineData("Secluded Steppe", 'W')]
    [InlineData("Tranquil Thicket", 'G')]
    [InlineData("Desert of the Fervent", 'R')]
    [InlineData("Desert of the Glorified", 'B')]
    [InlineData("Desert of the Indomitable", 'G')]
    [InlineData("Desert of the Mindful", 'U')]
    [InlineData("Desert of the True", 'W')]
    [InlineData("Tolaria West", 'U')]
    [Validates("Barren Moor", 1), Validates("Barren Moor", 2)]
    [Validates("Forgotten Cave", 1), Validates("Forgotten Cave", 2)]
    [Validates("Lonely Sandbar", 1), Validates("Lonely Sandbar", 2)]
    [Validates("Secluded Steppe", 1), Validates("Secluded Steppe", 2)]
    [Validates("Tranquil Thicket", 1), Validates("Tranquil Thicket", 2)]
    [Validates("Desert of the Fervent", 1), Validates("Desert of the Fervent", 2)]
    [Validates("Desert of the Glorified", 1), Validates("Desert of the Glorified", 2)]
    [Validates("Desert of the Indomitable", 1), Validates("Desert of the Indomitable", 2)]
    [Validates("Desert of the Mindful", 1), Validates("Desert of the Mindful", 2)]
    [Validates("Desert of the True", 1), Validates("Desert of the True", 2)]
    [Validates("Tolaria West", 1), Validates("Tolaria West", 2)]
    public async Task ALandWithAHandKeyword_EntersTapped_AndTapsForItsColour(string name, char colour)
    {
        using var game = new TestGame();
        var alice = game.Alice;
        var played = (Permanent)game.Place(alice, name, ZoneType.Hand);
        var onTheTable = (Permanent)game.Place(alice, name);
        game.SetTurn(alice);

        (await game.ActAsync(alice, new PriorityAction.PlayLand(played))).Should().BeTrue();
        played.Zone.Should().Be(ZoneType.Battlefield);
        played.IsTapped.Should().BeTrue("this land enters tapped (CR 614.1c)");

        onTheTable.IsTapped.Should().BeFalse("it was there before this turn");
        var mana = onTheTable.Abilities.OfType<IManaAbility>().Should().ContainSingle("the card prints one mana ability").Which;
        (await Tap(game, alice, onTheTable, mana)).Should().BeTrue();
        onTheTable.IsTapped.Should().BeTrue("{T} is the cost");
        alice.ManaPool.Total.Should().Be(1);
        Of(alice.ManaPool, colour).Should().Be(1, $"{{T}}: Add {{{colour}}}.");
    }

    /// <summary>
    /// "This land enters tapped." on a land with basic land types: played
    /// from the hand it is tapped. Its mana comes from its types
    /// (CR 305.6), one ability for each.
    /// </summary>
    [Theory]
    [InlineData("Canyon Slough", "BR")]
    [InlineData("Fetid Pools", "UB")]
    [InlineData("Irrigated Farmland", "WU")]
    [InlineData("Scattered Groves", "GW")]
    [InlineData("Sheltered Thicket", "RG")]
    [InlineData("Indatha Triome", "WBG")]
    [InlineData("Ketria Triome", "GUR")]
    [InlineData("Raugrin Triome", "URW")]
    [InlineData("Savai Triome", "RWB")]
    [InlineData("Zagoth Triome", "BGU")]
    [InlineData("Jetmir's Garden", "RGW")]
    [InlineData("Raffine's Tower", "WUB")]
    [InlineData("Spara's Headquarters", "GWU")]
    [InlineData("Xander's Lounge", "UBR")]
    [InlineData("Ziatora's Proving Ground", "BRG")]
    [Validates("Canyon Slough", 1)]
    [Validates("Fetid Pools", 1)]
    [Validates("Irrigated Farmland", 1)]
    [Validates("Scattered Groves", 1)]
    [Validates("Sheltered Thicket", 1)]
    [Validates("Indatha Triome", 1)]
    [Validates("Ketria Triome", 1)]
    [Validates("Raugrin Triome", 1)]
    [Validates("Savai Triome", 1)]
    [Validates("Zagoth Triome", 1)]
    [Validates("Jetmir's Garden", 1)]
    [Validates("Raffine's Tower", 1)]
    [Validates("Spara's Headquarters", 1)]
    [Validates("Xander's Lounge", 1)]
    [Validates("Ziatora's Proving Ground", 1)]
    public async Task ATypedLandWithCycling_EntersTapped_AndTapsForEachOfItsTypes(string name, string colours)
    {
        using var game = new TestGame();
        var alice = game.Alice;
        var played = (Permanent)game.Place(alice, name, ZoneType.Hand);
        game.SetTurn(alice);

        (await game.ActAsync(alice, new PriorityAction.PlayLand(played))).Should().BeTrue();
        played.Zone.Should().Be(ZoneType.Battlefield);
        played.IsTapped.Should().BeTrue("this land enters tapped (CR 614.1c)");

        // One land for each of its mana abilities, each there before this turn.
        var made = "";
        for (var i = 0; i < colours.Length; i++)
        {
            var land = (Permanent)game.Place(alice, name);
            var abilities = land.Abilities.OfType<IManaAbility>().ToList();
            abilities.Should().HaveCount(colours.Length, "one mana ability for each basic land type (CR 305.6)");
            var had = "WUBRG".ToDictionary(c => c, c => Of(alice.ManaPool, c));
            var total = alice.ManaPool.Total;

            (await Tap(game, alice, land, abilities[i])).Should().BeTrue();

            alice.ManaPool.Total.Should().Be(total + 1, "one mana for one tap");
            made += "WUBRG".Single(c => Of(alice.ManaPool, c) == had[c] + 1);
        }
        made.Should().BeEquivalentTo(colours, $"{name} taps for one mana of each of its types");
    }

    /// <summary>
    /// A Landscape: "{T}: Add {C}." makes one colourless mana, and
    /// "{T}, Sacrifice this land: Search your library for a basic [A], [B],
    /// or [C] card, put it onto the battlefield tapped, then shuffle." finds
    /// a basic land of each of the three types, puts it onto the battlefield
    /// tapped with the Landscape sacrificed as a cost, and finds nothing
    /// when the library holds only the other basic lands.
    /// </summary>
    [Theory]
    [InlineData("Bountiful Landscape", "Forest,Island,Mountain")]
    [InlineData("Contaminated Landscape", "Plains,Island,Swamp")]
    [InlineData("Deceptive Landscape", "Plains,Swamp,Forest")]
    [InlineData("Foreboding Landscape", "Swamp,Forest,Island")]
    [InlineData("Perilous Landscape", "Island,Mountain,Plains")]
    [InlineData("Seething Landscape", "Island,Swamp,Mountain")]
    [InlineData("Shattered Landscape", "Mountain,Plains,Swamp")]
    [InlineData("Sheltering Landscape", "Mountain,Forest,Plains")]
    [InlineData("Tranquil Landscape", "Forest,Plains,Island")]
    [InlineData("Twisted Landscape", "Swamp,Mountain,Forest")]
    [Validates("Bountiful Landscape", 1), Validates("Bountiful Landscape", 2)]
    [Validates("Contaminated Landscape", 1), Validates("Contaminated Landscape", 2)]
    [Validates("Deceptive Landscape", 1), Validates("Deceptive Landscape", 2)]
    [Validates("Foreboding Landscape", 1), Validates("Foreboding Landscape", 2)]
    [Validates("Perilous Landscape", 1), Validates("Perilous Landscape", 2)]
    [Validates("Seething Landscape", 1), Validates("Seething Landscape", 2)]
    [Validates("Shattered Landscape", 1), Validates("Shattered Landscape", 2)]
    [Validates("Sheltering Landscape", 1), Validates("Sheltering Landscape", 2)]
    [Validates("Tranquil Landscape", 1), Validates("Tranquil Landscape", 2)]
    [Validates("Twisted Landscape", 1), Validates("Twisted Landscape", 2)]
    public async Task ALandscape_TapsForColourless_AndSacrificedFindsABasicLandOfItsThreeTypes(string name, string printed)
    {
        var types = printed.Split(',');
        var others = new[] { "Plains", "Island", "Swamp", "Mountain", "Forest" }.Except(types).ToArray();
        others.Should().HaveCount(2);

        // {T}: Add {C}.
        using (var game = new TestGame())
        {
            var land = (Permanent)game.Place(game.Alice, name);
            var mana = land.Abilities.OfType<IManaAbility>().Should().ContainSingle().Which;
            (await Tap(game, game.Alice, land, mana)).Should().BeTrue();
            land.IsTapped.Should().BeTrue();
            game.Alice.ManaPool.Total.Should().Be(1);
            "WUBRG".Sum(c => Of(game.Alice.ManaPool, c)).Should().Be(0, "the mana is colourless");
        }

        // Each of the three types is found; a Wastes and the other two basic lands are not.
        foreach (var type in types)
        {
            using var game = new TestGame(alice: new(Deck: [others[0], "Wastes", type, others[1], "Grizzly Bears"]));
            var alice = game.Alice;
            var land = (Permanent)game.Place(alice, name);
            game.SetTurn(alice);

            (await game.ActivateAsync(alice, Search(land))).Should().BeTrue();
            land.Zone.Should().Be(ZoneType.Graveyard, "sacrificing the land is a cost (CR 602.2b)");
            await game.ResolveAsync();

            var found = alice.Zones.Battlefield.GetCards().Should().ContainSingle($"a basic {type} card is put onto the battlefield").Which;
            found.Name.Should().Be(type);
            ((Permanent)found).IsTapped.Should().BeTrue("it is put onto the battlefield tapped");
            alice.Zones.Library.GetCards().Select(c => c.Name).Should().BeEquivalentTo([others[0], "Wastes", others[1], "Grizzly Bears"]);
            alice.Zones.Hand.GetCards().Should().BeEmpty();
        }

        // Nor a land that has the types and is not basic: between them the two
        // Triomes have all five.
        using (var game = new TestGame(alice: new(Deck: [others[0], "Wastes", others[1], "Grizzly Bears", "Indatha Triome", "Ketria Triome"])))
        {
            var alice = game.Alice;
            var land = (Permanent)game.Place(alice, name);
            game.SetTurn(alice);

            (await game.ActivateAsync(alice, Search(land))).Should().BeTrue();
            await game.ResolveAsync();

            land.Zone.Should().Be(ZoneType.Graveyard);
            alice.Zones.Battlefield.GetCards().Should().BeEmpty($"no card in the library is a basic {printed.Replace(",", ", ")} card");
            alice.Zones.Library.GetCards().Should().HaveCount(6);
        }
    }

    /// <summary>The Landscape's ability on the battlefield that is no mana
    /// ability: its cycling works only from the hand.</summary>
    private static IActivatedAbility Search(Permanent land) =>
        land.Abilities.OfType<IActivatedAbility>().Single(a => a is not IManaAbility && ZoneKeywords.Of(a) is null);
}
