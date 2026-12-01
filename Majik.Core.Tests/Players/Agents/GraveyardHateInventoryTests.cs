using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Xunit;

namespace Majik.Core.Tests.Players.Agents;

/// <summary>
/// #4219 — graveyard hate is marked on the ability
/// (<see cref="ActivatedAbility.ExilesGraveyardCards"/>), not read from its
/// wording: Hive of the Eye Tyrant's animation and Psychic Frog's flying are
/// not hate, though their text names a graveyard. Every implemented card is
/// built and its marked abilities counted; the inventory is this list. A new
/// hate card is added here with its marker; a card that only exiles from a
/// graveyard among other things (Scavenging Ooze, Agatha's Soul Cauldron) is
/// not marked.
/// </summary>
public sealed class GraveyardHateInventoryTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    private static readonly Dictionary<string, int> Expected = new(StringComparer.Ordinal)
    {
        ["Relic of Progenitus"] = 2, // {T}: target player exiles a card; {1}, exile Relic: exile all graveyards
        ["Tormod's Crypt"] = 1,
        ["Nihil Spellbomb"] = 1,
        ["Soul-Guide Lantern"] = 1,  // its draw mode is not hate
        ["Faerie Macabre"] = 1,      // activated from the hand
        ["Scavenger Grounds"] = 1,
        ["Sentinel Totem"] = 1,
    };

    [Fact]
    public void TheMarkedHateAbilities_OverEveryImplementedCard_AreTheListedOnes()
    {
        var found = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var name in ImplementedCardNames.All)
        {
            var owner = new Player("Alice");
            var card = NamedCardFactory.TryCreate(name, new CardBuildContext(owner, Repo.GetByName(name), GameServices.Scratch()))
                       ?? NamedCardFactory.Create(name, owner);
            var marked = card.Abilities.OfType<IActivatedAbility>().Count(GraveyardHateActivationPolicy.IsGraveyardHate);
            if (marked > 0) found[name] = marked;
        }

        found.Should().BeEquivalentTo(Expected);
    }

    [Theory]
    [InlineData("Hive of the Eye Tyrant")]
    [InlineData("Psychic Frog")]
    [InlineData("Scavenging Ooze")]
    [InlineData("Agatha's Soul Cauldron")]
    public void AnAbilityThatNamesAGraveyard_IsNotHate_UnlessMarked(string name)
    {
        var owner = new Player("Alice");
        var card = NamedCardFactory.TryCreate(name, new CardBuildContext(owner, Repo.GetByName(name), GameServices.Scratch()))
                   ?? NamedCardFactory.Create(name, owner);
        card.Abilities.OfType<IActivatedAbility>().Should().NotContain(a => GraveyardHateActivationPolicy.IsGraveyardHate(a));
    }
}
