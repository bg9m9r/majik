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

public sealed class ReplacementBoundaryReviewTests
{
    [Fact]
    public async Task AwaitedReplacementCanCreateAnAwaitedTokenCopy()
    {
        using var game = new TestGame();
        var artist = (Permanent)game.Place(game.Alice, "Blood Artist");
        var land = game.Place(game.Alice, "Forest");
        var bear = game.Place(game.Bob, "Grizzly Bears");
        var fired = game.Record<TriggeredAbilityTriggeredEvent>();
        game.Services.Replacements.Register(new LambdaReplacement<ZoneMoveIntent>(
            (intent, _) => intent.Card == land && intent.ToZone == ZoneType.Graveyard,
            (_, _) => null,
            async (_, _, ctx) =>
            {
                await TokenFactory.CreateCopiesAsync(artist, game.Alice, ctx);
                return null;
            }));
        await game.Services.Zones.MoveCardsToAsync([new(bear, ZoneType.Graveyard), new(land, ZoneType.Graveyard)],
            ResolutionContext.For(game.Alice, null, game.Context(), null));
        land.Zone.Should().Be(ZoneType.Battlefield);
        game.Alice.Zones.Battlefield.GetCards().Count(c => c.Name == "Blood Artist").Should().Be(2);
        fired.Where(e => e.TriggeringEvent is CardMovedEvent m && m.DepartedCard == bear)
            .Select(e => e.Ability.Source).Should().Equal(artist);
    }

