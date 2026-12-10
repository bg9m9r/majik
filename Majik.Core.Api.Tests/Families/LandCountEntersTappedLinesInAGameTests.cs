using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// #4999 — the three families of printed lines that are wholly "This land
/// enters tapped unless you control [number] or more other lands." (the slow
/// lands), "… [number] or fewer other lands." (the fast lands) and "…
/// [number] or more basic lands." (the battle lands): a replacement effect
/// of the land's own with a condition read as it enters (CR 614.1c, 614.12).
/// Every card with a definition that prints one of the lines is played in a
/// real game on both sides of its number; the land itself is not one of the
/// "other" lands, a permanent that is no land is not counted, a land an
/// opponent controls is not one "you control", and for the battle lands a
/// land with a basic land type that is not basic is not a basic land (CR
/// 205.4a, 305.6) while a Wastes and a snow basic land are. Put onto the
/// battlefield by an effect, the land reads the same condition. A land its
/// controller controls and does not own counts; one they own and an opponent
/// controls does not (CR 109.5, #5020). The citations
/// are <c>family:enters-tapped-unless-more-other-lands(2)</c>,
/// <c>family:enters-tapped-unless-fewer-other-lands(2)</c> and
/// <c>family:enters-tapped-unless-basic-lands(2)</c>.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class LandCountEntersTappedLinesInAGameTests
{
    public static readonly IReadOnlyDictionary<string, string> NotYet = new Dictionary<string, string>(StringComparer.Ordinal)
    {
    };

    public static readonly LineFamily OrMoreOtherLands =
        new("enters-tapped-unless-more-other-lands", (_, text) => Read(text, "or more other lands"), NotYet);

    public static readonly LineFamily OrFewerOtherLands =
        new("enters-tapped-unless-fewer-other-lands", (_, text) => Read(text, "or fewer other lands"), NotYet);

    public static readonly LineFamily OrMoreBasicLands =
        new("enters-tapped-unless-basic-lands", (_, text) => Read(text, "or more basic lands"), NotYet);

    private static readonly string[] Words = ["zero", "one", "two", "three", "four", "five"];

    private static readonly Regex Shape = new(
        @"^This land enters tapped unless you control (two|three|four|five) (or more other lands|or fewer other lands|or more basic lands)\.$",
        RegexOptions.CultureInvariant);

    /// <summary>"2" for "This land enters tapped unless you control two
    /// <paramref name="what"/>."; null for any other line.</summary>
    public static string? Read(string text, string what) =>
        Shape.Match(text) is { Success: true } m && m.Groups[2].Value == what
            ? Array.IndexOf(Words, m.Groups[1].Value).ToString(System.Globalization.CultureInfo.InvariantCulture)
            : null;

    public static TheoryData<string> SlowLands() => OrMoreOtherLands.Cards();

    public static TheoryData<string> FastLands() => OrFewerOtherLands.Cards();

    public static TheoryData<string> BattleLands() => OrMoreBasicLands.Cards();

    /// <summary>Lands that are not basic, with and without a basic land type,
    /// and one that is an artifact too: each is a land (CR 305).</summary>
    private static readonly string[] NonbasicLands = ["Darksteel Citadel", "Temple Garden", "Watery Grave", "Stomping Ground", "Dryad Arbor"];

    private static readonly string[] BasicLands = ["Plains", "Island", "Swamp", "Mountain", "Forest"];

    private static int NumberOf(LineFamily family, string name) => int.Parse(
        family.LinesOf(name).Should().ContainSingle($"{name} prints the line once").Subject.Parameters,
        System.Globalization.CultureInfo.InvariantCulture);

    private static Action<TestGame> Lands(int mine, int theirs = 0, bool nonbasic = false) => game =>
    {
        for (var i = 0; i < mine; i++) game.Place(game.Alice, nonbasic ? NonbasicLands[i % NonbasicLands.Length] : BasicLands[i % BasicLands.Length]);
        for (var i = 0; i < theirs; i++) game.Place(game.Bob, BasicLands[i % BasicLands.Length]);
    };

    /// <summary><paramref name="arrange"/>, and Alice controls a land of Bob's.</summary>
    private static Action<TestGame> Borrowed(Action<TestGame> arrange, string land) => game =>
    {
        arrange(game);
        ControlledNotOwned.Put(game, owner: game.Bob, controller: game.Alice, land);
    };

    /// <summary><paramref name="arrange"/>, and Bob controls a land of Alice's.</summary>
    private static Action<TestGame> Lent(Action<TestGame> arrange, string land) => game =>
    {
        arrange(game);
        ControlledNotOwned.Put(game, owner: game.Alice, controller: game.Bob, land);
    };

    [Theory]
    [MemberData(nameof(SlowLands))]
    public async Task EverySlowLandLine_EntersTapped_UnlessItsControllerHasThatManyOtherLands(string name)
    {
        var n = NumberOf(OrMoreOtherLands, name);

        for (var others = 0; others <= n + 2; others++)
        {
            (await Played(name, Lands(others))).Should().Be(others < n,
                $"{name}'s controller controls {others} other land(s): it enters tapped unless that is {n} or more (CR 614.1c)");
        }
        (await Played(name, Lands(n, nonbasic: true))).Should().BeFalse("a land that is not basic is a land");
        (await Played(name, Lands(n - 1, theirs: n + 1))).Should().BeTrue("a land an opponent controls is not one \"you control\"");
        (await Played(name, game =>
        {
            Lands(n - 1)(game);
            for (var i = 0; i < n; i++) game.Place(game.Alice, "Grizzly Bears");
        })).Should().BeTrue("a creature is no land");
        (await Played(name, Borrowed(Lands(n - 1), "Forest"))).Should().BeFalse("a land its controller controls and does not own counts (CR 109.5)");
        (await Played(name, Lent(Lands(n - 1), "Forest"))).Should().BeTrue("a land its controller owns and an opponent controls does not count");

        // Put onto the battlefield by an effect, the same condition is read (CR 614.12).
        (await Entered(name, Lands(n - 1))).Should().BeTrue($"{name} put onto the battlefield beside {n - 1} other land(s) enters tapped");
        (await Entered(name, Lands(n))).Should().BeFalse($"{name} put onto the battlefield beside {n} other lands enters untapped");
    }

    [Theory]
    [MemberData(nameof(FastLands))]
    public async Task EveryFastLandLine_EntersTapped_UnlessItsControllerHasThatFewOtherLands(string name)
    {
        var n = NumberOf(OrFewerOtherLands, name);

        for (var others = 0; others <= n + 2; others++)
        {
            (await Played(name, Lands(others))).Should().Be(others > n,
                $"{name}'s controller controls {others} other land(s): it enters tapped unless that is {n} or fewer (CR 614.1c)");
        }
        (await Played(name, Lands(n + 1, nonbasic: true))).Should().BeTrue("a land that is not basic is a land");
        (await Played(name, Lands(n, theirs: n + 2))).Should().BeFalse("a land an opponent controls is not one \"you control\"");
        (await Played(name, game =>
        {
            Lands(n)(game);
            for (var i = 0; i < n + 1; i++) game.Place(game.Alice, "Grizzly Bears");
        })).Should().BeFalse("a creature is no land");
        (await Played(name, Borrowed(Lands(n), "Forest"))).Should().BeTrue("a land its controller controls and does not own counts (CR 109.5)");
        (await Played(name, Lent(Lands(n), "Forest"))).Should().BeFalse("a land its controller owns and an opponent controls does not count");

        // Put onto the battlefield by an effect, the same condition is read (CR 614.12).
        (await Entered(name, Lands(n + 1))).Should().BeTrue($"{name} put onto the battlefield beside {n + 1} other lands enters tapped");
        (await Entered(name, Lands(n))).Should().BeFalse($"{name} put onto the battlefield beside {n} other lands enters untapped");
    }

    [Theory]
    [MemberData(nameof(BattleLands))]
    public async Task EveryBattleLandLine_EntersTapped_UnlessItsControllerHasThatManyBasicLands(string name)
    {
        var n = NumberOf(OrMoreBasicLands, name);

        for (var basics = 0; basics <= n + 2; basics++)
        {
            (await Played(name, Lands(basics))).Should().Be(basics < n,
                $"{name}'s controller controls {basics} basic land(s): it enters tapped unless that is {n} or more (CR 614.1c)");
        }
        (await Played(name, game => { for (var i = 0; i < n; i++) game.Place(game.Alice, "Forest"); }))
            .Should().BeFalse("the basic lands need not have different names");
        (await Played(name, game => { for (var i = 0; i < n; i++) game.Place(game.Alice, "Wastes"); }))
            .Should().BeFalse("a Wastes is a basic land without a basic land type (CR 205.4a)");
        (await Played(name, game => { for (var i = 0; i < n; i++) game.Place(game.Alice, "Snow-Covered Island"); }))
            .Should().BeFalse("a snow basic land is a basic land");

        // CR 305.6, 205.4a — a land with a basic land type is not a basic land for it.
        (await Played(name, Lands(n + 3, nonbasic: true))).Should().BeTrue("lands that are not basic are not counted, whatever their land types");
        (await Played(name, game =>
        {
            Lands(n - 1)(game);
            game.Place(game.Alice, "Temple Garden");
            game.Place(game.Alice, name);
        })).Should().BeTrue($"Temple Garden and another {name} have basic land types and are not basic");
        (await Played(name, Lands(n - 1, theirs: n + 1))).Should().BeTrue("a basic land an opponent controls is not one \"you control\"");
        (await Played(name, Borrowed(Lands(n - 1), "Forest"))).Should().BeFalse("a basic land its controller controls and does not own counts (CR 109.5)");
        (await Played(name, Lent(Lands(n - 1), "Forest"))).Should().BeTrue("a basic land its controller owns and an opponent controls does not count");

        // Put onto the battlefield by an effect, the same condition is read (CR 614.12).
        (await Entered(name, Lands(n - 1))).Should().BeTrue($"{name} put onto the battlefield beside {n - 1} basic land(s) enters tapped");
        (await Entered(name, Lands(n))).Should().BeFalse($"{name} put onto the battlefield beside {n} basic lands enters untapped");
    }

    /// <summary>Whether the land, played from the hand, was tapped as it entered.</summary>
    private static async Task<bool> Played(string name, Action<TestGame> arrange)
    {
        using var game = new TestGame();
        arrange(game);
        var others = Untapped(game);
        var land = (Permanent)game.Place(game.Alice, name, ZoneType.Hand);
        var arrived = ArrivalOf(game, land);
        (await game.ActAsync(game.Alice, new PriorityAction.PlayLand(land))).Should().BeTrue($"{name} is played");
        return After(game, land, arrived, others);
    }

    /// <summary>Whether the land, put onto the battlefield by an effect, was tapped as it entered.</summary>
    private static async Task<bool> Entered(string name, Action<TestGame> arrange)
    {
        using var game = new TestGame();
        arrange(game);
        var others = Untapped(game);
        var land = (Permanent)game.Game.CreateCard(game.Alice, name);
        var arrived = ArrivalOf(game, land);
        await game.EnterAsync(game.Alice, land);
        return After(game, land, arrived, others);
    }

    private static List<Permanent> Untapped(TestGame game) =>
        game.Players.SelectMany(p => p.Zones.Battlefield.GetCards()).OfType<Permanent>().ToList();

    private static bool After(TestGame game, Permanent land, Func<bool?> arrived, List<Permanent> others)
    {
        land.Zone.Should().Be(ZoneType.Battlefield);
        land.Controller.Should().Be(game.Alice);
        var tapped = arrived().Should().NotBeNull($"{land.Name}'s move to the battlefield is announced").And.Subject!.Value;
        land.IsTapped.Should().Be(tapped, "it stays as it entered");
        others.Should().OnlyContain(p => !p.IsTapped && p.Zone == ZoneType.Battlefield, "the line is about this land only");
        game.Services.Stack.GetAll().Should().BeEmpty("a replacement effect does not use the stack (CR 614.1)");
        (game.Alice.LifeTotal, game.Bob.LifeTotal).Should().Be((20, 20));
        return tapped;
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
