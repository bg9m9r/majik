using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Random;
using Majik.Core.Rules;
using Majik.Core.Simulation;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Formats.Commander;

/// <summary>
/// #4767 — how a Commander game starts (CR 903.6, 903.7) and what being a
/// commander is (CR 903.3): the card's, in every zone, and never a copy's.
/// Real games built by <see cref="GameBuilder"/>, at two to five seats.
/// </summary>
public class CommanderGameSetupTests
{
    internal static readonly string[] CommanderNames =
    [
        "Isamaru, Hound of Konda", "Ragavan, Nimble Pilferer", "Thalia, Guardian of Thraben",
        "Kari Zev, Skyship Raider", "Yawgmoth, Thran Physician",
    ];

    internal static TestGame Table(int seats, int library = 0)
    {
        TestSeat? Seat(int i) => i < seats
            ? new TestSeat(Deck: Enumerable.Repeat("Mountain", library).ToArray(), Commanders: [CommanderNames[i]])
            : null;
        return new TestGame(format: GameFormat.Commander,
            alice: Seat(0), bob: Seat(1), carol: Seat(2), dave: Seat(3), erin: Seat(4));
    }

    private static ICard Shell(string name) =>
        DeckCardShellBuilder.Build(EmbeddedCardRepository.Shared.GetByName(name)!);

    private static SeatSetup CommanderSeat(string name, string commander, int library = 99)
    {
        var commanderShell = Shell(commander);
        ICard[] deck = [commanderShell, .. Enumerable.Range(0, library).Select(_ => Shell("Mountain"))];
        return new SeatSetup(name, deck) { Commanders = [commanderShell] };
    }

    // ── The start of the game (CR 903.6, 903.7) ─────────────────────────

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void EachSeatStartsAt40Life_WithItsCommanderInTheCommandZone_AndTheRestInTheLibrary(int seats)
    {
        using var game = Table(seats, library: 99);

        game.Players.Should().HaveCount(seats);
        game.Game.Commanders.Commanders.Should().HaveCount(seats);
        for (var i = 0; i < seats; i++)
        {
            var player = game.Players[i];
            player.LifeTotal.Should().Be(40, "CR 903.7");

            var commandZone = player.Zones.Command.GetCards().ToList();
            commandZone.Should().ContainSingle("CR 903.6").Which.Name.Should().Be(CommanderNames[i]);
            var commander = (Card)commandZone[0];
            commander.Zone.Should().Be(ZoneType.Command);
            commander.Owner.Should().BeSameAs(player);
            (commander as Permanent)?.IsFaceDown.Should().BeFalse("CR 903.6: face up");

            player.Zones.Library.Count.Should().Be(99, "CR 903.6: the other 99 are the library");
            player.Zones.Library.GetCards().Should().NotContain(c => game.Game.Commanders.IsCommander(c));
            player.Zones.Hand.Count.Should().Be(0);

            var info = game.Game.Commanders.Commanders[i];
            info.Card.Should().Be(commander.InstanceId);
            info.Owner.Should().Be(player.Id);
            game.Game.Commanders.Of(player).Should().Equal(info);
            game.Game.Commanders.IsCommander(commander).Should().BeTrue("CR 903.3");
            game.CommandersOf(player).Should().Equal(commander);
        }
    }

