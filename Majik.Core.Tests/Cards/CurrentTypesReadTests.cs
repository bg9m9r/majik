using FluentAssertions;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.Cards;

/// <summary>
/// #4467 — <see cref="CurrentTypes.HasType"/> / <see cref="CurrentTypes.HasSubtype"/>,
/// the reads BannedSymbols.txt names in place of <c>card.HasType</c>.
/// </summary>
public sealed class CurrentTypesReadTests
{
    [Fact]
    public void PermanentOnBattlefield_AnswersFromTheLayers()
    {
        var alice = new Player("Alice");
        var effects = new ContinuousEffectsService();
        var land = new Land("Mutavault") { Owner = alice, Controller = alice, Zone = ZoneType.Battlefield, ActiveEffects = effects };

        CurrentTypes.HasType(land, CardType.Creature).Should().BeFalse();

        AnimateLandEffect.Register(effects, land, CardSubtype.Elemental, 2, 2, grantsHaste: false);

        CurrentTypes.HasType(land, CardType.Creature).Should().BeTrue("CR 613.1d");
        CurrentTypes.HasType(land, CardType.Land).Should().BeTrue();
        CurrentTypes.HasSubtype(land, CardSubtype.Elemental).Should().BeTrue();
    }

    [Fact]
    public void CardOffTheBattlefield_AnswersFromTheCard()
    {
        var alice = new Player("Alice");
        var bears = new Creature("Grizzly Bears", "1G", 2, 2, subtypes: new[] { CardSubtype.Bear })
        {
            Owner = alice,
            Zone = ZoneType.Graveyard,
        };

        CurrentTypes.HasType(bears, CardType.Creature).Should().BeTrue();
        CurrentTypes.HasType(bears, CardType.Land).Should().BeFalse();
        CurrentTypes.HasSubtype(bears, CardSubtype.Bear).Should().BeTrue();
    }
}
