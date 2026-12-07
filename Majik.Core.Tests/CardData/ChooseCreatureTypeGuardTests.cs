using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// #4142 — CR 614.12: every implemented card whose text says "choose a
/// creature type" as it enters is asked in a real game. Building the card the
/// way a game builds it must register a <see cref="ChooseCreatureTypeReplacement"/>
/// for it, unless it is on the known list below with its follow-up issue. The
/// list only shrinks: an entry that is now asked fails until it is removed.
/// </summary>
public sealed class ChooseCreatureTypeGuardTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    /// <summary>Implemented cards that still choose no type in a game.</summary>
    private static readonly Dictionary<string, string> Known = new(StringComparer.Ordinal)
    {
    };

    private static IEnumerable<string> CardsThatChooseACreatureType() =>
        Repo.Search(null, implementedOnly: true, limit: int.MaxValue)
            .Where(e => e.OracleText?.Contains("choose a creature type", StringComparison.OrdinalIgnoreCase) == true)
            .Select(e => e.Name)
            .OrderBy(n => n, StringComparer.Ordinal);

    private static bool AsksInAGame(string name)
    {
        var owner = new Player("Alice");
        var opponent = new Player("Bob");
        var services = GameServices.Scratch(() => new[] { owner, opponent });
        var card = DeckCardBuilder.Build(name, owner, Repo, services.Replacements, services.Effects,
            services.Triggers, services.Zones, services.EventBus,
            routeThroughNamedFactories: true, services: services);
        return services.Replacements.Registered<ZoneMoveIntent>()
            .OfType<ChooseCreatureTypeReplacement>()
            .Any(r => r.Applies(new ZoneMoveIntent(card, ZoneType.Hand, ZoneType.Battlefield, owner), Array.Empty<object>()));
    }

    [Fact]
    public void EveryImplementedCardThatChoosesACreatureType_IsAskedInAGame_OrIsKnown()
    {
        var notAsked = CardsThatChooseACreatureType().Where(n => !AsksInAGame(n)).ToList();

        notAsked.Except(Known.Keys).Should().BeEmpty(
            "a card that says \"choose a creature type\" asks its controller as it enters (CR 614.12); list it in Known with an issue only if it cannot yet");
        Known.Keys.Except(notAsked).Should().BeEmpty("a Known card that is now asked leaves the list (shrink-only)");
    }

    [Fact]
    public void EveryCreatureType_IsOffered_AndHasAnEnumValue()
    {
        CreatureTypes.All.Should().Contain(["Elf", "Human", "Assembly-Worker", "Phyrexian"]);
        CreatureTypes.All.Should().NotContain(["Forest", "Equipment", "Aura", "Ajani"], "only creature types (CR 205.3m)");
        CreatureTypes.All.Where(n => CreatureTypes.ToSubtype(n) is null).Should().BeEmpty(
            "every printed creature type has a CardSubtype value (#4128), so choosing any of them matches the cards that print it");
        CreatureTypes.All.Should().Contain("Mole");
    }

    private static Majik.Core.Cards.ICard Put(Player p, string name, ZoneType zone)
    {
        var services = GameServices.Scratch(() => new[] { p });
        var card = DeckCardBuilder.Build(name, p, Repo, services.Replacements, services.Effects,
            services.Triggers, services.Zones, services.EventBus, routeThroughNamedFactories: true, services: services);
        (zone switch { ZoneType.Battlefield => p.Zones.Battlefield, ZoneType.Library => p.Zones.Library, _ => p.Zones.Hand }).AddCard(card);
        card.SetZone(zone);
        return card;
    }

    // The bot's pick (the first ranked type): for a choice that hurts, the
    // opponents' most common creature type on the battlefield; otherwise the
    // chooser's own most common, on the battlefield and in hand.
    [Fact]
    public void Ranked_Hostile_PutsTheOpponentsMostCommonTypeFirst_Friendly_TheChoosersOwn()
    {
        var alice = new Player("Alice");
        var bob = new Player("Bob");
        Put(alice, "Grizzly Bears", ZoneType.Battlefield);
        Put(alice, "Grizzly Bears", ZoneType.Battlefield);
        Put(alice, "Grizzly Bears", ZoneType.Hand);
        Put(bob, "Llanowar Elves", ZoneType.Battlefield);
        Put(bob, "Elvish Mystic", ZoneType.Battlefield);
        Put(bob, "Grizzly Bears", ZoneType.Battlefield);
        var players = new[] { alice, bob };

        CreatureTypes.Ranked(alice, players, againstOpponents: true).Take(3).Should().Equal(["Druid", "Elf", "Bear"],
            "Bob has two Elf Druids and one Bear (ties alphabetical)");
        CreatureTypes.Ranked(alice, players, againstOpponents: false)[0].Should().Be("Bear", "Alice's own creatures are Bears");
        CreatureTypes.Ranked(bob, players, againstOpponents: true)[0].Should().Be("Bear", "Alice's creatures, for Bob");
        CreatureTypes.Ranked(alice, players, againstOpponents: true).Should().BeEquivalentTo(CreatureTypes.All,
            "every type is still offered, only the order changes");
    }

    // A turn-one Cavern of Souls with no creature drawn yet: the bot names the
    // type most common in its deck (its library), not the first alphabetically.
    [Fact]
    public void Ranked_Friendly_CountsTheChoosersDeck_WhenNoCreatureIsInHandOrPlay()
    {
        var alice = new Player("Alice");
        var bob = new Player("Bob");
        Put(alice, "Llanowar Elves", ZoneType.Hand);
        foreach (var _ in Enumerable.Range(0, 3)) Put(alice, "Grizzly Bears", ZoneType.Library);

        CreatureTypes.Ranked(alice, new[] { alice, bob }, againstOpponents: false)[0].Should().Be("Bear",
            "three Bears in the library outnumber one Elf in hand");
    }

    [Fact]
    public void ATwoWordCreatureType_IsOneType()
    {
        CreatureTypes.Subtypes(" Time Lord Rogue").Should().BeEquivalentTo(["Time Lord", "Rogue"]);
        CreatureTypes.Subtypes(" Elf Druid").Should().BeEquivalentTo(["Elf", "Druid"]);
    }

    [Fact]
    public void ATypeNoCardCarriesYet_IsMarkedOnItsLabel()
    {
        new CreatureTypeOption("Elf").ToString().Should().Be("Elf");
        const string missing = "Gobbledygook"; // a type no card prints, so no enum value
        new CreatureTypeOption(missing).ToString().Should().Be(missing + CreatureTypeOption.NoCardMarker);
    }
}