    [Fact]
    public void ACommandersColourIdentityIsFixedAsTheGameBegins()
    {
        using var game = Table(5);

        // CR 903.4a. Isamaru is white, Ragavan red, Yawgmoth black.
        var commanders = game.Game.Commanders.Commanders;
        commanders[0].IdentityAtStart.Should().Be(ColorSet.White);
        commanders[1].IdentityAtStart.Should().Be(ColorSet.Red);
        commanders[4].IdentityAtStart.Should().Be(ColorSet.Black);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void APairOfCommanders_BothStartInTheCommandZone_AndTheLibraryHolds98(int seats)
    {
        // CR 702.124: two commanders. Whether the two may be paired is deck
        // construction, not the game's.
        TestSeat Seat(int i) => new(
            Deck: Enumerable.Repeat("Mountain", i == 0 ? 98 : 99).ToArray(),
            Commanders: i == 0 ? ["Isamaru, Hound of Konda", "Yawgmoth, Thran Physician"] : [CommanderNames[i]]);
        using var game = new TestGame(format: GameFormat.Commander,
            alice: Seat(0), bob: Seat(1), carol: seats > 2 ? Seat(2) : null,
            dave: seats > 3 ? Seat(3) : null, erin: seats > 4 ? Seat(4) : null);

        game.Alice.Zones.Command.GetCards().Select(c => c.Name)
            .Should().Equal("Isamaru, Hound of Konda", "Yawgmoth, Thran Physician");
        game.Alice.Zones.Library.Count.Should().Be(98);
        game.Game.Commanders.Of(game.Alice).Should().HaveCount(2);
        game.Game.Commanders.Commanders.Should().HaveCount(seats + 1);
        game.Bob.Zones.Library.Count.Should().Be(99);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public async Task ACommanderGame_RunsThreeTurns_WithLifeAndCommandersAsTheyStarted(int seats)
    {
        var names = new[] { "Alice", "Bob", "Carol", "Dave" };
        var setup = new GameSetup(
            Enumerable.Range(0, seats).Select(i => CommanderSeat(names[i], CommanderNames[i])).ToList(),
            EmbeddedCardRepository.Shared,
            new GameOptions { Format = GameFormat.Commander });
        var game = GameBuilder.Build(setup);
        game.Players.Should().OnlyContain(p => p.Zones.Library.Count == 99 && p.LifeTotal == 40);

        var agents = game.Players.ToDictionary(p => p, _ => (IPlayerAgent)new DeterministicBotAgent());
        var result = await game.Drive(agents, new GameRandom(7)).RunGameAsync(maxTurns: 3);

        result.TurnsPlayed.Should().Be(3);
        for (var i = 0; i < seats; i++)
        {
            var player = game.Players[i];
            player.LifeTotal.Should().Be(40);
            player.HasLost.Should().BeFalse();
            // Nothing casts a commander yet (#4769): it is where it started.
            player.Zones.Command.GetCards().Should().ContainSingle().Which.Name.Should().Be(CommanderNames[i]);
            player.Zones.Hand.Count.Should().BeGreaterThan(0, "an opening hand was drawn from the 99");
            var elsewhere = new[] { ZoneType.Library, ZoneType.Hand, ZoneType.Battlefield, ZoneType.Graveyard, ZoneType.Exile }
                .Sum(zone => player.Zones.GetZone(zone).Count);
            elsewhere.Should().Be(99);
        }
    }

    [Fact]
    public void ASeatsOwnLifeTotal_ReplacesTheFormats()
    {
        using var game = new TestGame(format: GameFormat.Commander,
            alice: new(Life: 25, Commanders: [CommanderNames[0]]), bob: new(Commanders: [CommanderNames[1]]),
            carol: new(Commanders: [CommanderNames[2]]));

        game.Alice.LifeTotal.Should().Be(25);
        game.Bob.LifeTotal.Should().Be(40);
        game.Carol.LifeTotal.Should().Be(40);
    }

    [Fact]
    public void AGameThatIsNotCommander_HasNoCommanders_AndStartsAt20()
    {
        using var game = new TestGame(alice: new(Deck: ["Isamaru, Hound of Konda", "Mountain"]), carol: new());

        game.Players.Should().OnlyContain(p => p.LifeTotal == 20 && p.Zones.Command.Count == 0);
        game.Game.Commanders.Commanders.Should().BeEmpty();
        game.Alice.Zones.Library.GetCards().Should().HaveCount(2)
            .And.NotContain(c => game.Game.Commanders.IsCommander(c));
    }

    [Fact]
    public void ACommanderGame_NeedsOneOrTwoCommandersPerSeat_EachACardOfTheDeck()
    {
        var options = new GameOptions { Format = GameFormat.Commander };
        GameSetup Setup(SeatSetup third, GameOptions? with = null) => new(
            [CommanderSeat("Alice", CommanderNames[0], 1), CommanderSeat("Bob", CommanderNames[1], 1), third],
            EmbeddedCardRepository.Shared, with ?? options);

        var none = () => GameBuilder.Build(Setup(new SeatSetup("Carol", [Shell("Mountain")])));
        none.Should().Throw<ArgumentException>().WithMessage("*Carol names 0 commanders*");

        ICard[] three = [Shell(CommanderNames[2]), Shell(CommanderNames[3]), Shell(CommanderNames[4])];
        var tooMany = () => GameBuilder.Build(Setup(new SeatSetup("Carol", three) { Commanders = three }));
        tooMany.Should().Throw<ArgumentException>().WithMessage("*Carol names 3 commanders*");

        var notInTheDeck = () => GameBuilder.Build(Setup(
            new SeatSetup("Carol", [Shell("Mountain")]) { Commanders = [Shell(CommanderNames[2])] }));
        notInTheDeck.Should().Throw<ArgumentException>().WithMessage("*not one of the shells*");

        var one = Shell(CommanderNames[2]);
        var twice = () => GameBuilder.Build(Setup(new SeatSetup("Carol", [one]) { Commanders = [one, one] }));
        twice.Should().Throw<ArgumentException>().WithMessage("*twice*");

        var modern = () => GameBuilder.Build(Setup(CommanderSeat("Carol", CommanderNames[2], 1), new GameOptions()));
        modern.Should().Throw<ArgumentException>().WithMessage("*Modern has none*");
    }

    // ── The designation is the card's (CR 903.3) ────────────────────────

    private static void Move(TestGame game, Card card, ZoneType to, Player controller)
    {
        using var scope = game.Game.EnterScope();
        game.Services.Zones.MoveCard(card, card.Zone, to, controller);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public async Task ACommanderThatDies_IsStillACommander_InTheGraveyard(int seats)
    {
        using var game = Table(seats);
        var commander = game.CommandersOf(game.Alice)[0];
        var info = game.Game.Commanders.Of(commander);
        var moves = game.Record<CardMovedEvent>();

        Move(game, commander, ZoneType.Battlefield, game.Alice);
        moves.Should().ContainSingle(m => ReferenceEquals(m.Card, commander)
            && m.FromZone == ZoneType.Command && m.ToZone == ZoneType.Battlefield,
            "leaving the command zone is a zone change like any other");
        var onTheBattlefield = commander.Ref;
        game.Game.Commanders.IsCommander(commander).Should().BeTrue();

        var killer = game.Players[seats - 1];
        var murder = game.Place(killer, "Murder", ZoneType.Hand);
        game.AddMana(killer, "1BB");
        game.Script(game.Alice).QueueYesNo(false); // CR 903.9a: its owner leaves it in the graveyard
        (await game.CastAsync(killer, murder, commander)).Should().BeTrue();
        await game.ResolveAsync();

        commander.Zone.Should().Be(ZoneType.Graveyard);
        commander.Ref.Should().NotBe(onTheBattlefield, "it is a new object (CR 400.7)");
        game.Game.Commanders.IsCommander(commander).Should().BeTrue("CR 903.3: the card is the commander");
        game.Game.Commanders.Of(commander).Should().BeSameAs(info);
        game.Game.Commanders.Commanders.Should().HaveCount(seats);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public async Task ACommanderThatIsExiled_IsStillACommander_InExile(int seats)
    {
        using var game = Table(seats);
        var commander = game.CommandersOf(game.Alice)[0];
        var info = game.Game.Commanders.Of(commander);
        Move(game, commander, ZoneType.Battlefield, game.Alice);

        var exiler = game.Players[seats - 1];
        var path = game.Place(exiler, "Path to Exile", ZoneType.Hand);
        game.AddMana(exiler, "W");
        game.Script(game.Alice).QueueYesNo(false); // "may search for a basic land card"
        game.Script(game.Alice).QueueYesNo(false); // CR 903.9a: its owner leaves it in exile
        (await game.CastAsync(exiler, path, commander)).Should().BeTrue();
        await game.ResolveAsync();

        commander.Zone.Should().Be(ZoneType.Exile);
        game.Game.Commanders.IsCommander(commander).Should().BeTrue("CR 903.3");
        game.Game.Commanders.Of(commander).Should().BeSameAs(info);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void ACommander_IsOneInEveryZone_AfterAnyNumberOfZoneChanges_AndUnderAnyController(int seats)
    {
        using var game = Table(seats);
        var commander = game.CommandersOf(game.Bob)[0];
        var info = game.Game.Commanders.Of(commander)!;
        var seen = new HashSet<ObjectRef> { commander.Ref };

        ZoneType[] route =
        [
            ZoneType.Hand, ZoneType.Battlefield, ZoneType.Graveyard, ZoneType.Exile,
            ZoneType.Library, ZoneType.Battlefield, ZoneType.Command, ZoneType.Battlefield,
        ];
        // CR 903.9b: its owner is asked for the hand and for the library, and
        // takes it there.
        game.Script(game.Bob).QueueYesNo(false);
        game.Script(game.Bob).QueueYesNo(false);
        foreach (var zone in route)
        {
            Move(game, commander, zone, game.Bob);
            commander.Zone.Should().Be(zone);
            seen.Add(commander.Ref).Should().BeTrue("each zone change makes a new object (CR 400.7)");
            game.Game.Commanders.IsCommander(commander).Should().BeTrue($"CR 903.3: in the {zone} zone");
        }

        // Another player controls it: it is still its owner's commander.
        commander.ChangeController(game.Players[seats - 1]);
        game.Game.Commanders.Of(commander).Should().BeSameAs(info);
        info.Owner.Should().Be(game.Bob.Id);
        game.CommandersOf(game.Bob).Should().Equal(commander);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void AFaceDownCommander_IsStillACommander(int seats)
    {
        using var game = Table(seats);
        var commander = game.CommandersOf(game.Alice)[0];
        game.Script(game.Alice).QueueYesNo(false); // CR 903.9b: into the library it goes
        Move(game, commander, ZoneType.Library, game.Alice);

        ManifestedCreature? faceDown;
        using (game.Game.EnterScope()) faceDown = ManifestEffect.Resolve(game.Alice, game.Services.Zones);

        faceDown.Should().NotBeNull();
        faceDown!.IsFaceDown.Should().BeTrue();
        faceDown.UnderlyingCard.Should().BeSameAs(commander);
        game.Game.Commanders.IsCommander(faceDown).Should().BeTrue("CR 903.3: face up or face down");
        game.Game.Commanders.IsCommander(commander).Should().BeTrue();
    }

    [Fact]
    public async Task ACommanderCastAsItsBackFace_IsStillACommander_AsThatFace()
    {
        // CR 712.8a: the back-face object on the stack and the battlefield is
        // the double-faced card, and the card is the commander.
        using var game = new TestGame(format: GameFormat.Commander,
            alice: new(Commanders: ["Birgi, God of Storytelling"]),
            bob: new(Commanders: [CommanderNames[1]]), carol: new(Commanders: [CommanderNames[2]]));
        var birgi = game.CommandersOf(game.Alice)[0];
        game.Place(game.Alice, birgi, ZoneType.Hand);
        game.AddMana(game.Alice, "4R");
        game.Script(game.Alice).QueueChoiceIndex(1); // the back face, Harnfel

        (await game.CastAsync(game.Alice, birgi)).Should().BeTrue();
        await game.ResolveAsync();

        var harnfel = game.Alice.Zones.Battlefield.GetCards().Should().ContainSingle().Subject;
        harnfel.Name.Should().Be("Harnfel, Horn of Bounty");
        harnfel.Should().NotBeSameAs(birgi);
        game.Game.Commanders.IsCommander(harnfel).Should().BeTrue("CR 903.3, 712.8a");
        game.Game.Commanders.Of(harnfel).Should().BeSameAs(game.Game.Commanders.Of(birgi));
    }

    // ── A copy of a commander is not a commander (CR 903.3, 707.2) ──────

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    // Refused while a game builds Phantasmal Image with less than its factory gives (#4789, #4887); runs as written once it is built in full.
    public Task APermanentThatEntersAsACopyOfACommander_IsNotACommander(int seats) =>
        RefusedCard.WhileRefusedAsync("Phantasmal Image", () => APermanentThatEntersAsACopyOfACommander_IsNotACommander_WhenCast(seats));

    private async Task APermanentThatEntersAsACopyOfACommander_IsNotACommander_WhenCast(int seats)
    {
        using var game = Table(seats);
        var commander = (Creature)game.CommandersOf(game.Alice)[0];
        Move(game, commander, ZoneType.Battlefield, game.Alice);

        // The commander's own controller copies it: today a card that enters as
        // a copy only finds its controller's creatures.
        var copier = game.Alice;
        var image = (Creature)game.Place(copier, "Phantasmal Image", ZoneType.Hand);
        game.AddMana(copier, "1U");
        (await game.CastAsync(copier, image)).Should().BeTrue();
        await game.ResolveAsync();

        image.Zone.Should().Be(ZoneType.Battlefield);
        (image.Power, image.Toughness).Should().Be((commander.Power, commander.Toughness), "it entered as a copy of the commander");
        game.Game.Commanders.IsCommander(image).Should().BeFalse("being a commander is not a copiable value (CR 903.3, 707.2)");
        game.Game.Commanders.IsCommander(commander).Should().BeTrue();
        game.Game.Commanders.Commanders.Should().HaveCount(seats);
        game.Game.Commanders.Of(copier).Should().ContainSingle("the copy is not a second commander of its controller");
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public async Task ATokenThatIsACopyOfACommander_IsNotACommander(int seats)
    {
        using var game = Table(seats);
        var commander = game.CommandersOf(game.Alice)[0];
        Move(game, commander, ZoneType.Battlefield, game.Alice);
        var entered = game.Record<CardMovedEvent>();

        var counterpart = game.Place(game.Alice, "Cackling Counterpart", ZoneType.Hand);
        game.AddMana(game.Alice, "1UU");
        (await game.CastAsync(game.Alice, counterpart, commander)).Should().BeTrue();
        await game.ResolveAsync();

        var token = entered.Select(m => m.Card).OfType<Permanent>().Should()
            .ContainSingle(p => p.IsToken, "the spell made a token copy").Subject;
        game.Game.Commanders.IsCommander(token).Should().BeFalse("CR 903.3: a copy of a commander is not a commander");
        game.Game.Commanders.IsCommander(commander).Should().BeTrue();
        game.Game.Commanders.Commanders.Should().HaveCount(seats);
    }

    // ── A simulated copy of the game (the bot's search) ─────────────────

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void ASimulatedCopy_HasTheSameCommanderState_AndItsOwn(int seats)
    {
        using var game = Table(seats, library: 3);
        var commander = game.CommandersOf(game.Alice)[0];
        Move(game, commander, ZoneType.Battlefield, game.Alice);
        var live = game.Game.Commanders;
        live.NoteCombatDamage(commander, game.Bob, 5);
        live.NoteCastFromCommandZone(commander, game.Alice);

        var state = GameStateCloner.Clone(game.Players);
        var copy = state.Players[0].Game!.Commanders;

        copy.Should().NotBeSameAs(live);
        copy.Commanders.Should().Equal(live.Commanders);
        var copied = (Card)state.CardMap[commander.InstanceId];
        copied.Should().NotBeSameAs(commander);
        copy.IsCommander(copied).Should().BeTrue("copy equals original");
        copy.Of(state.Players[0]).Should().Equal(live.Of(game.Alice));
        copy.CombatDamageDealt(commander.InstanceId, game.Bob.Id).Should().Be(5);
        copy.CastsFromCommandZone(commander.InstanceId, game.Alice.Id).Should().Be(1);
        state.Players.SelectMany(p => p.Zones.Library.GetCards())
            .Should().NotContain(c => copy.IsCommander(c));

        // What the copy counts stays in the copy.
        copy.NoteCombatDamage(copied, state.Players[1], 16);
        copy.CombatDamageDealt(commander.InstanceId, game.Bob.Id).Should().Be(21);
        live.CombatDamageDealt(commander.InstanceId, game.Bob.Id).Should().Be(5);
    }

    [Fact]
    public void TheCommanderState_CountsOnlyForCommanders()
    {
        using var game = Table(3);
        var bears = game.Place(game.Alice, "Grizzly Bears");

        var count = () => game.Game.Commanders.NoteCombatDamage(bears, game.Bob, 2);

        count.Should().Throw<ArgumentException>().WithMessage("*not a commander*");
        game.Game.Commanders.CountedPairs.Should().BeEmpty();
    }
}
