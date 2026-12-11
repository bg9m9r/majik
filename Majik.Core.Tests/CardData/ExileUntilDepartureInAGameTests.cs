using Majik.Core.Abilities;
using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.CardData;

public class ExileUntilDepartureInAGameTests
{
    [Theory]
    [InlineData("Borrowed Time")]
    [InlineData("Cast Out")]
    [InlineData("Conclave Tribunal")]
    [InlineData("Leyline Binding")]
    [InlineData("Sheltered by Ghosts")]
    [InlineData("Touch the Spirit Realm")]
    [InlineData("Werefox Bodyguard")]
    public async Task LeavingReturnsTheExiledCreatureImmediatelyUnderItsOwnersControl(string name)
    {
        using var game = new TestGame();
        var bears = game.Place(game.Bob, (Creature)game.Game.CreateCard(game.Alice, "Grizzly Bears"));
        bears.Controller.Should().BeSameAs(game.Bob);
        bears.Owner.Should().BeSameAs(game.Alice);

        game.Script(game.Alice).QueueTargets([bears]);
        var source = EnterSource(game, name);
        await game.ResolveAsync();
        source.Zone.Should().Be(ZoneType.Battlefield);
        game.Alice.Zones.Exile.GetCards().Should().Contain(bears);

        await game.Services.Zones.MoveCardAsync(source, ZoneType.Battlefield, ZoneType.Graveyard,
            ResolutionContext.For(game.Alice, null, null, chosenTargets: null));

        // CR 610.3, 610.3c: check before passing priority or resolving anything else.
        bears.Zone.Should().Be(ZoneType.Battlefield);
        bears.Controller.Should().BeSameAs(game.Alice);
        game.Alice.Zones.Battlefield.GetCards().Should().Contain(bears);
        game.Bob.Zones.Battlefield.GetCards().Should().NotContain(bears);
        game.Alice.Zones.Exile.GetCards().Should().NotContain(bears);
    }

    [Theory]
    [InlineData("Borrowed Time")]
    [InlineData("Cast Out")]
    [InlineData("Leyline Binding")]
    [InlineData("Sheltered by Ghosts")]
    public async Task LeavingAfterFindingNoLegalTargetLeavesOtherExiledCardsAlone(string name)
    {
        using var game = new TestGame();
        var bears = game.Place(game.Bob, "Grizzly Bears", ZoneType.Exile);
        var source = EnterSource(game, name);
        await game.ResolveAsync();
        source.Zone.Should().Be(ZoneType.Battlefield);

        await game.Services.Zones.MoveCardAsync(source, ZoneType.Battlefield, ZoneType.Graveyard,
            ResolutionContext.For(game.Alice, null, null, chosenTargets: null));
        await game.ResolveAsync();

        game.Bob.Zones.Exile.GetCards().Should().Contain(bears);
        game.Bob.Zones.Battlefield.GetCards().Should().BeEmpty();
    }

    private static Permanent EnterSource(TestGame game, string name)
    {
        // Sheltered by Ghosts must enchant a creature its incoming controller controls.
        var host = game.Place(game.Alice, "Hill Giant");
        var source = (Permanent)game.Enter(game.Alice, name);
        if (source.HasSubtype(CardSubtype.Aura))
            source.Enchanted.Should().BeSameAs(host);
        return source;
    }
}
