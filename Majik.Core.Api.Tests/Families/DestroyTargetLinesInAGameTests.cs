using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// majik.project#124 — the family of an instant's or sorcery's printed line
/// that is wholly "Destroy target [kinds of permanent]." (CR 701.8), where the
/// kinds are card types only: "creature", "artifact or enchantment",
/// "artifact, enchantment, or planeswalker", "permanent", "nonland
/// permanent". Every card with a definition that prints the line is cast in
/// a real game at a permanent of each card type: one of a printed kind is
/// destroyed, whoever controls it; one of another kind is no target; an
/// indestructible one is a target and stays (CR 702.12b). A line with any
/// other condition ("nonblack", "with flying", "tapped") is not read. The
/// citation is <c>family:destroy-target(artifact or enchantment)</c>.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class DestroyTargetLinesInAGameTests
{
    public static readonly IReadOnlyDictionary<string, string> NotYet = new Dictionary<string, string>(StringComparer.Ordinal)
    {
    };

    public static readonly LineFamily Family = new("destroy-target", Read, NotYet);

    private static readonly string[] Types = ["artifact", "creature", "enchantment", "land", "planeswalker"];

    /// <summary>The card types a permanent of the line may have, in printed
    /// order and joined by " or "; null when the line is not the family's.</summary>
    public static string? Read(CardEntity row, string text)
    {
        if (!SpellLines.IsInstantOrSorcery(row)) return null;
        var m = Regex.Match(text, @"^Destroy target ([a-z, ]+)\.$", RegexOptions.CultureInvariant);
        if (!m.Success) return null;
        var kinds = Kinds(m.Groups[1].Value);
        return kinds is null ? null : string.Join(" or ", kinds);
    }

    private static IReadOnlyList<string>? Kinds(string phrase)
    {
        if (phrase == "permanent") return Types;
        if (phrase == "nonland permanent") return Types.Where(t => t != "land").ToList();
        var parts = phrase.Replace(", or ", ", ", StringComparison.Ordinal).Replace(" or ", ", ", StringComparison.Ordinal).Split(", ");
        return parts.All(Types.Contains) && parts.Distinct().Count() == parts.Length ? parts : null;
    }

    /// <summary>A permanent of exactly one card type each.</summary>
    private static readonly Dictionary<string, string> Example = new()
    {
        ["artifact"] = "Lotus Petal", ["creature"] = "Grizzly Bears", ["enchantment"] = "Seal of Fire",
        ["land"] = "Forest", ["planeswalker"] = "Karn Liberated",
    };

    public static TheoryData<string> Cards() => Family.Cards();

    [Theory]
    [MemberData(nameof(Cards))]
    [ExpectsRefusedAnswer(typeof(Majik.Core.Decisions.ChooseTargets))]
    public async Task EveryDestroyTargetLine_DestroysAPermanentOfAPrintedKind_AndTargetsNoOther(string name)
    {
        var row = EmbeddedCardRepository.Shared.GetByName(name)!;
        var line = Family.LinesOf(name).Should().ContainSingle($"{name} prints the line once").Subject;
        var kinds = line.Parameters.Split(" or ");

        foreach (var type in Types)
        {
            // An opponent's permanent, and the caster's own ("target", not "you don't control").
            foreach (var own in new[] { false, true })
            {
                using var game = new TestGame();
                var card = SpellLines.InHandWithItsMana(game, row);
                var controller = own ? game.Alice : game.Bob;
                var target = await Arrive(game, controller, Example[type]);
                var others = Types.Where(t => t != type && t != "planeswalker")
                    .Select(t => (Permanent)game.Place(game.Bob, Example[t])).ToList();
                var cast = await game.CastAsync(game.Alice, card, target);
                if (kinds.Contains(type))
                {
                    cast.Should().BeTrue($"{Example[type]} is {type}: {name} targets it ({CardImplementation.RefusalOf(card)?.Reason})");
                    await game.ResolveAsync();
                    target.Zone.Should().Be(ZoneType.Graveyard, $"{name} destroys the {type} it targets (CR 701.8a)");
                    target.Owner.Should().Be(controller);
                    SpellLines.HasResolved(game, card, row);
                }
                else
                {
                    SpellLines.WasRefused(game, card, cast, $"{Example[type]} is {type}, which {name} does not print: it is no target (CR 115.1)");
                    target.Zone.Should().Be(ZoneType.Battlefield);
                }
                others.Should().OnlyContain(o => o.Zone == ZoneType.Battlefield, "only the target is destroyed");
                (game.Alice.LifeTotal, game.Bob.LifeTotal).Should().Be((20, 20));
            }
        }

        // Indestructible: a legal target that is not destroyed (CR 702.12b).
        var lasting = kinds.Contains("artifact") || kinds.Contains("land") ? "Darksteel Citadel"
            : kinds.Contains("creature") ? "Darksteel Myr" : null;
        if (lasting is not null)
        {
            using var game = new TestGame();
            var card = SpellLines.InHandWithItsMana(game, row);
            var target = (Permanent)game.Place(game.Bob, lasting);
            (await game.CastAsync(game.Alice, card, target)).Should().BeTrue($"{lasting} is a legal target");
            await game.ResolveAsync();
            target.Zone.Should().Be(ZoneType.Battlefield, $"{lasting} is indestructible: \"destroy\" does not destroy it (CR 702.12b)");
            SpellLines.HasResolved(game, card, row);
        }
    }

    /// <summary>The permanent on the battlefield; a planeswalker enters, so it has its loyalty.</summary>
    private static async Task<Permanent> Arrive(TestGame game, Majik.Core.Players.Player controller, string name) =>
        EmbeddedCardRepository.Shared.GetByName(name)!.TypeLine.Contains("Planeswalker", StringComparison.Ordinal)
            ? (Permanent)await game.EnterAsync(controller, name)
            : (Permanent)game.Place(controller, name);
}
