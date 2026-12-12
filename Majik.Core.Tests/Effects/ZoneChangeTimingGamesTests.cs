using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Services;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Effects;
using Majik.Core.Tokens;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Effects;

[Trait("Category", "Guard")]
public sealed class ZoneChangeTimingGamesTests
{
    [Fact]
    public void OneShotDelayedAbilityTriggersOnceWhenTwoCreaturesLeaveTogether()
    {
        using var game = new TestGame();
        var source = game.Place(game.Alice, "Forest");
        var first = game.Place(game.Alice, "Grizzly Bears");
        var second = game.Place(game.Bob, "Grizzly Bears");
        var watched = About.Watching(first, second);
        var delayed = new DelayedTriggeredAbility(source, game.Alice,
            Triggers.OnDies(watched), watched);
        game.Services.Triggers.RegisterDelayed(delayed);
        game.Script(game.Alice).QueueMode(1);
        var fired = game.Record<TriggeredAbilityTriggeredEvent>();
        using (game.Services.Zones.Simultaneously())
        {
            game.Services.Zones.MoveCardTo(first, ZoneType.Graveyard);
            game.Services.Zones.MoveCardTo(second, ZoneType.Graveyard);
        }
        var occurrence = fired.Should().ContainSingle(f => ReferenceEquals(f.Ability.Source, source)).Which;
        occurrence.TriggeringEvent.Should().BeOfType<CardMovedEvent>().Which.DepartedCard.Should().BeSameAs(second);
        game.Services.Triggers.IsRegistered(delayed).Should().BeFalse();
    }

    [Fact]
    public void AGraveyardMarvelCannotWatchTheBattlefield()
    {
        using var game = new TestGame();
        var marvel = game.Place(game.Alice, "Aetherworks Marvel", ZoneType.Graveyard);
        var bear = game.Place(game.Alice, "Grizzly Bears");
        var fired = game.Record<TriggeredAbilityTriggeredEvent>();
        game.Leave((Permanent)bear, ZoneType.Graveyard);
        fired.Count(f => ReferenceEquals(f.Ability.Source, marvel)).Should().Be(0);
    }

    [Fact]
    public void RestInPeaceExilesTheStolenWorldspineTokenWithoutEitherTrigger()
    {
        using var game = new TestGame(carol: new TestSeat());
        game.Place(game.Bob, "Rest in Peace");
        var wurm = (Permanent)game.Place(game.Bob, "Worldspine Wurm");
        var token = TokenFactory.CreateCopies(wurm, game.Alice).Single();
        token.SetController(game.Players[2]);
        var observer = game.Place(game.Bob, "Forest");
        var exile = new TriggeredAbility(observer, game.Bob, Triggers.OnLeavesBattlefield((move, _) =>
            ReferenceEquals(move.DepartedCard, token) && token.Zone == ZoneType.Battlefield && move.ToZone == ZoneType.Exile));
        game.Services.Triggers.RegisterTriggeredAbility(exile);
        var moves = game.Record<CardMovedEvent>();
        var fired = game.Record<TriggeredAbilityTriggeredEvent>();
        game.Leave(token, ZoneType.Graveyard);
        fired.Should().ContainSingle(f => ReferenceEquals(f.Ability, exile));
        moves.Where(m => ReferenceEquals(m.DepartedCard, token)).Select(m => m.ToZone).Should().Equal(ZoneType.Exile);
        fired.Count(f => ReferenceEquals(f.Ability.Source, token)).Should().Be(0);
    }

