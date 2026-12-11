using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Simulation;
using Majik.Core.Tokens;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Effects;

public sealed class CopiedSelfTriggersInAGameTests
{
    [Theory]
    [InlineData("Doomed Traveler", "Spirit", false)]
    [InlineData("Doomed Traveler", "Spirit", true)]
    [InlineData("Doomed Dissenter", "Zombie", false)]
    [InlineData("Blood Artist", null, false)]
    [InlineData("Blood Artist", null, true)]
    public async Task ACopySeesItsOwnDeath(string name, string? created, bool becomesCopy)
    {
        using var game = new TestGame();
        var donor = (Permanent)game.Place(game.Bob, name);
        var copy = becomesCopy
            ? await EnterClone(game, donor)
            : TokenFactory.CreateCopies(donor, game.Alice).Single();
        var departures = game.Record<TriggeredAbilityTriggeredEvent>();
        var copyObject = copy.Ref;
        var trigger = copy.Abilities.OfType<TriggeredAbility>().Single();

        game.Leave(copy, ZoneType.Graveyard);

        var death = departures.Where(e => e.TriggeringEvent is CardMovedEvent move && ReferenceEquals(move.Card, copy)).ToArray();
        death.Should().HaveCount(created is null ? 2 : 1);
        death.Should().ContainSingle(e => ReferenceEquals(e.Ability.Source, copy));
        if (created is null) death.Should().ContainSingle(e => ReferenceEquals(e.Ability.Source, donor));
        trigger.SourceObject.Should().Be(copyObject);

        if (created is null)
        {
            game.Script(game.Alice).QueueTargets([game.Bob]);
            game.Script(game.Bob).QueueTargets([game.Bob]);
        }

        await game.ResolveAsync();

        if (created is not null)
        {
            game.Alice.Zones.Battlefield.GetCards().Should().ContainSingle(c => c.Name == created);
            game.Bob.Zones.Battlefield.GetCards().Should().NotContain(c => c.Name == created);
        }
        else
        {
            game.Alice.LifeTotal.Should().Be(21);
            game.Bob.LifeTotal.Should().Be(19);
        }
    }