    [Fact]
    public async Task AOneShotReplacementKeepsItsTokenWhenAnotherEntryIsReprepared()
    {
        using var game = new TestGame(carol: new(), dave: new());
        var artist = (Permanent)game.Place(game.Alice, "Blood Artist");
        var land = game.Place(game.Alice, "Forest");
        var siege = game.Place(game.Alice, "Invasion of Gobakhan // Lightshield Array", ZoneType.Graveyard);
        var dave = game.Players[3];
        game.Services.Replacements.Register(new LambdaReplacement<ZoneMoveIntent>(
            (intent, _) => intent.Card == land && intent.ToZone == ZoneType.Graveyard,
            (intent, _) => intent,
            (intent, _, _) => { TokenFactory.CreateCopies(artist, game.Alice); return ValueTask.FromResult<ZoneMoveIntent?>(intent); },
            oneShot: true));
        game.Script(game.Alice).QueueChoice(offer =>
        {
            _ = game.Game.ConcedeWhenNextChecked(game.Carol);
            return [game.Carol];
        });
        game.Script(game.Alice).QueueChoice(offer => [dave]);
        await game.Services.Zones.MoveCardsToAsync([new(land, ZoneType.Graveyard), new(siege, ZoneType.Battlefield, game.Alice)],
            ResolutionContext.For(game.Alice, null, game.Context(), null));
        game.Carol.HasLost.Should().BeTrue();
        siege.Zone.Should().Be(ZoneType.Battlefield);
        game.Alice.Zones.Battlefield.GetCards().Count(c => c.Name == "Blood Artist").Should().Be(2);
        land.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public async Task ReplacementCreatingASurvivorsTokenStandsWhenTheDepartingCardsOwnerConcedes()
    {
        using var game = new TestGame(carol: new(), dave: new());
        var dave = game.Players[3];
        game.SetTurn(dave);
        var artist = (Permanent)game.Place(game.Alice, "Blood Artist");
        var forest = game.Place(dave, "Forest");
        var siege = game.Place(game.Alice, "Invasion of Gobakhan // Lightshield Array", ZoneType.Graveyard);
        int applications = 0;
        game.Services.Replacements.Register(new LambdaReplacement<ZoneMoveIntent>(
            (move, _) => move.Card == forest && move.ToZone == ZoneType.Graveyard,
            (_, _) => null,
            async (_, _, ctx) =>
            {
                applications++;
                await TokenFactory.CreateCopiesAsync(artist, game.Alice, ctx);
                return null;
            }, oneShot: true));
        game.Script(game.Alice).QueueChoice(offer =>
        {
            _ = game.Game.ConcedeWhenNextChecked(dave);
            return [dave];
        });
        game.Script(game.Alice).QueueChoice(_ => [game.Bob]);

        await game.Services.Zones.MoveCardsToAsync([new(forest, ZoneType.Graveyard), new(siege, ZoneType.Battlefield, game.Alice)],
            ResolutionContext.For(game.Alice, null, game.Context(), null));

        dave.HasLost.Should().BeTrue();
        applications.Should().Be(1);
        game.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Should().ContainSingle(card => card.IsToken && card.Name == "Blood Artist");
        ((Permanent)siege).BattleProtectorId.Should().Be(game.Bob.Id);
    }

    [Fact]
    public async Task ACompletedReplacementKeepsTheCopyChosenInThePrecedingStep()
    {
        using var game = new TestGame(carol: new(), dave: new());
        var donor = game.Place(game.Alice, "Blood Artist");
        var clone = (Permanent)game.Place(game.Alice, "Clone", ZoneType.Graveyard);
        var siege = game.Place(game.Alice, "Invasion of Gobakhan // Lightshield Array", ZoneType.Graveyard);
        int picks = 0;
        game.Script(game.Alice).QueueFromPile(_ => { picks++; return donor; });
        game.Services.Replacements.Register(new LambdaReplacement<ZoneMoveIntent>(
            (move, _) => move.Card == clone && move.ToZone == ZoneType.Battlefield,
            (move, _) => move with { EntersTapped = true }, oneShot: true));
        game.Script(game.Alice).QueueChoice(offer =>
        {
            _ = game.Game.ConcedeWhenNextChecked(game.Carol);
            return [game.Carol];
        });
        game.Script(game.Alice).QueueChoice(_ => [game.Bob]);

        await game.Services.Zones.MoveCardsToAsync([new(clone, ZoneType.Battlefield, game.Alice), new(siege, ZoneType.Battlefield, game.Alice)],
            ResolutionContext.For(game.Alice, null, game.Context(), null));

        picks.Should().Be(1);
        clone.GetEffectiveName().Should().Be("Blood Artist");
        clone.IsTapped.Should().BeTrue();
        game.Carol.HasLost.Should().BeTrue();
    }

    [Fact]
    public async Task ContributedEntryOfAnEarlierSeatChoosesBeforeTheRemainingSeat()
    {
        using var game = new TestGame(carol: new());
        const string name = "Invasion of Gobakhan // Lightshield Array";
        game.Script(game.Alice).QueueChoice(_ => [game.Bob]);
        var siege = (Permanent)await game.EnterAsync(game.Alice, name);
        var forest = game.Place(game.Alice, "Forest");
        var returning = game.Place(game.Bob, name, ZoneType.Graveyard);
        var choosers = new List<string>();
        game.Script(game.Alice).QueueChoice(_ => { choosers.Add("Alice"); return [game.Carol]; });
        game.Script(game.Bob).QueueChoice(_ => { choosers.Add("Bob"); return [game.Carol]; });
        game.Services.Replacements.Register(new LambdaReplacement<ZoneMoveIntent>(
            (move, _) => move.Card == forest && move.ToZone == ZoneType.Graveyard,
            (move, _) => move,
            async (move, _, ctx) =>
            {
                await TokenFactory.CreateCopiesAsync(siege, game.Alice, ctx);
                return move;
            }));

        await game.Services.Zones.MoveCardsToAsync([new(forest, ZoneType.Graveyard), new(returning, ZoneType.Battlefield, game.Bob)],
            ResolutionContext.For(game.Alice, null, game.Context(), null));

        choosers.Should().Equal("Alice", "Bob");
    }

    [Fact]
    public async Task ConcessionDuringTheContributedSiegesOwnChoiceKeepsOneCopy()
    {
        using var game = new TestGame(carol: new(), dave: new());
        var dave = game.Players[3];
        game.Script(game.Alice).QueueChoice(_ => [game.Bob]);
        var siege = (Permanent)await game.EnterAsync(game.Alice, "Invasion of Gobakhan // Lightshield Array");
        var forest = game.Place(game.Alice, "Forest");
        var calls = 0;
        var moves = game.Record<CardMovedEvent>();
        game.Services.Replacements.Register(new LambdaReplacement<ZoneMoveIntent>(
            (move, _) => move.Card == forest && move.ToZone == ZoneType.Graveyard,
            (move, _) => move,
            async (move, _, ctx) =>
            {
                calls++;
                await TokenFactory.CreateCopiesAsync(siege, game.Alice, ctx);
                return move;
            }, oneShot: true));
        game.Script(game.Alice).QueueChoice(offer =>
        {
            _ = game.Game.ConcedeWhenNextChecked(game.Carol);
            return [game.Carol];
        });
        game.Script(game.Alice).QueueChoice(_ => [dave]);

        var context = ResolutionContext.For(game.Alice, null, game.Context(), null);
        await game.Services.Zones.MoveCardsToAsync([new(forest, ZoneType.Graveyard)], context);

        var copy = game.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Single(p => p.IsToken);
        copy.BattleProtectorId.Should().Be(dave.Id);
        copy.Counters.Count(CounterType.Defense).Should().Be(3);
        var departure = moves.Single(m => m.Card == forest);
        moves.Single(m => m.Card == copy).Simultaneous.Should().NotBeNull().And.BeSameAs(departure.Simultaneous);
        await game.Services.Zones.MoveCardsToAsync([new(forest, ZoneType.Battlefield, game.Alice)], context);
        await game.Services.Zones.MoveCardsToAsync([new(forest, ZoneType.Graveyard)], context);
        calls.Should().Be(1);
    }

    [Fact]
    public async Task OneShotAppliedToAContributedEntrySurvivesAProtectorConcession()
    {
        using var game = new TestGame(carol: new(), dave: new());
        game.SetTurn(game.Alice);
        var artist = (Permanent)game.Place(game.Alice, "Blood Artist");
        var land = game.Place(game.Alice, "Forest");
        var siege = game.Place(game.Bob, "Invasion of Gobakhan // Lightshield Array", ZoneType.Graveyard);
        game.Services.Replacements.Register(new LambdaReplacement<ZoneMoveIntent>(
            (move, _) => move.Card == land && move.ToZone == ZoneType.Graveyard,
            (move, _) => move,
            async (move, _, ctx) =>
            {
                await TokenFactory.CreateCopiesAsync(artist, game.Alice, ctx);
                return move;
            }));
        var applications = 0;
        game.Services.Replacements.Register(new LambdaReplacement<ZoneMoveIntent>(
            (move, _) => move.ToZone == ZoneType.Battlefield && move.Card is Permanent { IsToken: true },
            (move, _) => { applications++; return move with { EntersTapped = true }; },
            oneShot: true));
        game.Script(game.Bob).QueueChoice(_ =>
        {
            game.Game.ConcedeWhenNextChecked(game.Carol);
            return [game.Carol];
        });
        game.Script(game.Bob).QueueChoice(_ => [game.Alice]);

        await game.Services.Zones.MoveCardsToAsync([new(land, ZoneType.Graveyard), new(siege, ZoneType.Battlefield, game.Bob)],
            ResolutionContext.For(game.Alice, null, game.Context(), null));

        applications.Should().Be(1);
        var copy = game.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Single(p => p.IsToken);
        copy.IsTapped.Should().BeTrue();
        ((Permanent)siege).BattleProtectorId.Should().Be(game.Alice.Id);
    }
}
