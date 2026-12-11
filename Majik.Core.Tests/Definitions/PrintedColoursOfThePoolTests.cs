using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Definitions;
using Majik.Core.Effects;
using Majik.Core.Tokens;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Definitions;

/// <summary>CR 105.2, 202.2, 204, 604.3: the one derivation of a printed face's colours against the
/// card data, for every face of the pool (#5541).</summary>
[Trait("Category", "Guard")]
public sealed class PrintedColoursOfThePoolTests
{
    [Fact]
    public void EveryFaceHasTheColoursOfTheCardData()
    {
        var checkedFaces = 0;
        var wrong = new List<string>();
        foreach (var row in EmbeddedCardRepository.Shared.Search(null, implementedOnly: false, limit: int.MaxValue))
            foreach (var face in row.Print.Faces.Select(f => f.Printed))
            {
                // Devoid is a keyword the card has (CR 702.114a), read by CardColors.GetColors.
                if (face.PrintedColors is not { } printed
                    || face.OracleText?.Split('\n').Any(l => l.StartsWith("Devoid", StringComparison.Ordinal)) == true) continue;
                checkedFaces++;
                var built = face.ToCharacteristics().Colors;
                if (!built.SetEquals(printed)) wrong.Add($"{row.Name}: {face.Name}: {string.Join(",", built.Order())} for {string.Join(",", printed)}");
            }

        checkedFaces.Should().BeGreaterThan(20_000);
        wrong.Should().BeEmpty();
    }

    // The back faces that say it: Awaken the Maelstrom, as a spell and its copy, in SiegeDefeatTests.
    [Theory]
    [InlineData("Fallaji Wayfarer")]
    [InlineData("Sphinx of the Guildpact")]
    [InlineData("Transguild Courier")]
    [InlineData("The Kami War // O-Kagachi Made Manifest")]
    public void AFaceThatSaysItIsAllColors_IsInEveryZone_AndSoIsACopy(string name)
    {
        using var game = new TestGame();
        var row = EmbeddedCardRepository.Shared.GetByName(name)!;
        var byName = (Permanent)game.Place(game.Alice, name, ZoneType.Hand);
        var byDefinition = (Permanent)DefinitionBuild.Build(row.Print, game.Alice);
        game.Place(game.Alice, byDefinition, ZoneType.Hand);
        // By name this Saga has no back to turn to yet (missing-faces.tsv).
        foreach (var card in row.Print.Faces.Count == 1 ? new[] { byName, byDefinition } : [byDefinition])
        {
            CardColors.GetColors(card).Should().HaveCount(5);
            using (game.Game.EnterScope())
            {
                game.Services.Zones.MoveCard(card, ZoneType.Hand, ZoneType.Battlefield);
                if (row.Print.Faces.Count == 2)
                    Majik.Core.Primitives.Transforming.Transform(
                        new Majik.Core.Abilities.ResolutionContext(game.Alice, null, game.Context(), []), card);
            }

            card.Name.Should().Be(row.Print.Faces[^1].Printed.Name);
            card.GetEffectiveColors().Should().HaveCount(5);
            var bears = (Permanent)game.Place(game.Alice, "Grizzly Bears");
            using (game.Game.EnterScope())
            {
                TokenFactory.CreateCopies(card, game.Alice, 1, game.Services.Zones).Single().GetEffectiveColors().Should().HaveCount(5);
                CopyEffects.RegisterCopy(game.Services.Effects, bears, card);
            }
            bears.GetEffectiveColors().Should().HaveCount(5);
        }
    }

    [Fact]
    public void Ghostfire_IsColourless()
    {
        using var game = new TestGame();
        var print = EmbeddedCardRepository.Shared.GetByName("Ghostfire")!.Print;
        print.Faces[0].Printed.ToCharacteristics().Colors.Should().BeEmpty();
        CardColors.GetColors(game.Place(game.Alice, "Ghostfire", ZoneType.Hand)).Should().BeEmpty();
        CardColors.GetColors(Majik.Core.CardData.DeckCardShellBuilder.Shell(
            print.Faces[0].Printed, Majik.Core.Cards.Types.CardType.Instant, requireStats: true)).Should().BeEmpty();
    }
}
