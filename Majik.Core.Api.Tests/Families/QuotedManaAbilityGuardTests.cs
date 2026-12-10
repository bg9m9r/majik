using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// #5000 — a quoted ability a card gives to something else (CR 113.3,
/// 613.1f) is not an ability of that card. Found by the equip
/// family: Paradise Mantle ("Equipped creature has "{T}: Add one mana of any
/// color."") was built with that mana ability on the Equipment, which could
/// tap itself for mana. The class is every card whose only "Add" is quoted,
/// but the ones whose text gives the ability to the card itself.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class QuotedManaAbilityGuardTests(ITestOutputHelper output)
{
    private static readonly Regex Quoted = new("\"[^\"]*\"", RegexOptions.CultureInvariant);

    private static readonly Regex QuotedMana = new("\"[^\"]*\\{T\\}[^\"]*: Add [^\"]*\"", RegexOptions.CultureInvariant);

    /// <summary>Cards whose text gives the quoted mana ability to the card
    /// itself, and keep it. All but Dryad Arbor gain it under a condition the
    /// engine does not hold them to (#5039).</summary>
    private static readonly string[] QuotesItsOwn =
    [
        "Dryad Arbor", "Honored Hierarch", "Machine God's Effigy",
        "Orochi Merge-Keeper", "Urza's Saga",
    ];

    private static IReadOnlyList<string> TheClass() => EmbeddedCardRepository.Shared
        .Search(null, implementedOnly: false, limit: int.MaxValue)
        .Where(row => row.OracleText is { } text
            && QuotedMana.IsMatch(text)
            && !Quoted.Replace(text, "").Contains("Add ", StringComparison.Ordinal))
        .Select(row => row.Name)
        .Except(QuotesItsOwn, StringComparer.Ordinal)
        .OrderBy(n => n, StringComparer.Ordinal)
        .ToList();

    [Fact]
    public void NoCard_HasTheManaAbilityItQuotes()
    {
        var cards = TheClass();
        cards.Should().Contain(["Paradise Mantle", "Abundant Growth", "Argothian Opportunist"]).And.HaveCountGreaterThan(50);
        output.WriteLine($"{cards.Count} cards of the pool quote a mana ability and print none of their own");

        var wrong = new List<string>();
        foreach (var name in cards)
        {
            using var game = new TestGame();
            if (game.Game.CreateCard(game.Alice, name).Abilities.OfType<IManaAbility>().Any()) wrong.Add(name);
        }

        wrong.Should().BeEmpty("each of these has a mana ability that its text gives to something else");
    }

    [Fact]
    public void ACardThatQuotesItsOwnManaAbility_KeepsIt()
    {
        foreach (var name in QuotesItsOwn)
        {
            using var game = new TestGame();
            game.Game.CreateCard(game.Alice, name).Abilities.OfType<IManaAbility>().Should().NotBeEmpty(name);
        }
    }

    /// <summary>The game that found it: the Equipment is no mana source, so
    /// its equip cost is not paid by tapping itself.</summary>
    [Fact]
    public async Task ParadiseMantle_DoesNotTapForTheManaItGivesTheEquippedCreature()
    {
        using var game = new TestGame();
        var mantle = (Permanent)game.Place(game.Alice, "Paradise Mantle");
        var creature = (Permanent)game.Place(game.Alice, "Siege Mastodon");
        var equip = mantle.Abilities.OfType<EquipActivatedAbility>().Single();

        (await game.ActivateAsync(game.Alice, equip, creature)).Should().BeFalse("nothing pays {1} (CR 602.2b)");
        mantle.IsTapped.Should().BeFalse();
        mantle.Abilities.OfType<IManaAbility>().Should().BeEmpty();

        game.AddMana(game.Alice, "1");
        (await game.ActivateAsync(game.Alice, equip, creature)).Should().BeTrue();
        await game.ResolveAsync();
        mantle.AttachedTo.Should().BeSameAs(creature);
        creature.Abilities.OfType<IManaAbility>().Should().NotBeEmpty("the equipped creature has the ability (CR 613.1f)");
        mantle.Abilities.OfType<IManaAbility>().Should().BeEmpty("the Equipment still does not");
    }
}
