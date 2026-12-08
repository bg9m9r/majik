using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.TargetingPipeline;

/// <summary>
/// #4602 — "you" in a target requirement is the controller of the spell or
/// ability (CR 109.5), at the choice (CR 601.2c, 602.2b, 603.3d) and at the
/// recheck (CR 608.2b). These cards read it as the player their definition was
/// built for, so after a control change they offered that player's pool.
/// </summary>
public sealed class StolenSourceTargetPoolTests
{
    private static readonly string[] Cards = ["Charming Prince", "Shacklegeist", "Witch Enchanter"];

    [Fact]
    public void CharmingPrince_OffersWhatItsNewControllerOwns()
    {
        var (pool, alices, bobs) = StolenPool("Charming Prince", "Grizzly Bears");

        pool.Should().Contain(bobs, "\"another target creature you own\": you are its controller");
        pool.Should().NotContain(alices);
    }

    [Theory]
    [InlineData("Shacklegeist", "Grizzly Bears")]
    [InlineData("Witch Enchanter", "Mind Stone")]
    public void AnOpponentScopedRequirement_IsReadFromItsNewController(string card, string victim)
    {
        var (pool, alices, bobs) = StolenPool(card, victim);

        pool.Should().Contain(alices, "Alice is an opponent of the player who controls it now");
        pool.Should().NotContain(bobs);
    }

    [Fact]
    public async Task StolenShacklegeist_TapsTheCreatureItsNewControllerChose()
    {
        using var game = new TestGame();
        var source = (Permanent)game.Place(game.Alice, "Shacklegeist");
        game.Place(game.Bob, "Shacklegeist");
        var bear = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        source.ChangeController(game.Bob);
        game.SetTurn(game.Bob);

        (await game.ActivateAsync(game.Bob, source.Abilities.OfType<ActivatedAbility>().Single(), bear))
            .Should().BeTrue();
        await game.ResolveAsync();

        bear.IsTapped.Should().BeTrue("the effect reads the same \"you\" as the target (CR 109.5)");
    }

    [Fact]
    public async Task CharmingPrinceStolenInResponse_StillBlinksWhatTheTriggersControllerOwns()
    {
        using var game = new TestGame();
        var bear = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        game.Script(game.Alice).QueueMode(CharmingPrinceFactory.ModeBlink);
        game.Script(game.Alice).QueueTargets([bear]);

        await EnterThenStealThenResolve(game, "Charming Prince");

        bear.Zone.Should().Be(ZoneType.Exile);
    }

    [Fact]
    public async Task WitchEnchanterStolenInResponse_StillDestroysTheOpponentsArtifact()
    {
        using var game = new TestGame();
        var stone = game.Place(game.Bob, "Mind Stone");
        game.Script(game.Alice).QueueTargets([stone]);

        await EnterThenStealThenResolve(game, "Witch Enchanter");

        stone.Zone.Should().Be(ZoneType.Graveyard);
    }

    private static async Task EnterThenStealThenResolve(TestGame game, string name)
    {
        game.SetTurn(game.Alice);
        var source = (Permanent)game.Enter(game.Alice, name);
        var agents = game.Players.ToDictionary(p => p, p => (IPlayerAgent)game.Script(p));
        await game.Services.Triggers.PutPendingTriggersOnStackAsync(game.Alice, agents, game.Context(game.Alice));
        source.ChangeController(game.Bob);
        await game.ResolveAsync();
    }

    [Fact]
    public void RestlessVinestalk_DoesNotOfferItselfAsTheOtherCreature()
    {
        using var game = new TestGame();
        var land = (Permanent)game.Place(game.Alice, "Restless Vinestalk");
        var bear = game.Place(game.Alice, "Grizzly Bears");
        foreach (var effect in land.Abilities.OfType<ActivatedAbility>()
                     .Single().Effects) effect.Execute();
        land.IsEffectivelyCreature().Should().BeTrue();
        var request = land.Abilities.OfType<TriggeredAbility>().Single().TargetRequests.Single();

        var pool = request.CandidatesIn(game.Context(game.Alice), land);

        pool.Should().Contain(bear).And.NotContain(land, "\"other\" excludes the source (CR 115.1)");
    }

    private static (IReadOnlyList<object> Pool, ICard Alices, ICard Bobs) StolenPool(string name, string other)
    {
        Cards.Should().Contain(name);
        using var game = new TestGame();
        var source = (Permanent)game.Place(game.Alice, name);
        var alices = game.Place(game.Alice, other);
        var bobs = game.Place(game.Bob, other);
        source.ChangeController(game.Bob);

        var request = source.Abilities
            .SelectMany(a => a switch
            {
                ActivatedAbility activated => activated.TargetRequests,
                TriggeredAbility triggered => triggered.TargetRequests,
                _ => [],
            })
            .Single(r => r.MaxTargets > 0);

        return (request.CandidatesIn(game.Context(game.Bob), source), alices, bobs);
    }
}
