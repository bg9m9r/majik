using FluentAssertions;
using Majik.Bot.Search;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Bot.Tests.Search;

/// <summary>#4417 — a transformed permanent is named after its back face
/// (CR 712.8e) and is still the decklist's front-face card.</summary>
public class DeterminizationTransformedCardTests
{
    [Fact]
    public void Resample_ATransformedPermanent_CountsAsItsDecklistCard()
    {
        var game = new TestGame();
        var self = game.Alice;
        var opp = game.Bob;
        var delver = DelverOfSecretsFactory.Create(opp);
        game.Place(opp, delver);
        delver.MdfcState!.Transform();
        var factory = new ScryfallCardFactory(new EmbeddedCardRepository());
        game.Place(opp, factory.Create("Island", opp), ZoneType.Hand);

        DeterminizationSampler.Resample(new[] { self, opp }, self.Id,
            new[] { "Delver of Secrets", "Island" }, worldSeed: 1);

        opp.Zones.Hand.GetCards().Concat(opp.Zones.GetZone(ZoneType.Library).GetCards())
            .Select(c => c.Name).Should().Equal(["Island"], "the only Delver is on the battlefield");
    }
}
