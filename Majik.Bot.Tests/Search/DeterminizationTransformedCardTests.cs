using FluentAssertions;
using Majik.Bot.Search;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Bot.Tests.Search;

/// <summary>#4417 — a transformed permanent is named after its back face
/// (CR 712.8e) and is still the decklist's front-face card.</summary>
public class DeterminizationTransformedCardTests
{
    [Fact]
    public void Resample_ATransformedPermanent_CountsAsItsDecklistCard()
    {
        var self = new Player("Self", 20);
        var opp = new Player("Opp", 20);
        var delver = DelverOfSecretsFactory.Create(opp);
        opp.Zones.Battlefield.AddCard(delver);
        delver.MdfcState!.Transform();
        var factory = new ScryfallCardFactory(new EmbeddedCardRepository());
        opp.Zones.Hand.AddCard(factory.Create("Island", opp));

        DeterminizationSampler.Resample(new[] { self, opp }, self.Id,
            new[] { "Delver of Secrets", "Island" }, worldSeed: 1);

        opp.Zones.Hand.GetCards().Concat(opp.Zones.GetZone(ZoneType.Library).GetCards())
            .Select(c => c.Name).Should().Equal(["Island"], "the only Delver is on the battlefield");
    }
}
