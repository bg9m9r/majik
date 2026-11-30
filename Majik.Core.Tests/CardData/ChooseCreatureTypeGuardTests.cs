using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Effects;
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
        ["Adaptive Automaton"] = "#4160",
        ["Banner of Kinship"] = "#4160",
        ["Cavern of Souls"] = "#4160",
        ["Metallic Mimic"] = "#4160",
        ["Patchwork Banner"] = "#4160",
        ["Pillar of Origins"] = "#4160",
        ["Secluded Courtyard"] = "#4160",
        ["Three Tree City"] = "#4160",
        ["Unclaimed Territory"] = "#4160",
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
    public void EveryCreatureType_IsOffered_IncludingTypesWithNoEnumValue()
    {
        CreatureTypes.All.Should().Contain(["Elf", "Human", "Assembly-Worker", "Phyrexian"]);
        CreatureTypes.All.Should().NotContain(["Forest", "Equipment", "Aura", "Ajani"], "only creature types (CR 205.3m)");
        CreatureTypes.All.Count(n => CreatureTypes.ToSubtype(n) is null).Should().BeGreaterThan(0,
            "types the enum lacks (#4128) are still offered; they match nothing until #4128 adds them");
    }
}
