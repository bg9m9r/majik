using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Random;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4510 — <see cref="GameFacade.Place"/> (<see cref="Majik.Core.Game.Game.Place"/>):
/// a starting position is the card as it would be had it entered on an earlier
/// turn, made by the engine in the game's own scope. Nothing about the entry
/// itself happens: no move is announced, nothing replaces it and nothing
/// triggers.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class GamePlaceTests
{
    private static readonly ICardRepository Repo = new EmbeddedCardRepository();

    private static IReadOnlyList<ICard> Deck(params string[] names) =>
        names.Concat(Enumerable.Repeat("Wastes", 20))
            .Select(n => DeckCardShellBuilder.Build(Repo.GetByName(n)!)).ToList();

    private static GameFacade Create(string[] alice, ILogicalClock? clock = null) =>
        GameFacade.Create(new GameSetup(
            [new SeatSetup("Alice", Deck(alice)), new SeatSetup("Bob", Deck())], Repo, new GameOptions())
        { Clock = clock });

    private static ICard InLibrary(Player p, string name) => p.Zones.Library.GetCards().First(c => c.Name == name);

    [Fact]
    public void APlacedCreature_IsOnTheBattlefield_UnderItsController_ReadyAndInTheGamesLayers()
    {
        var facade = Create(["Grizzly Bears"]);
        var bears = (Creature)InLibrary(facade.Alice, "Grizzly Bears");

        facade.Place(facade.Alice, bears, ZoneType.Battlefield);

        bears.Zone.Should().Be(ZoneType.Battlefield);
        facade.Alice.Zones.Battlefield.GetCards().Should().Contain(bears);
        facade.Alice.Zones.Library.GetCards().Should().NotContain(bears, "it left the zone it was in");
        bears.Controller.Should().BeSameAs(facade.Alice);
        bears.HasSummoningSickness.Should().BeFalse("CR 302.6 — controlled since an earlier turn");
        bears.ActiveEffects.Should().BeSameAs(facade.ContinuousEffects, "CR 613 — it is in the game's layers");
        bears.EnteredBattlefieldTimestamp.Should().NotBeNull("CR 613.7d");
    }

    [Fact]
    public void APlacement_AnnouncesNoMove_AndNothingTriggers()
    {
        var facade = Create(["Soul Warden", "Wall of Omens", "Grizzly Bears"]);
        var moves = new List<CardMovedEvent>();
        facade.EventBus.Subscribe<CardMovedEvent>(moves.Add);

        // Soul Warden watches creatures enter; Wall of Omens draws as it enters.
        foreach (var name in new[] { "Soul Warden", "Wall of Omens", "Grizzly Bears" })
            facade.Place(facade.Alice, InLibrary(facade.Alice, name), ZoneType.Battlefield);

        moves.Should().BeEmpty();
        facade.Triggers.PendingCount.Should().Be(0, "CR 603.6a — nothing entered");
        facade.Triggers.RegisteredCount.Should().BeGreaterThan(0, "the abilities are bound for the zone they are in");
    }

    [Fact]
    public void APlacement_AppliesNoEntersReplacement_AndAPlaneswalkerHasItsPrintedLoyalty()
    {
        var facade = Create(["Temple of Silence", "Karn, the Great Creator"]);
        var temple = (Permanent)InLibrary(facade.Alice, "Temple of Silence");
        var karn = (Permanent)InLibrary(facade.Alice, "Karn, the Great Creator");

        facade.Place(facade.Alice, temple, ZoneType.Battlefield);
        facade.Place(facade.Alice, karn, ZoneType.Battlefield);

        temple.IsTapped.Should().BeFalse("CR 614.1c — \"enters tapped\" belongs to the entry");
        karn.Counters.Count(CounterType.Loyalty).Should().Be(5, "CR 306.5b");
    }

    [Theory]
    [InlineData(ZoneType.Hand)]
    [InlineData(ZoneType.Graveyard)]
    [InlineData(ZoneType.Exile)]
    [InlineData(ZoneType.Library)]
    public void ACardPlacedElsewhere_IsInThatZoneOnly(ZoneType zone)
    {
        var facade = Create(["Grizzly Bears"]);
        var bears = InLibrary(facade.Alice, "Grizzly Bears");
        facade.Place(facade.Alice, bears, ZoneType.Battlefield);

        facade.Place(facade.Alice, bears, zone);

        bears.Zone.Should().Be(zone);
        facade.Alice.Zones.GetZone(zone).GetCards().Should().ContainSingle(c => ReferenceEquals(c, bears));
        facade.Alice.Zones.Battlefield.GetCards().Should().NotContain(bears);
    }

    [Fact]
    public void ACardThatChangesZoneByPlacement_IsANewObject()
    {
        var facade = Create(["Grizzly Bears"]);
        var bears = (Card)InLibrary(facade.Alice, "Grizzly Bears");
        var inTheLibrary = bears.Ref;

        facade.Place(facade.Alice, bears, ZoneType.Battlefield);

        facade.Game.TryGet(inTheLibrary).Should().BeNull("CR 400.7 — it changed zone");
        facade.Game.TryGet(bears.Ref).Should().BeSameAs(bears);
    }

    /// <summary>A run registers the seats' services; a placement only borrows
    /// them, so a game with a starting position is the same engine as one
    /// without until it runs.</summary>
    [Fact]
    public void APlacement_LeavesNoSeatServiceRegistered()
    {
        var facade = Create(["Grizzly Bears"]);

        facade.Place(facade.Alice, InLibrary(facade.Alice, "Grizzly Bears"), ZoneType.Battlefield);

        using var scope = facade.Game.EnterScope();
        Majik.Core.Services.ZoneServiceRegistry.Get(facade.Alice).Should().BeNull();
        Majik.Core.Events.EventBusRegistry.Get(facade.Alice).Should().BeNull();
        Majik.Core.Abilities.TriggerManagerRegistry.Get().Should().BeNull();
        Majik.Core.Effects.ContinuousEffectsServiceProvider.Get(facade.Alice).Should().BeNull();
    }

    [Fact]
    public void OnlyASeatOfTheGame_CanBePlacedFor()
    {
        var facade = Create(["Grizzly Bears"]);
        var other = Create([]);

        var place = () => facade.Place(other.Alice, InLibrary(facade.Alice, "Grizzly Bears"), ZoneType.Battlefield);

        place.Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task PlacementsAndTheRun_ShareTheGamesClock()
    {
        var clock = new LogicalClock();
        var facade = Create(["Grizzly Bears", "Hill Giant"], clock);
        var bears = (Permanent)InLibrary(facade.Alice, "Grizzly Bears");
        var giant = (Permanent)InLibrary(facade.Alice, "Hill Giant");

        facade.Place(facade.Alice, bears, ZoneType.Battlefield);
        facade.Place(facade.Alice, giant, ZoneType.Battlefield);

        facade.Game.Clock.Should().BeSameAs(clock, "the clock given at build is the game's");
        bears.EnteredBattlefieldTimestamp.Should().BeBefore(giant.EnteredBattlefieldTimestamp!.Value);
        giant.EnteredBattlefieldTimestamp.Should().BeBefore(clock.NextTimestamp(), "stamped by that clock");

        facade.ReplaceAliceAgent(new Majik.Bot.BotPlayerAgent(facade.Alice, new Majik.Bot.BotConfig("Burn", RandomSeed: 1)));
        facade.ReplaceBobAgent(new Majik.Bot.BotPlayerAgent(facade.Bob, new Majik.Bot.BotConfig("Burn", RandomSeed: 2)));
        await facade.StartFullGameAsync(maxTurns: 1, rng: new GameRandom(7));
        await facade.FullGameTask!;

        facade.Driver!.LogicalClock.Should().BeSameAs(clock);
    }

    [Fact]
    public void AGameWithPlacements_CannotBeStartedOnAnotherClock()
    {
        var facade = Create(["Grizzly Bears"]);
        facade.Place(facade.Alice, InLibrary(facade.Alice, "Grizzly Bears"), ZoneType.Battlefield);

        var start = () => { _ = facade.StartFullGameAsync(logicalClock: new LogicalClock()); };

        start.Should().Throw<InvalidOperationException>("its permanents are stamped by the game's clock (CR 613.7d)");
    }
}
