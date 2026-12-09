using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4432 — CR 604.3, 208.2a, 613.4a: a characteristic-defining ability that
/// sets power and toughness works in every zone, in a real game, on a card the
/// deck path built. The class is every implemented card whose printed power or
/// toughness has a star; a new one fails here until it is given a row.
/// </summary>
[Trait("Category", "Guard")]
public sealed class CharacteristicDefiningPowerToughnessInAGameTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    // The position every card of the class is measured in.
    //   Alice: five basic lands (domain 5); Grizzly Bears, Ornithopter and
    //          Wurmcoil Engine (mana value 6) on the battlefield; Lightning Bolt,
    //          Divination and Grizzly Bears in the graveyard; Opt in exile.
    //   Bob:   Mountain, Mishra's Bauble and Grizzly Bears in the graveyard.
    //   Life:  Alice 15, Bob 12.
    private static readonly string[] AliceBattlefield =
        { "Plains", "Island", "Swamp", "Mountain", "Forest", "Grizzly Bears", "Ornithopter", "Wurmcoil Engine" };
    private static readonly string[] AliceGraveyard = { "Lightning Bolt", "Divination", "Grizzly Bears" };
    private static readonly string[] BobGraveyard = { "Mountain", "Mishra's Bauble", "Grizzly Bears" };

    /// <summary>Expected size on the battlefield, in hand and in the graveyard
    /// (each time the card is the only one of the class in the game, so a card
    /// that counts permanents counts itself on the battlefield only, and one
    /// that counts graveyard cards counts itself in the graveyard only).</summary>
    private static readonly IReadOnlyDictionary<string, ((int, int)? Battlefield, (int, int) Hand, (int, int) Graveyard)> Class =
        new Dictionary<string, ((int, int)?, (int, int), (int, int))>(StringComparer.Ordinal)
        {
            ["Adeline, Resplendent Cathar"] = ((4, 4), (3, 4), (3, 4)),
            ["Allosaurus Rider"] = ((6, 6), (6, 6), (6, 6)),
            ["Burrowguard Mentor"] = ((4, 4), (3, 3), (3, 3)),
            ["Crackling Drake"] = ((3, 4), (3, 4), (3, 4)),
            ["Cultivator Colossus"] = ((5, 5), (5, 5), (5, 5)),
            ["Enigma Drake"] = ((2, 4), (2, 4), (2, 4)),
            ["Karn, Legacy Reforged"] = ((6, 6), (6, 6), (6, 6)),
            // A Vehicle: no size on the battlefield until it is a creature (CR 208.3).
            ["Lumbering Worldwagon"] = (null, (5, 4), (5, 4)),
            ["Lumra, Bellow of the Woods"] = ((5, 5), (5, 5), (5, 5)),
            ["Master of Etherium"] = ((3, 3), (2, 2), (2, 2)),
            ["Mortivore"] = ((2, 2), (2, 2), (3, 3)),
            ["Necrogoyf"] = ((2, 4), (2, 4), (3, 4)),
            ["Nethergoyf"] = ((3, 4), (3, 4), (3, 4)),
            ["Nighthawk Scavenger"] = ((4, 3), (4, 3), (4, 3)),
            ["Nishoba Brawler"] = ((5, 3), (5, 3), (5, 3)),
            ["Scourge of the Skyclaves"] = ((5, 5), (5, 5), (5, 5)),
            ["Tarmogoyf"] = ((5, 6), (5, 6), (5, 6)),
            ["Territorial Kavu"] = ((5, 5), (5, 5), (5, 5)),
            ["Vile Aggregate"] = ((3, 5), (2, 5), (2, 5)),
        };

    public static IEnumerable<object[]> Cards() => Class.Keys.Order(StringComparer.Ordinal).Select(k => new object[] { k });

    [Fact]
    public void TheTable_IsEveryImplementedCardWithAStarInItsPrintedSize()
    {
        var star = ImplementedCardNames.All
            .Select(n => Repo.GetByName(n))
            .Where(e => e is not null && ((e.Power?.Contains('*') ?? false) || (e.Toughness?.Contains('*') ?? false)))
            .Select(e => e!.Name)
            .Distinct(StringComparer.Ordinal);
        Class.Keys.Should().BeEquivalentTo(star, "each such card needs a row proving its ability runs in a real game");
    }

    [Theory]
    [MemberData(nameof(Cards))]
    public async Task OnTheBattlefield_ItsSizeIsWhatItsAbilitySays(string name)
    {
        var t = Table(battlefield: [name]);
        var card = t.In(t.Alice, ZoneType.Battlefield, name);
        var seen = await SeenAtFirstMain(t, card);
        seen.Should().Be(Class[name].Battlefield);
        t.Problems.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(Cards))]
    public async Task InHand_ItsSizeIsWhatItsAbilitySays(string name)
    {
        var t = Table(hand: [name]);
        var card = t.In(t.Alice, ZoneType.Hand, name);
        (await SeenAtFirstMain(t, card)).Should().Be(Class[name].Hand, "CR 604.3 — in every zone");
    }

    [Theory]
    [MemberData(nameof(Cards))]
    public async Task InTheGraveyard_ItsSizeIsWhatItsAbilitySays(string name)
    {
        var t = Table(graveyard: [name]);
        var card = t.In(t.Alice, ZoneType.Graveyard, name);
        (await SeenAtFirstMain(t, card)).Should().Be(Class[name].Graveyard, "CR 604.3 — in every zone");
    }

    private static LiveTable Table(string[]? hand = null, string[]? battlefield = null, string[]? graveyard = null)
    {
        var t = LiveTable.Create(
            new Seat(Hand: hand, Battlefield: AliceBattlefield.Concat(battlefield ?? []).ToArray(),
                Graveyard: AliceGraveyard.Concat(graveyard ?? []).ToArray(), Library: ["Opt"]),
            new Seat(Graveyard: BobGraveyard));
        var opt = t.In(t.Alice, ZoneType.Library, "Opt");
        t.Alice.Zones.Library.RemoveCard(opt);
        StartingPosition.Put(t.Facade, t.Alice, opt, ZoneType.Exile);
        t.Alice.LoseLife(5);
        t.Bob.LoseLife(8);
        return t;
    }

    /// <summary>The card's size as Alice's client is shown it at her first main phase.</summary>
    private static async Task<(int, int)?> SeenAtFirstMain(LiveTable t, ICard card)
    {
        (int, int)? seen = null;
        await t.RunAsync(t.InMain(() =>
        {
            seen = Shown(t, card);
            return null;
        }), maxTurns: 1);
        return seen;
    }

    internal static (int, int)? Shown(LiveTable t, ICard card)
    {
        var state = t.Facade.GetStateFor(t.Alice.Id)!;
        var dto = state.Players
            .SelectMany(p => p.Battlefield.Cards.Concat(p.Hand.Cards).Concat(p.Graveyard.Cards).Concat(p.Exile.Cards))
            .FirstOrDefault(c => c.InstanceId == card.InstanceId);
        return dto is { Power: { } power, Toughness: { } toughness } ? (power, toughness) : null;
    }
}