    [Fact]
    public void ALaterReplacementChangesWhoControlsTheFirstDeparture()
    {
        using var game = new TestGame(carol: new TestSeat());
        var first = game.Place(game.Alice, "Grizzly Bears");
        var second = game.Place(game.Bob, "Forest");
        var marvel = game.Place(game.Carol, "Aetherworks Marvel");
        game.Services.Replacements.Register(new LambdaReplacement<ZoneMoveIntent>(
            (intent, _) => ReferenceEquals(intent.Card, second) && intent.ToZone == ZoneType.Graveyard,
            (intent, _) =>
            {
                first.SetController(game.Carol);
                return intent with { ToZone = ZoneType.Exile };
            }));
        var fired = game.Record<TriggeredAbilityTriggeredEvent>();

        using (game.Services.Zones.Simultaneously())
        {
            game.Services.Zones.MoveCardTo(first, ZoneType.Graveyard);
            game.Services.Zones.MoveCardTo(second, ZoneType.Graveyard);
        }

        var occurrence = fired.Should().ContainSingle(f => ReferenceEquals(f.Ability.Source, marvel)).Which;
        var departure = occurrence.TriggeringEvent.Should().BeOfType<CardMovedEvent>().Which;
        departure.DepartedCard.Should().BeSameAs(first);
        departure.LkiController.Should().BeSameAs(game.Carol);
        second.Zone.Should().Be(ZoneType.Exile);
    }

    [Fact]
    public async Task ADyingHeartfireHeroUsesItsPowerAfterReplacementsSettle()
    {
        using var game = new TestGame();
        var hero = (Permanent)game.Place(game.Alice, "Heartfire Hero");
        var forest = game.Place(game.Alice, "Forest");
        game.Services.Replacements.Register(new ExileAndPutCounterOnHero(forest, hero));
        var life = game.Bob.LifeTotal;
        game.Services.Zones.MoveCardsTo([new(hero, ZoneType.Graveyard), new(forest, ZoneType.Graveyard)]);
        await game.ResolveAsync();
        game.Bob.LifeTotal.Should().Be(life - 2);
    }

