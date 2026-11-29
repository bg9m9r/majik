using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// Behaviour that follows from a printed characteristic, checked in a real
/// game through <see cref="GameFacade"/> with deck-built cards. The
/// characteristics themselves are covered for every built-in deck permanent
/// by <see cref="PrintedCharacteristicsInPlayTests"/>.
/// </summary>
public sealed class PrintedCharacteristicsBehaviourTests
{
    private static readonly ICardRepository Repo = new EmbeddedCardRepository();

    private static ICard Shell(string name) => DeckCardShellBuilder.Build(Repo.GetByName(name)!);

    [Theory]
    [InlineData(2, true)]
    [InlineData(1, false)]
    public async Task HallOfStormGiants_EntersTapped_OnlyWithTwoOrMoreOtherLands(int otherLands, bool tapped)
    {
        // CR 614.1c — "If you control two or more other lands, this land enters tapped."
        var deck = new List<ICard> { Shell("Hall of Storm Giants") };
        for (var i = 0; i < otherLands; i++) deck.Add(Shell("Island"));
        var facade = GameFacade.Create("Alice", "Bob", deck, Array.Empty<ICard>(), cardRepo: Repo);
        var alice = facade.Alice;
        foreach (var island in alice.Zones.Library.GetCards().Concat(alice.Zones.Hand.GetCards())
                     .Where(c => c.Name == "Island").ToList())
            Move(alice, island, ZoneType.Battlefield);
        var hall = (Permanent)alice.Zones.Library.GetCards().Concat(alice.Zones.Hand.GetCards())
            .Single(c => c.Name == "Hall of Storm Giants");
        Move(alice, hall, ZoneType.Hand);

        await facade.StartAsync();
        await facade.SubmitAsync(new PlayLandCommand(hall.InstanceId) { PlayerId = alice.Id });

        alice.Zones.Battlefield.GetCards().Should().Contain(hall);
        hall.IsTapped.Should().Be(tapped);
    }

    [Fact]
    public async Task Subtlety_CostsTwoBlueBlue_SoFourLandsWithOneBlueSourceCannotCastIt()
    {
        // CR 202.1 / 601.2f — the printed cost is {2}{U}{U}.
        var deck = new List<ICard> { Shell("Subtlety"), Shell("Island"), Shell("Mountain"), Shell("Mountain"), Shell("Mountain") };
        var facade = GameFacade.Create("Alice", "Bob", deck, Array.Empty<ICard>(), cardRepo: Repo);
        var alice = facade.Alice;
        foreach (var land in alice.Zones.Library.GetCards().Concat(alice.Zones.Hand.GetCards()).OfType<Land>().ToList())
            Move(alice, land, ZoneType.Battlefield);
        var subtlety = alice.Zones.Library.GetCards().Concat(alice.Zones.Hand.GetCards()).Single(c => c.Name == "Subtlety");
        Move(alice, subtlety, ZoneType.Hand);

        var prompts = new List<Majik.Core.Api.Dtos.PromptDto>();
        facade.SubscribePrompts(prompts.Add);
        await facade.StartAsync();

        var priority = prompts.Last(p => p.LegalActions != null);
        priority.LegalActions!.CastableCardIds.Should().NotContain(subtlety.InstanceId,
            "one blue source cannot pay {U}{U}");
    }

    private static void Move(Majik.Core.Players.Player owner, ICard card, ZoneType to)
    {
        foreach (var zone in new[] { ZoneType.Hand, ZoneType.Library, ZoneType.Battlefield })
        {
            var z = owner.Zones.GetZone(zone);
            if (z.GetCards().Contains(card)) { z.RemoveCard(card); break; }
        }
        owner.Zones.GetZone(to).AddCard(card);
        card.SetZone(to);
    }
}
