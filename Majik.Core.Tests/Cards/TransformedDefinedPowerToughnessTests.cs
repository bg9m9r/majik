using FluentAssertions;
using Majik.Core.CardData.MDFCs;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Cards;

/// <summary>#4417 — a front face's characteristic-defining power and toughness
/// (CR 604.3) is not the permanent's while its back face is up (CR 712.8e).</summary>
public class TransformedDefinedPowerToughnessTests
{
    private readonly TestGame _game = new();

    [Fact]
    public void BackFaceUp_HasTheBackFacesPowerAndToughness_NotTheFrontsDefiningAbility()
    {
        var alice = _game.Alice;
        var card = new Creature("Front", "{2}", power: 0, toughness: 0);
        card.SetOwner(alice);
        card.SetController(alice);
        card.DefinePowerToughness(CharacteristicPowerToughness.Each(_ => 7));
        card.MdfcState = new MdfcState("Front", "Back",
            new BackFaceCharacteristics("Back", isCreature: true, power: 3, toughness: 2,
                types: new[] { CardType.Creature }));
        card.ActiveEffects = _game.Services.Effects;
        _game.Place(alice, card);
        (card.Power, card.Toughness).Should().Be((7, 7));

        card.MdfcState.Transform();

        (card.Power, card.Toughness).Should().Be((3, 2));

        card.MdfcState.Transform();

        (card.Power, card.Toughness).Should().Be((7, 7));
    }
}
