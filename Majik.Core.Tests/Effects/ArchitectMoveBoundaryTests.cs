using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Services;
using Majik.Core.Tokens;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Effects;

public sealed class ArchitectMoveBoundaryTests
{
    private sealed class ReplaceMove(Card card, ZoneType? destination, Action apply) : IReplacementEffect<ZoneMoveIntent>
    {
        public object Tag => this;
        public bool OneShot => false;
        public bool Applies(ZoneMoveIntent intent, IReadOnlyList<object> history) =>
            ReferenceEquals(intent.Card, card) && intent.ToZone == ZoneType.Graveyard;
        public ZoneMoveIntent? Preview(ZoneMoveIntent intent, IReadOnlyList<object> history) =>
            destination is { } zone ? intent with { ToZone = zone } : null;
        public ZoneMoveIntent? Replace(ZoneMoveIntent intent, IReadOnlyList<object> history)
        {
            apply();
            return Preview(intent, history);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CreatingABloodArtistInsteadOfOneDepartureDoesNotLetItLookBackAtTheOther(bool awaited)
    {
        using var game = new TestGame();
        var artist = (Permanent)game.Place(game.Alice, "Blood Artist");
        var bear = game.Place(game.Bob, "Grizzly Bears");
        var forest = game.Place(game.Bob, "Forest");
        IReadOnlyList<Permanent>? created = null;
        game.Services.Replacements.Register(new ReplaceMove(forest, null,
            () => created = TokenFactory.CreateCopies(artist, game.Alice)));
        var fired = game.Record<TriggeredAbilityTriggeredEvent>();
        ZoneMove[] moves = [new(bear, ZoneType.Graveyard), new(forest, ZoneType.Graveyard)];
        if (awaited)
            await game.Services.Zones.MoveCardsToAsync(moves, ResolutionContext.For(game.Alice, null, game.Context(), chosenTargets: null));
        else
            game.Services.Zones.MoveCardsTo(moves);

        forest.Zone.Should().Be(ZoneType.Battlefield);
        bear.Zone.Should().Be(ZoneType.Graveyard);
        var newArtist = created.Should().ContainSingle().Which;
        newArtist.Zone.Should().Be(ZoneType.Battlefield);
        fired.Where(f => f.TriggeringEvent is CardMovedEvent m && ReferenceEquals(m.DepartedCard, bear))
            .Select(f => f.Ability.Source).Should().Equal(artist);
    }

    [Fact]
    public async Task ADyingHeartfireHeroUsesItsPowerAfterReplacementsSettle()
    {
        using var game = new TestGame();
        var hero = (Permanent)game.Place(game.Alice, "Heartfire Hero");
        var forest = game.Place(game.Alice, "Forest");
        game.Services.Replacements.Register(new ReplaceMove(forest, ZoneType.Exile,
            () => CountersService.Add(hero, CounterType.PlusOnePlusOne)));
        var life = game.Bob.LifeTotal;
        game.Services.Zones.MoveCardsTo([new(hero, ZoneType.Graveyard), new(forest, ZoneType.Graveyard)]);
        await game.ResolveAsync();
        game.Bob.LifeTotal.Should().Be(life - 2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TwoGraveyardDeparturesTriggerRootsOncePerEvent(bool simultaneous)
    {
        using var game = new TestGame();
        var roots = game.Place(game.Alice, "Insidious Roots");
        var one = game.Place(game.Alice, "Memnite", ZoneType.Graveyard);
        var two = game.Place(game.Alice, "Grizzly Bears", ZoneType.Graveyard);
        var fired = game.Record<TriggeredAbilityTriggeredEvent>();
        if (simultaneous)
            game.Services.Zones.MoveCardsTo([new(one, ZoneType.Exile), new(two, ZoneType.Exile)]);
        else
        {
            game.Services.Zones.MoveCardTo(one, ZoneType.Exile);
            game.Services.Zones.MoveCardTo(two, ZoneType.Exile);
        }
        fired.Count(e => ReferenceEquals(e.Ability.Source, roots)).Should().Be(simultaneous ? 1 : 2);
    }

    [Fact]
    public void RepeatingDelayedTriggerSeesBothDeathsWithoutChoosingAnOccurrence()
    {
        using var game = new TestGame();
        var source = game.Place(game.Alice, "Forest");
        var a = game.Place(game.Alice, "Grizzly Bears");
        var b = game.Place(game.Bob, "Grizzly Bears");
        var watched = About.Watching(a, b);
        var delayed = new RepeatingDelayedTriggeredAbility(source, game.Alice, Triggers.OnDies(watched), watched);
        game.Services.Triggers.RegisterDelayed(delayed);
        var firings = game.Record<TriggeredAbilityTriggeredEvent>();
        game.Services.Zones.MoveCardsTo([new(a, ZoneType.Graveyard), new(b, ZoneType.Graveyard)]);
        firings.Select(e => ((CardMovedEvent)e.TriggeringEvent).DepartedCard).Should().Equal(a, b);
        game.Services.Triggers.IsRegistered(delayed).Should().BeTrue();
    }
    [Fact]
    public void ARevealedHandCardMovingToTheLibraryIsVisibleToEveryPlayer()
    {
        using var game = new TestGame(carol: new TestSeat());
        var watcher = game.Place(game.Alice, "Forest");
        var hand = game.Place(game.Bob, "Grizzly Bears", ZoneType.Hand);
        var ability = new TriggeredAbility(watcher, game.Alice,
            Triggers.OnVisibleObjectPutIntoHandOrLibrary((move, _) => ReferenceEquals(move.Card, hand)));
        game.Services.Triggers.RegisterTriggeredAbility(ability);
        using var reveal = HandReveals.RevealToAll([hand]);
        var fired = game.Record<TriggeredAbilityTriggeredEvent>();
        game.Services.Zones.MoveCardsTo([new(watcher, ZoneType.Exile), new(hand, ZoneType.Library)]);
        fired.Should().ContainSingle(e => ReferenceEquals(e.Ability, ability));
    }
}
