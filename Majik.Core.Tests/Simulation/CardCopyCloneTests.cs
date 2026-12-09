using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Simulation;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Simulation;

/// <summary>
/// #5200 — a copy of a game knows a copy of a card for what it is (CR 707.12,
/// 704.5e), and may cast a card from a graveyard by its printed cost
/// (CR 601.3) as the live game may.
/// </summary>
public sealed class CardCopyCloneTests
{
    private readonly TestGame _game = new();

    [Fact]
    public void ACopiedGame_KeepsTheCardCopy_AndThePrintedGraveyardCastCost()
    {
        var alice = _game.Alice;
        var demilich = (Card)_game.Game.CreateCard(alice, "Demilich");
        _game.Place(alice, demilich, ZoneType.Graveyard);
        var copy = (Card)_game.Game.CreateCard(alice, "Lightning Bolt");
        copy.IsCardCopy = true;
        _game.Place(alice, copy, ZoneType.Exile);

        var cloned = GameStateCloner.Clone(new[] { alice });

        var simulated = (Card)cloned.CardMap[demilich.InstanceId];
        simulated.Should().NotBeSameAs(demilich);
        simulated.PrintedGraveyardCastCost.Should().NotBeNull().And.Be(demilich.PrintedGraveyardCastCost);
        simulated.IsCardCopy.Should().BeFalse();
        ((Card)cloned.CardMap[copy.InstanceId]).IsCardCopy.Should().BeTrue();
    }
}
