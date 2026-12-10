using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardText;
using Xunit;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// Step L6 — the existing <see cref="LineFamily"/> sources are registered as whole-line families on
/// per-card games, with the claims they made before. Their done records are unchanged: the adapter
/// adds a registration and takes nothing from, and gives nothing to, a claim.
/// </summary>
[Trait("Category", "Guard")]
public sealed class WholeLineFamilyTests
{
    private static IReadOnlyList<WholeLineFamily> Adapters() => [.. FamilyRegistry.Families.OfType<WholeLineFamily>()];

    [Fact]
    public void EveryLineFamily_IsRegistered_AsAWholeLineFamilyOnPerCardGames()
    {
        Adapters().Select(a => a.Source).Should().Equal(FamilyProofs.LineFamilies, "one registration for each, in the order the claims are made");
        Adapters().Select(a => a.Id).Should().OnlyHaveUniqueItems();
        FamilyRegistry.Families.Select(f => f.Id).Should().OnlyHaveUniqueItems();
        Adapters().Should().OnlyContain(a => a.Kind == NodeKind.Ability && a.Info.Form == ProofForm.PerCardGames);
    }

    [Fact]
    public void TheirClaims_AreTheLineFamiliesOwn()
    {
        foreach (var adapter in Adapters())
            adapter.Claims().Should().Equal(adapter.Source.Claims(), $"{adapter.Id} claims what it claimed");

        // What the done records are built from is unchanged: the claims of the sources, in order.
        FamilyProofs.Claims().Should().ContainInOrder(Adapters().SelectMany(a => a.Claims()));
    }

    [Fact]
    public void TheirReaders_ReadThroughTheAdapter_AsTheyDid()
    {
        var read = 0;
        foreach (var adapter in Adapters())
        foreach (var line in adapter.Source.All)
        {
            var card = EmbeddedCardRepository.Shared.GetByName(line.Card)!;
            adapter.Read(new Phrase(line.Text, card), null!).Should().Be(new LineReading(adapter.Source.Name, line.Parameters));
            read++;
        }

        read.Should().BeGreaterThan(500, "the families read the cards of the pool they claim");
    }

    [Fact]
    public void ARenderIsNotThereUntilTheReadersMoveIn() =>
        Adapters().First().Invoking(a => a.Render(new LineReading("x", "y"), null!)).Should().Throw<NotSupportedException>();
}
