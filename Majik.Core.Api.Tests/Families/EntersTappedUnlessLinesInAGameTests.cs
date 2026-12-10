using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// majik.project#124 — the family of printed lines that are wholly "This land
/// enters tapped unless you control a [basic land type] or a [basic land
/// type]." (the check lands): a replacement effect of the land's own with a
/// condition read as it enters (CR 614.1c, 614.12). Every card with a
/// definition that prints the line is played in a real game: alone it enters
/// tapped; beside a land of either type it enters untapped, a basic land or
/// not (the condition asks for the land type, CR 205.3i, 305.6); a land of
/// that type an opponent controls does not count. The citation is
/// <c>family:enters-tapped-unless-you-control(Mountain or Plains)</c>.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class EntersTappedUnlessLinesInAGameTests
{
    public static readonly IReadOnlyDictionary<string, string> NotYet = new Dictionary<string, string>(StringComparer.Ordinal)
    {
    };

    public static readonly LineFamily Family = new("enters-tapped-unless-you-control", (_, text) => Read(text), NotYet);

    private static readonly Regex Shape = new(
        @"^This land enters tapped unless you control an? (Plains|Island|Swamp|Mountain|Forest) or an? (Plains|Island|Swamp|Mountain|Forest)\.$",
        RegexOptions.CultureInvariant);

    /// <summary>"Mountain or Plains" for the line; null for any other line.</summary>
    public static string? Read(string text) =>
        Shape.Match(text) is { Success: true } m && m.Groups[1].Value != m.Groups[2].Value
            ? $"{m.Groups[1].Value} or {m.Groups[2].Value}"
            : null;

    /// <summary>A land that is not basic and has the basic land type.</summary>
    private static readonly Dictionary<string, string> NonbasicWith = new()
    {
        ["Plains"] = "Temple Garden", ["Island"] = "Watery Grave", ["Swamp"] = "Watery Grave",
        ["Mountain"] = "Stomping Ground", ["Forest"] = "Temple Garden",
    };

    public static TheoryData<string> Cards() => Family.Cards();

    [Theory]
    [MemberData(nameof(Cards))]
    public async Task EveryCheckLandLine_EntersTapped_UnlessItsControllerHasALandOfEitherType(string name)
    {
        var line = Family.LinesOf(name).Should().ContainSingle($"{name} prints the line once").Subject;
        var types = line.Parameters.Split(" or ");
        var neither = new[] { "Plains", "Island", "Swamp", "Mountain", "Forest" }.First(t => !types.Contains(t));

        (await Played(name, game => { })).Should().BeTrue($"{name} enters tapped: its controller has no land (CR 614.1c)");
        (await Played(name, game => game.Place(game.Alice, neither)))
            .Should().BeTrue($"a {neither} is neither a {types[0]} nor a {types[1]}");
        (await Played(name, game => game.Place(game.Alice, "Wastes"))).Should().BeTrue("a Wastes has no land type");
        foreach (var type in types)
        {
            (await Played(name, game => game.Place(game.Alice, type)))
                .Should().BeFalse($"{name}'s controller controls a {type}: it enters untapped");
            (await Played(name, game => game.Place(game.Alice, NonbasicWith[type])))
                .Should().BeFalse($"{NonbasicWith[type]} is a {type} without being basic: the line asks for the land type (CR 305.6)");
            (await Played(name, game => game.Place(game.Bob, type)))
                .Should().BeTrue($"a {type} an opponent controls is not one \"you control\"");
            // #5020 — control, not ownership (CR 109.5).
            (await Played(name, game => ControlledNotOwned.Put(game, owner: game.Bob, controller: game.Alice, type)))
                .Should().BeFalse($"a {type} its controller controls and does not own counts");
            (await Played(name, game => ControlledNotOwned.Put(game, owner: game.Alice, controller: game.Bob, type)))
                .Should().BeTrue($"a {type} its controller owns and an opponent controls does not count");
        }

        // Put onto the battlefield by an effect, the same condition is read (CR 614.12).
        foreach (var with in new[] { true, false })
        {
            using var game = new TestGame();
            if (with) game.Place(game.Alice, types[0]);
            var land = (Permanent)game.Game.CreateCard(game.Alice, name);
            var arrived = ArrivalOf(game, land);
            game.Enter(game.Alice, land);
            arrived().Should().Be(!with, $"{name} put onto the battlefield by an effect reads the same condition");
        }
    }

    /// <summary>Whether the land, played from the hand, was tapped as it entered.</summary>
    private static async Task<bool?> Played(string name, Action<TestGame> arrange)
    {
        using var game = new TestGame();
        arrange(game);
        var land = (Permanent)game.Place(game.Alice, name, ZoneType.Hand);
        var arrived = ArrivalOf(game, land);
        (await game.ActAsync(game.Alice, new PriorityAction.PlayLand(land))).Should().BeTrue($"{name} is played");
        land.Zone.Should().Be(ZoneType.Battlefield);
        land.IsTapped.Should().Be(arrived()!.Value, "it stays as it entered");
        (game.Alice.LifeTotal, game.Bob.LifeTotal).Should().Be((20, 20));
        return arrived();
    }

    /// <summary>Whether the card was tapped when its move to the battlefield was announced.</summary>
    private static Func<bool?> ArrivalOf(TestGame game, Permanent card)
    {
        bool? tapped = null;
        game.Services.EventBus.Subscribe<CardMovedEvent>(e =>
        {
            if (ReferenceEquals(e.Card, card) && e.ToZone == ZoneType.Battlefield && tapped is null) tapped = card.IsTapped;
        });
        return () => tapped;
    }
}
