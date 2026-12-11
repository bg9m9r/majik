using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Zones;
using Majik.Core.Definitions;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.DeckValidation;

[Trait("Category", "Guard")]
public sealed class SiegeFacesGuardTests
{
    [Fact]
    public async Task ProtectorIsPublicOnTheSiegeAndDoesNotFollowItIntoConcealedExile()
    {
        using var game = new TestGame();
        var siege = await game.EnterAsync(game.Alice, "Invasion of Gobakhan // Lightshield Array");
        var publicView = StateSnapshotter.SnapshotCard(siege, game.Bob);
        publicView.BattleProtectorId.Should().Be(game.Bob.Id);
        publicView.Counters.Should().Contain("Defense", 3);

        game.Services.Zones.ExileFaceDown(siege, ZoneType.Battlefield, [game.Alice]);
        var concealed = StateSnapshotter.SnapshotCard(siege, game.Bob);
        concealed.BattleProtectorId.Should().BeNull();
        concealed.PrintedFaces.Should().BeNull();
        concealed.Name.Should().NotContain("Gobakhan");
    }

    [Fact]
    public void BothBuildRoutesCarryEverySiegesPrintedFacesWithoutGrantingPlayability()
    {
        using var game = new TestGame(playersGame: true);
        var rows = EmbeddedCardRepository.Shared.Search(null, implementedOnly: false, limit: int.MaxValue)
            .Where(row => row.Faces.Count == 2 && row.Print.Faces[0].Printed.Subtypes.Contains(CardSubtype.Siege))
            .ToList();
        rows.Should().HaveCount(36);
        foreach (var row in rows)
        {
            PrintedStructure.Results()[row.Name].FacesNotBuilt.Should().BeEmpty(row.Name);
            var byName = game.Game.CreateCard(game.Alice, row.Name);
            var byDefinition = DefinitionBuild.Build(row.Print, game.Alice);
            foreach (var built in new[] { byName, byDefinition })
            {
                var battle = built.Should().BeOfType<Battle>(row.Name).Subject;
                battle.CardTypes.Should().Contain(CardType.Battle);
                battle.StartingDefense.Should().Be(row.Faces[0].Defense);
                battle.Definition!.Faces.Select(face => face.Printed).Should()
                    .Equal(row.Print.Faces.Select(face => face.Printed));
                CardImplementation.IsPlayable(battle, out _).Should().BeFalse(row.Name);
            }
        }
    }
}
