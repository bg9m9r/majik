using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Players.Agents;
using Majik.Core.Simulation;
using Majik.Core.Targeting;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.Families;

[Trait("Category", "Guard")]
public sealed class CopiedExileAbilitiesInAGameTests
{
    private static TestSeat Deck() => new(Deck: ["Island", "Forest", "Mountain", "Plains"]);

    private static async Task Cover(TestGame game, Permanent copy, Permanent source)
    {
        var saheeli = await game.EnterAsync(game.Alice, "Saheeli, Sublime Artificer");
        var ability = saheeli.Abilities.OfType<LoyaltyAbility>().Single(a => a.LoyaltyChange == -2);
        game.Script(game.Alice).QueueTargets([copy]);
        game.Script(game.Alice).QueueTargets([source]);
        (await game.ActAsync(game.Alice, new PriorityAction.ActivateLoyaltyAbility(ability, []))).Should().BeTrue();
        await game.ResolveAsync();
        copy.GetEffectiveName().Should().Be(source.Name);
    }

    // CR 607.2a, 707.2, 707.4, 707.7: the resumed pair remembers only its own exile.
    [Fact]
    public async Task ApparitionCopyKeepsBoardStateAndItsExiledCardsOwnerAndManaValueAfterSaheeli()
    {
        using var game = new TestGame(Deck(), Deck());
        var first = game.Place(game.Alice, "Grizzly Bears");
        var second = game.Place(game.Bob, "Hill Giant");
        game.Script(game.Bob).QueueTargets([first]);
        var apparition = await game.EnterAsync(game.Bob, "Skyclave Apparition");
        await game.ResolveAsync();
        first.Zone.Should().Be(ZoneType.Exile);

        game.Script(game.Alice).QueueFromPile(apparition);
        game.Script(game.Alice).QueueTargets([second]);
        var copy = (Creature)await game.EnterAsync(game.Alice, "Phyrexian Metamorph");
        await game.ResolveAsync();
        second.Zone.Should().Be(ZoneType.Exile);

        var triggers = copy.Abilities.OfType<TriggeredAbility>().ToList();
        triggers.Should().HaveCount(2);

        var overlay = (Creature)game.Place(game.Alice, "Serra Angel");
        copy.Counters.Add(CounterType.PlusOnePlusOne, 2);
        overlay.Counters.Add(CounterType.PlusOnePlusOne, 3);
        var aura = (Permanent)game.Place(game.Alice, "Curiosity", ZoneType.Hand);
        game.AddMana(game.Alice, "U");
        (await game.CastAsync(game.Alice, aura, copy)).Should().BeTrue();
        await game.ResolveAsync();
        var shock = game.Place(game.Alice, "Shock", ZoneType.Hand);
        game.AddMana(game.Alice, "R");
        (await game.CastAsync(game.Alice, shock, copy)).Should().BeTrue();
        await game.ResolveAsync();

        await Cover(game, copy, overlay);
        (copy.Power, copy.Toughness, copy.MarkedDamage).Should().Be((6, 6, 2));
        aura.AttachedTo.Should().BeSameAs(copy);
        copy.Abilities.Should().NotIntersectWith(triggers);
        overlay.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(3);
        overlay.MarkedDamage.Should().Be(0);
        await game.RunTurnAsync(game.Alice);
        copy.GetEffectiveName().Should().Be("Skyclave Apparition");
        (copy.Power, copy.Toughness, copy.MarkedDamage).Should().Be((4, 4, 0));
        aura.AttachedTo.Should().BeSameAs(copy);
        foreach (var trigger in triggers) copy.Abilities.Should().Contain(trigger);
        game.Services.Zones.MoveCard(copy, ZoneType.Battlefield, ZoneType.Graveyard);
        await game.ResolveAsync();
        var token = game.Bob.Zones.Battlefield.GetCards().OfType<Creature>().Single(c => c.IsToken);
        (token.GetEffectiveName(), token.Power, token.Toughness).Should().Be(("Illusion", 4, 4));
        game.Alice.Zones.Battlefield.GetCards().OfType<Creature>().Should().NotContain(c => c.IsToken);
        game.Services.Zones.MoveCard(apparition, ZoneType.Battlefield, ZoneType.Graveyard);
        await game.ResolveAsync();
        var other = game.Alice.Zones.Battlefield.GetCards().OfType<Creature>().Single(c => c.IsToken);
        (other.GetEffectiveName(), other.Power, other.Toughness).Should().Be(("Illusion", 2, 2));
        (first.Zone, second.Zone).Should().Be((ZoneType.Exile, ZoneType.Exile));
    }