    [Fact]
    public async Task TheDeathEffectReadsTheCopyAsItLastExisted()
    {
        using var game = new TestGame();
        var donor = (Permanent)game.Place(game.Bob, "Hangarback Walker");
        donor.Counters.Add(CounterType.PlusOnePlusOne, 1);
        var copy = TokenFactory.CreateCopies(donor, game.Alice).Single();
        copy.Counters.Add(CounterType.PlusOnePlusOne, 3);

        game.Leave(copy, ZoneType.Graveyard);
        await game.ResolveAsync();

        game.Alice.Zones.Battlefield.GetCards().Count(c => c.Name == "Thopter").Should().Be(3);
        game.Bob.Zones.Battlefield.GetCards().Should().ContainSingle().Which.Should().BeSameAs(donor);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACopyExcludesItselfFromAnotherCreatureDies(bool becomesCopy)
    {
        using var game = new TestGame();
        var donor = (Permanent)game.Place(game.Bob, "Spiteful Prankster");
        var copy = becomesCopy ? BecomeCopy(game, donor) : TokenFactory.CreateCopies(donor, game.Alice).Single();
        var departures = game.Record<TriggeredAbilityTriggeredEvent>();

        game.Leave(copy, ZoneType.Graveyard);

        departures.Select(e => e.Ability.Source).Should().Equal(donor);
    }

    [Fact]
    public void AnEndedCopyDoesNotSeeItsDeath()
    {
        using var game = new TestGame();
        var donor = (Permanent)game.Place(game.Bob, "Doomed Traveler");
        var copy = BecomeCopy(game, donor);
        game.Services.Effects.ExpireEndOfTurn();
        var departures = game.Record<TriggeredAbilityTriggeredEvent>();

        game.Leave(copy, ZoneType.Graveyard);

        departures.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ATokenLooksBackAtTheCopyThatWasShowingAsItDied(bool overlayEnded)
    {
        using var game = new TestGame();
        var donor = (Permanent)game.Place(game.Bob, "Doomed Traveler");
        var token = TokenFactory.CreateCopies(donor, game.Alice).Single();
        var bears = (Permanent)game.Place(game.Bob, "Grizzly Bears");
        CopyEffects.RegisterCopy(game.Services.Effects, token, bears, expiresAtEndOfTurn: true);
        if (overlayEnded) game.Services.Effects.ExpireEndOfTurn();
        var departures = game.Record<TriggeredAbilityTriggeredEvent>();

        game.Leave(token, ZoneType.Graveyard);

        if (overlayEnded) departures.Should().ContainSingle(e => ReferenceEquals(e.Ability.Source, token));
        else departures.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AGameForkUsesItsOwnCopyAsTheSource(bool becomesCopy)
    {
        using var game = new TestGame();
        var donor = (Permanent)game.Place(game.Bob, "Doomed Traveler");
        var copy = becomesCopy ? BecomeCopy(game, donor) : TokenFactory.CreateCopies(donor, game.Alice).Single();
        var fork = GameStateCloner.Clone(game.Players);
        var forkedCopy = (Permanent)fork.CardMap[copy.InstanceId];
        var forkedGame = fork.PlayerFor(game.Alice).Game!;
        var departures = new List<TriggeredAbilityTriggeredEvent>();
        forkedGame.Services.EventBus.Subscribe<TriggeredAbilityTriggeredEvent>(departures.Add);

        using (forkedGame.EnterScope())
            forkedGame.Services.Zones.MoveCard(forkedCopy, ZoneType.Battlefield, ZoneType.Graveyard);

        departures.Select(e => e.Ability.Source).Should().Equal(forkedCopy);
        copy.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    public async Task EachBloodArtistSeesEveryDeathInTheSameSweep()
    {
        using var game = new TestGame();
        var donor = (Permanent)game.Place(game.Bob, "Blood Artist");
        var copies = TokenFactory.CreateCopies(donor, game.Alice, 2).ToArray();
        Permanent[] artists = [copies[0], donor, copies[1]];
        var fired = game.Record<TriggeredAbilityTriggeredEvent>();

        using var scope = game.Game.EnterScope();
        await game.Services.Zones.MoveCardsToAsync(artists.Select(card =>
            new Majik.Core.Services.ZoneMove(card, ZoneType.Graveyard)).ToArray(), ResolutionContext.For(game.Alice, null, game.Context(), chosenTargets: null));

        foreach (var artist in artists)
            fired.Where(e => ReferenceEquals(e.Ability.Source, artist))
                .Select(e => ((CardMovedEvent)e.TriggeringEvent).DepartedCard)
                .Should().BeEquivalentTo(artists, "CR 603.10a looks back before the whole event");
    }

    [Theory]
    [Trait("Category", "Guard")]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void FromAnywhereUsesTheTextOfTheObjectInTheGraveyard(bool tokenPrintedAsKozilek, bool sweep)
    {
        using var game = new TestGame();
        var kozilek = (Permanent)game.Place(game.Bob, "Kozilek, Butcher of Truth");
        var bear = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        var copy = TokenFactory.CreateCopies(tokenPrintedAsKozilek ? kozilek : bear, game.Alice).Single();
        if (tokenPrintedAsKozilek)
            game.Services.Effects.Register(AbilityEffects.LoseAll(copy));
        else
            CopyEffects.RegisterCopy(game.Services.Effects, copy, kozilek, expiresAtEndOfTurn: true);
        var fired = game.Record<TriggeredAbilityTriggeredEvent>();

        if (sweep)
        {
            using var together = game.Services.Zones.Simultaneously();
            game.Services.Zones.MoveCardTo(copy, ZoneType.Graveyard);
            game.Services.Zones.MoveCardTo(bear, ZoneType.Graveyard);
        }
        else game.Leave(copy, ZoneType.Graveyard);

        fired.Count(e => ReferenceEquals(e.Ability.Source, copy)).Should().Be(tokenPrintedAsKozilek ? 1 : 0,
            "CR 603.6c judges a graveyard-from-anywhere trigger after the move");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASuppressedTokenHasNoDiesTrigger(bool faceDown)
    {
        using var game = new TestGame();
        var donor = (Permanent)game.Place(game.Bob, "Doomed Traveler");
        var copy = TokenFactory.CreateCopies(donor, game.Alice).Single();
        if (faceDown) copy.MarkFaceDown();
        else game.Services.Effects.Register(AbilityEffects.LoseAll(copy));
        var fired = game.Record<TriggeredAbilityTriggeredEvent>();
        game.Leave(copy, ZoneType.Graveyard);
        fired.Should().BeEmpty();
    }

    [Theory]
    [InlineData(ZoneType.Exile)]
    [InlineData(ZoneType.Hand)]
    public async Task TheControllerOfAStolenTokenGetsItsLeavesTrigger(ZoneType destination)
    {
        using var game = new TestGame();
        var donor = (Permanent)game.Place(game.Bob, "Thragtusk");
        var copy = TokenFactory.CreateCopies(donor, game.Alice).Single();
        copy.SetController(game.Bob);
        var fired = game.Record<TriggeredAbilityTriggeredEvent>();
        game.Leave(copy, destination);
        game.CheckStateBasedActions();
        await game.ResolveAsync();
        fired.Where(e => ReferenceEquals(e.Ability.Source, copy) && e.TriggeringEvent is CardMovedEvent)
            .Should().ContainSingle();
        game.Bob.Zones.Battlefield.GetCards().Should().ContainSingle(c => c.Name == "Beast");
    }

    [Fact]
    public async Task AReversedSacrificeLeavesTheTokenAndItsDeathTriggerIntact()
    {
        using var game = new TestGame();
        var donor = (Permanent)game.Place(game.Bob, "Doomed Traveler");
        var token = TokenFactory.CreateCopies(donor, game.Alice).Single();
        var host = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        var fail = new ActivatedAbility(host, game.Alice, costs: [
            Majik.Core.Costs.AdditionalCost.Sacrifice(token), Majik.Core.Costs.AdditionalCost.Tap(token)]);
        host.AddAbility(fail);
        game.SetTurn(game.Alice);
        var before = token.Ref;
        (await game.ActivateAsync(game.Alice, fail)).Should().BeFalse();
        token.Zone.Should().Be(ZoneType.Battlefield);
        token.Ref.Should().Be(before);
        game.Services.Triggers.PendingCount.Should().Be(0);
        await game.ResolveAsync();
        game.Alice.Zones.Battlefield.GetCards().Should().NotContain(c => c.Name == "Spirit");
        game.Leave(token, ZoneType.Graveyard);
        await game.ResolveAsync();
        game.Alice.Zones.Battlefield.GetCards().Should().ContainSingle(c => c.Name == "Spirit");
    }

    [Fact]
    public void ATokenKirdApeUsesItsControllersForest()
    {
        using var game = new TestGame();
        game.Place(game.Alice, "Forest");
        var donor = (Permanent)game.Place(game.Bob, "Kird Ape");
        var copy = TokenFactory.CreateCopies(donor, game.Alice).Single();
        copy.GetEffectivePower().Should().Be(2);
        donor.GetEffectivePower().Should().Be(1);
    }

    [Fact]
    public void ATokenBorosReckonerTriggersWhenItTakesDamage()
    {
        using var game = new TestGame();
        var donor = (Permanent)game.Place(game.Bob, "Boros Reckoner");
        var copy = TokenFactory.CreateCopies(donor, game.Alice).Single();
        var fired = game.Record<TriggeredAbilityTriggeredEvent>();
        using (game.Game.EnterScope()) Majik.Core.Primitives.Fx.DealDamageAny(copy, 2, donor);
        fired.Select(e => e.Ability.Source).Should().Equal(copy);
    }

    [Fact]
    public void ATokenConclaveMentorReplacesACounterForItsOwnController()
    {
        using var game = new TestGame();
        using var scope = game.Game.EnterScope();
        var mentor = (Permanent)game.Place(game.Bob, "Conclave Mentor");
        var bear = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        var token = TokenFactory.CreateCopies(mentor, game.Alice).Single();
        Majik.Core.Services.CountersService.Add(bear, CounterType.PlusOnePlusOne, 1);
        bear.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(2);
        game.Leave(token, ZoneType.Exile);
        Majik.Core.Services.CountersService.Add(bear, CounterType.PlusOnePlusOne, 1);
        bear.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(3);
    }

    [Fact]
    public void AStolenKozilekTokenTriggersFromItsOwnersGraveyard()
    {
        using var game = new TestGame();
        var original = (Permanent)game.Place(game.Bob, "Kozilek, Butcher of Truth");
        var token = TokenFactory.CreateCopies(original, game.Alice).Single();
        token.SetController(game.Bob);
        var fired = game.Record<TriggeredAbilityTriggeredEvent>();

        game.Leave(token, ZoneType.Graveyard);

        var shuffle = fired.Single(e => ReferenceEquals(e.Ability.Source, token)).Ability;
        shuffle.Controller.Should().BeSameAs(game.Alice, "the owner controls a trigger from the graveyard");
        ((TriggeredAbility)shuffle).SourceObject.Should().Be(token.Ref);
    }

    [Fact]
    [Trait("Category", "Guard")]
    public void AStolenWorldspineWurmTokenHasADiesTriggerAndAnArrivalTrigger()
    {
        using var game = new TestGame();
        var donor = (Permanent)game.Place(game.Alice, "Worldspine Wurm");
        var token = TokenFactory.CreateCopies(donor, game.Alice).Single();
        token.ChangeController(game.Bob);
        var graveyardObject = token.Ref;
        var fired = game.Record<TriggeredAbilityTriggeredEvent>();

        game.Leave(token, ZoneType.Graveyard);

        var abilities = fired.Select(e => e.Ability).OfType<TriggeredAbility>().ToArray();
        abilities.Should().HaveCount(2).And.OnlyContain(a => ReferenceEquals(a.Source, token));
        abilities.Single(a => a.SourceObject == graveyardObject).Controller.Should().BeSameAs(game.Bob);
        abilities.Single(a => a.SourceObject == token.Ref).Controller.Should().BeSameAs(game.Alice);
    }

    [Fact]
    [Trait("Category", "Guard")]
    public void ThreeCopiedTravelersEachFireOnceInTheSameSweep()
    {
        using var game = new TestGame();
        var donor = (Permanent)game.Place(game.Alice, "Doomed Traveler");
        var copies = TokenFactory.CreateCopies(donor, game.Alice, 3);
        var fired = game.Record<TriggeredAbilityTriggeredEvent>();

        using (game.Services.Zones.Simultaneously())
            foreach (var copy in copies) game.Services.Zones.MoveCardTo(copy, ZoneType.Graveyard);

        fired.Select(e => e.Ability.Source).Should().BeEquivalentTo(copies);
    }

    private static Permanent BecomeCopy(TestGame game, Permanent donor)
    {
        var copy = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        CopyEffects.RegisterCopy(game.Services.Effects, copy, donor, expiresAtEndOfTurn: true);
        return copy;
    }

    private static async Task<Permanent> EnterClone(TestGame game, Permanent donor)
    {
        game.Script(game.Alice).QueueFromPile(donor);
        return (Permanent)await game.EnterAsync(game.Alice, "Clone");
    }
}
