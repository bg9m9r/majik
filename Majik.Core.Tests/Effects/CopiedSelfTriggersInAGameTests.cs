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
