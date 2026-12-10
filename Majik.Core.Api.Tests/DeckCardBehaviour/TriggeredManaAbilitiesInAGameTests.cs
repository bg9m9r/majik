using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

[Trait("Category", "Guard")]
public sealed class TriggeredManaAbilitiesInAGameTests
{
    [Theory]
    [InlineData("Utopia Sprawl")]
    [InlineData("Fertile Ground")]
    [InlineData("Overgrowth")]
    public async Task EnchantedForest_CanPayForLeatherbackBaloth(string name)
    {
        using var game = new TestGame();
        var forest = (Permanent)game.Place(game.Alice, "Forest");
        var aura = (Permanent)game.Enter(game.Alice, name);
        aura.AttachedTo.Should().BeSameAs(forest);
        var other = (Permanent)game.Place(game.Alice, "Forest");
        forest.IsTapped.Should().BeFalse();
        other.IsTapped.Should().BeFalse();
        game.Alice.ManaPool.IsEmpty.Should().BeTrue();

        var baloth = game.Place(game.Alice, "Leatherback Baloth", ZoneType.Hand);
        (await game.CastAsync(game.Alice, baloth)).Should().BeTrue();
        game.Services.Stack.GetAll().Should().ContainSingle();
        await game.ResolveAsync();
        baloth.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Sprawl_ResolvesImmediatelyForTheLandsController(bool opponentOwnsAura)
    {
        using var game = new TestGame(carol: new());
        var forest = (Permanent)game.Place(game.Alice, "Forest");
        var aura = (Permanent)game.Enter(opponentOwnsAura ? game.Bob : game.Alice, "Utopia Sprawl");
        aura.AttachedTo.Should().BeSameAs(forest);

        var ability = forest.Abilities.OfType<IManaAbility>().Single();
        (await game.ActAsync(game.Alice, new PriorityAction.ActivateManaAbility(forest, ability)))
            .Should().BeTrue();

        game.Alice.ManaPool.Green.Should().Be(2);
        game.Bob.ManaPool.IsEmpty.Should().BeTrue();
        game.Carol.ManaPool.IsEmpty.Should().BeTrue();
        game.Services.Triggers.PendingCount.Should().Be(0);
        game.Services.Stack.GetAll().Should().BeEmpty();
    }
}