    // CR 707.7: the second pair has never exiled a card, even on this same battlefield object.
    [Theory]
    [InlineData("Leonin Relic-Warder")]
    [InlineData("Skyclave Apparition")]
    public async Task ASecondCopyEffectCannotReadTheFirstPairsExile(string coveringCard)
    {
        using var game = new TestGame(Deck(), Deck());
        var target = game.Place(game.Bob, "Hill Giant");
        var original = game.Place(game.Bob, "Skyclave Apparition");
        game.Script(game.Alice).QueueFromPile(original);
        game.Script(game.Alice).QueueTargets([target]);
        var copy = (Permanent)await game.EnterAsync(game.Alice, "Phyrexian Metamorph");
        await game.ResolveAsync();
        target.Zone.Should().Be(ZoneType.Exile);

        var covering = (Permanent)game.Place(game.Alice, coveringCard);
        await Cover(game, copy, covering);
        game.Services.Zones.MoveCard(copy, ZoneType.Battlefield, ZoneType.Graveyard);
        await game.ResolveAsync();
        target.Zone.Should().Be(ZoneType.Exile);
        game.Bob.Zones.Battlefield.GetCards().OfType<Creature>().Should().NotContain(c => c.IsToken);
    }

    [Fact]
    public async Task MimeoplasmsCopyAbilityCannotTargetTheEarlierApparitionsExile()
    {
        using var game = new TestGame(Deck(), Deck());
        var target = game.Place(game.Bob, "Hill Giant");
        var apparition = game.Place(game.Bob, "Skyclave Apparition");
        game.Script(game.Alice).QueueFromPile(apparition);
        game.Script(game.Alice).QueueTargets([target]);
        var copy = (Permanent)await game.EnterAsync(game.Alice, "Phyrexian Metamorph");
        await game.ResolveAsync();
        target.Zone.Should().Be(ZoneType.Exile);

        game.Place(game.Alice, "Mirror Box");
        var mimeoplasm = (Permanent)game.Place(game.Alice, "Mimeoplasm, Revered One");
        mimeoplasm.Counters.Add(CounterType.PlusOnePlusOne, 1);
        copy.Counters.Add(CounterType.PlusOnePlusOne, 2);
        await Cover(game, copy, mimeoplasm);
        var ability = copy.Abilities.OfType<ActivatedAbility>().Single(a => a.TargetRequests.Count == 1);
        TargetEvaluator.Candidates(ability.TargetRequests.Single().Spec, game.Context(), new TargetChooser(game.Alice, copy))
            .Should().BeEmpty();
    }

    // CR 610.3: after the exile resolves, only the departure of that battlefield object ends it.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CasketsExileDurationEndsOnDepartureEvenWhileCovered(bool expireBeforeLeaving)
    {
        using var game = new TestGame(Deck(), Deck());
        var first = game.Place(game.Alice, "Grizzly Bears");
        var second = game.Place(game.Bob, "Runeclaw Bear");
        game.Script(game.Bob).QueueTargets([first]);
        var casket = await game.EnterAsync(game.Bob, "Glass Casket");
        await game.ResolveAsync();
        game.Script(game.Alice).QueueFromPile(casket);
        game.Script(game.Alice).QueueTargets([second]);
        var steel = (Permanent)await game.EnterAsync(game.Alice, "Sculpting Steel");
        await game.ResolveAsync();
        (first.Zone, second.Zone).Should().Be((ZoneType.Exile, ZoneType.Exile));

        var ring = (Permanent)game.Place(game.Alice, "Sol Ring");
        await Cover(game, steel, ring);
        if (expireBeforeLeaving)
        {
            await game.RunTurnAsync(game.Alice);
            steel.GetEffectiveName().Should().Be("Glass Casket");
        }
        // The simulated position has the same outstanding duration on its own object.
        var independent = GameStateCloner.Clone(game.Players);
        foreach (var simulation in new[] { GameStateCloner.Clone(game.Players), independent })
        {
            var owner = simulation.PlayerMap[game.Alice];
            var simulated = owner.Game!;
            using (simulated.EnterScope())
            {
                simulation.CardMap[second.InstanceId].Zone.Should().Be(ZoneType.Exile);
                await simulated.Services.Zones.MoveCardAsync(simulation.CardMap[steel.InstanceId],
                    ZoneType.Battlefield, ZoneType.Graveyard, ResolutionContext.For(owner, null, null, chosenTargets: null));
                simulation.CardMap[second.InstanceId].Zone.Should().Be(ZoneType.Battlefield);
                simulation.CardMap[first.InstanceId].Zone.Should().Be(ZoneType.Exile);
            }
        }
        second.Zone.Should().Be(ZoneType.Exile);

        await game.Services.Zones.MoveCardAsync(steel, ZoneType.Battlefield, ZoneType.Graveyard,
            ResolutionContext.For(game.Alice, null, null, chosenTargets: null));
        second.Zone.Should().Be(ZoneType.Battlefield);
        first.Zone.Should().Be(ZoneType.Exile);
    }
}