    private sealed class ExileAndPutCounterOnHero(Card forest, Permanent hero) : IReplacementEffect<ZoneMoveIntent>
    {
        public object Tag => this;
        public bool OneShot => false;
        public bool Applies(ZoneMoveIntent intent, IReadOnlyList<object> history) =>
            ReferenceEquals(intent.Card, forest) && intent.ToZone == ZoneType.Graveyard;
        public ZoneMoveIntent Preview(ZoneMoveIntent intent, IReadOnlyList<object> history) =>
            intent with { ToZone = ZoneType.Exile };
        public ZoneMoveIntent Replace(ZoneMoveIntent intent, IReadOnlyList<object> history)
        {
            CountersService.Add(hero, CounterType.PlusOnePlusOne);
            return Preview(intent, history);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReplacementMovesAreAnnouncedAtTheReplacedInstructionsPosition(bool awaited)
    {
        using var game = new TestGame();
        var donor = (Permanent)game.Place(game.Alice, "Blood Artist");
        var bear = game.Place(game.Bob, "Grizzly Bears");
        var forest = game.Place(game.Alice, "Forest");
        game.Services.Replacements.Register(new LambdaReplacement<ZoneMoveIntent>(
            (move, _) => move.Card == forest && move.ToZone == ZoneType.Graveyard,
            (_, _) => { TokenFactory.CreateCopies(donor, game.Alice); return null; }));
        var events = game.Record<CardMovedEvent>();
        ZoneMove[] moves = [new(bear, ZoneType.Graveyard), new(forest, ZoneType.Graveyard)];
        if (awaited)
            await game.Services.Zones.MoveCardsToAsync(moves, ResolutionContext.For(game.Alice, null, game.Context(), null));
        else
            game.Services.Zones.MoveCardsTo(moves);

        events.Select(e => e.Card.Name).Should().Equal("Grizzly Bears", "Blood Artist");
        events[0].Simultaneous.Should().NotBeNull().And.BeSameAs(events[1].Simultaneous);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AHandCardMovingToTheLibraryLooksBackWhenAllPlayersCouldSeeIt(bool shownToAll)
    {
        using var game = new TestGame(carol: new TestSeat());
        var source = game.Place(game.Alice, "Forest");
        var hand = game.Place(game.Bob, "Grizzly Bears", ZoneType.Hand);
        var watcher = new TriggeredAbility(source, game.Alice,
            Triggers.OnVisibleObjectPutIntoHandOrLibrary((move, _) => ReferenceEquals(move.DepartedCard, hand)));
        game.Services.Triggers.RegisterTriggeredAbility(watcher);
        using var reveal = shownToAll ? HandReveals.RevealToAll([hand]) : HandReveals.ShowTo(game.Alice, [hand]);
        var fired = game.Record<TriggeredAbilityTriggeredEvent>();
        game.Services.Zones.MoveCardsTo([new(source, ZoneType.Exile), new(hand, ZoneType.Library)]);
        fired.Count(e => ReferenceEquals(e.Ability, watcher)).Should().Be(shownToAll ? 1 : 0);
    }

    [Theory]
    [InlineData("Courser of Kruphix", true, true)]
    [InlineData("Mystic Forge", true, false)]
    [InlineData("Lantern of Insight", false, true)]
    public void TopAndCoveredCardKeepTheirActualViewersAfterTheRevealSourceLeaves(string source, bool ownsLibrary, bool everyone)
    {
        using var game = new TestGame(carol: new TestSeat());
        using var scope = game.Game.EnterScope();
        var reveal = game.Place(game.Alice, source);
        var owner = ownsLibrary ? game.Alice : game.Bob;
        var top = game.Place(owner, "Forest", ZoneType.Library);
        var covered = game.Place(owner, "Mountain", ZoneType.Library);
        var moved = game.Record<CardMovedEvent>();

        game.Services.Zones.MoveCardsTo([new(reveal, ZoneType.Exile), new(top, ZoneType.Hand), new(covered, ZoneType.Hand)]);

        var expected = everyone ? game.Players.ToArray() : [owner];
        moved.Single(m => m.Card == top).VisibleBefore.Viewers.Should().BeEquivalentTo(expected);
        moved.Single(m => m.Card == covered).VisibleBefore.Viewers.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheChosenCardKeepsTheAudienceOfThePile(bool reveals)
    {
        using var game = new TestGame(carol: new TestSeat());
        game.Place(game.Alice, "Forest", ZoneType.Library);
        var chosen = game.Place(game.Alice, "Memnite", ZoneType.Library);
        game.Script(game.Alice).QueueFromPile(chosen);
        var moved = game.Record<CardMovedEvent>();
        await RevealAndChoose.RevealTopAndChooseAsync(ResolutionContext.For(game.Alice, null, game.Context(), null),
            game.Alice, 2, c => c == chosen, false, "Choose a card", ZoneType.Hand, ZoneType.Graveyard, "Choose", reveals);
        var expected = reveals ? game.Players : [game.Alice];
        moved.Single(e => e.Card == chosen).VisibleBefore.Viewers.Should().BeEquivalentTo(expected);
        HandReveals.IsVisibleTo(chosen, game.Bob).Should().BeFalse();
    }

    [Fact]
    public void TheHandOwnerAndOneViewerKeepTheirLookEvenAfterTheRevealEnds()
    {
        using var game = new TestGame(carol: new TestSeat());
        var card = game.Place(game.Bob, "Forest", ZoneType.Hand);
        var moved = game.Record<CardMovedEvent>();
        using (HandReveals.ShowTo(game.Alice, [card]))
            game.Services.Zones.MoveCardTo(card, ZoneType.Library);
        var visibility = moved.Single().VisibleBefore;
        visibility.Viewers.Should().BeEquivalentTo([game.Alice, game.Bob]);
        visibility.Everyone.Should().BeFalse();
    }

    [Fact]
    public void PeltCollectorComparesBothCreaturesBeforeTheElfLordDies()
    {
        using var game = new TestGame(carol: new TestSeat());
        var player = game.Players[2];
        var lord = (Permanent)game.Place(player, "Elvish Archdruid");
        var bear = (Permanent)game.Place(player, "Grizzly Bears");
        var collector = (Permanent)game.Place(player, "Pelt Collector");
        collector.GetEffectivePower().Should().Be(2);
        bear.GetEffectivePower().Should().Be(2);
        var fired = game.Record<TriggeredAbilityTriggeredEvent>();

        using (game.Services.Zones.Simultaneously())
        {
            game.Services.Zones.MoveCardTo(lord, ZoneType.Graveyard);
            game.Services.Zones.MoveCardTo(bear, ZoneType.Graveyard);
        }

        collector.GetEffectivePower().Should().Be(1);
        fired.Where(f => ReferenceEquals(f.Ability.Source, collector) &&
            f.TriggeringEvent is CardMovedEvent move && ReferenceEquals(move.DepartedCard, bear))
            .Should().BeEmpty("both creatures had power two immediately before the event (CR 603.10a)");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InterveningIfReadsTheBoostedCreatureBeforeItDiesAndChecksAgainAtResolution(bool removeWitness)
    {
        using var game = new TestGame(carol: new TestSeat());
        var source = game.Place(game.Bob, "Forest");
        var lord = game.Place(game.Carol, "Elvish Archdruid");
        var elf = (Permanent)game.Place(game.Carol, "Llanowar Elves");
        var witness = game.Place(game.Bob, "Island");
        int resolutions = 0;
        var watcher = new TriggeredAbility(source, game.Bob,
            Triggers.OnLeavesBattlefield((move, ability) =>
            {
                if (!ReferenceEquals(move.DepartedCard, elf)) return false;
                ((TriggeredAbility)ability).SetTriggeringObject(elf, elf.Ref);
                return true;
            }), effects: [new Effect("Record the firing", () => resolutions++)],
            interveningIfFor: firing => firing.TriggeringObject is { } named
                && ObjectViews.CreatureBodyOf(named.Card, named.Object).Power == 2
                && witness.Zone == ZoneType.Battlefield);
        game.Services.Triggers.RegisterTriggeredAbility(watcher);
        var fired = game.Record<TriggeredAbilityTriggeredEvent>();
        var before = elf.Ref;

        using (game.Services.Zones.Simultaneously())
        {
            game.Services.Zones.MoveCardTo(lord, ZoneType.Graveyard);
            game.Services.Zones.MoveCardTo(elf, ZoneType.Graveyard);
        }
        fired.Should().ContainSingle(f => ReferenceEquals(f.Ability.Source, source));
        watcher.TriggeringObject!.Object.Should().Be(before);
        if (removeWitness) game.Services.Zones.MoveCardTo(witness, ZoneType.Graveyard);
        await game.ResolveAsync();
        resolutions.Should().Be(removeWitness ? 0 : 1);
    }

    [Fact]
    public void AStolenBloodArtistSeesEachCreatureThatDiesWithItForItsLastController()
    {
        using var game = new TestGame(carol: new TestSeat());
        var artist = (Permanent)game.Place(game.Alice, "Blood Artist");
        artist.SetController(game.Carol);
        var other = game.Place(game.Bob, "Grizzly Bears");
        var source = artist.Ref;
        var fired = game.Record<TriggeredAbilityTriggeredEvent>();
        using (game.Services.Zones.Simultaneously())
        {
            game.Services.Zones.MoveCardTo(artist, ZoneType.Graveyard);
            game.Services.Zones.MoveCardTo(other, ZoneType.Graveyard);
        }

        var matches = fired.Where(f => ReferenceEquals(f.Ability.Source, artist)).ToArray();
        matches.Select(f => ((CardMovedEvent)f.TriggeringEvent).DepartedCard).Should().Equal(artist, other);
        matches.Should().OnlyContain(f => f.Ability.Controller == game.Carol);
        matches.Select(f => ((TriggeredAbility)f.Ability).SourceObject).Should().OnlyContain(o => o == source);
    }
}
