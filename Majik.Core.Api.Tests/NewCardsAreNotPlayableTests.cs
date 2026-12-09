using FluentAssertions;
using Majik.Core.CardData;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4633 — a card new to the pool is not playable until it has a card
/// definition, however much of its text the binders happen to pick up.
/// <see cref="UnimplementedCardsTests"/> proves the refusal in a real game.
/// </summary>
[Trait("Category", "Guard")]
public class NewCardsAreNotPlayableTests
{
    /// <summary>The sets released since the refresh of 2026-06-23.</summary>
    private static readonly string[] NewSets = ["msh", "hob", "fra", "trk"];

    private static readonly EmbeddedCardRepository Repo = EmbeddedCardRepository.Shared;

    private static IReadOnlyList<CardEntity> Pool =>
        Repo.Search(q: null, implementedOnly: false, limit: int.MaxValue);

    /// <summary>The verdict a deck check gives, which is the game's: every
    /// card of the new sets, and every card a later refresh added, is refused
    /// unless it has a definition.</summary>
    [Fact]
    // Building a card whose flashback cost the engine cannot pay reports it (#4170).
    [ExpectsContainedFault]
    public void NoNewCardWithoutADefinitionIsPlayable()
    {
        Pool.Select(c => c.FirstSet).Should().Contain(NewSets);
        var undefined = Pool
            .Where(c => NewSets.Contains(c.FirstSet) || c.JoinedPool is not null)
            .Where(c => !EmbeddedCardRepository.HasFactory(c.Name))
            .Select(c => c.Name)
            .ToList();
        undefined.Count.Should().BeGreaterThan(900);

        var refused = CardPlayability.NotPlayableIn(undefined, Repo)
            .Select(r => r.Name).ToHashSet(StringComparer.Ordinal);

        undefined.Where(n => !refused.Contains(n)).Should().BeEmpty();
        // By the new-card rule itself, not only as unproved (#4937).
        undefined.Where(n => CardImplementation.IsImplementedInFull(n, out _)).Should().BeEmpty();
        undefined.Where(Repo.IsImplemented).Should().BeEmpty();
    }

    /// <summary>A built card can carry a face's name, so each face of a new
    /// card is refused too, unless it is also a card of its own.</summary>
    [Fact]
    public void TheFacesOfANewCardAreRefused()
    {
        var rowNames = Pool.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        var faces = Pool
            .Where(c => NewSets.Contains(c.FirstSet) && !EmbeddedCardRepository.HasFactory(c.Name))
            .SelectMany(c => c.Faces)
            .Select(f => f.Name)
            .Where(n => !rowNames.Contains(n) && !EmbeddedCardRepository.HasFactory(n))
            .ToList();
        faces.Should().NotBeEmpty();

        faces.Where(n => CardImplementation.IsImplementedInFull(n, out _)).Should().BeEmpty();
    }

    /// <summary>A card is new by its release date, or because a refresh brought
    /// it in: a reprint can make an old card legal without a new date.</summary>
    [Theory]
    [InlineData("2026-06-23", null, false)]
    [InlineData("2026-06-26", null, true)]
    [InlineData("1997-02-03", null, false)]
    [InlineData("1997-02-03", "2027-02-01", true)]
    public void NewIsByReleaseDateOrByTheRefreshThatBroughtTheCard(string released, string? joined, bool isNew)
    {
        NewCards.IsNew(new CardEntity { FirstReleased = released, JoinedPool = joined }).Should().Be(isNew);
    }
}
