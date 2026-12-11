using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.CardData.SpellTemplates.Templates.Misc;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Game;
using Majik.Core.Payments;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.CardData.SpellTemplates.Templates.Misc;

public sealed class DestroyAllBasicLandTypeTemplateTests
{
    [Fact]
    public async Task ASubtypeSweepUsesTheEffectiveLandType_CR305_6()
    {
        using var game = new TestGame();
        var forest = game.Place(game.Alice, "Temple Garden");
        var misleadingName = game.Place(game.Bob, new Land("Forest", null, [CardSubtype.Island]));
        var card = new CardEntity { Name = "Probe", OracleText = "Destroy all Forests." };
        var definition = new DestroyAllBasicLandTypeTemplate().TryBind(
            new SpellBindContext(card, game.Alice, target => target, game.Services.Effects, null));
        definition.Should().NotBeNull();
        var effects = definition!.EffectFactory(new ChosenSpellParams(null, null, [], PaymentPlan.Empty));

        game.PushSpell(game.Alice, new Sorcery(card.Name, "{G}"), effects.ToArray());
        await game.ResolveAsync();

        forest.Zone.Should().Be(ZoneType.Graveyard);
        misleadingName.Zone.Should().Be(ZoneType.Battlefield);
    }
}
