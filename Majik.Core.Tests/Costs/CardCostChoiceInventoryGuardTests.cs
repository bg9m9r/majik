using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.Zones;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Tests.Costs;

/// <summary>
/// #4133 — CR 601.2h / 602.2b: the player chooses the cards a cost uses, and
/// the cost is paid as the spell is cast or the ability activated, never inside
/// the effect. The class is read from the printed text, not from cost class
/// names: every implemented card whose COST says "exile … from your
/// graveyard", "discard …" or "reveal a … card" — the part of an activated
/// ability before its colon, or the "As an additional cost to cast this spell,
/// …" sentence — must carry a cost that asks which cards
/// (<see cref="IChooseCardsCost"/> or <see cref="IChooseCardToDiscardCost"/>)
/// when built for a game, or be on the exact list below with its reason.
/// "Discard this card" and "exile this card from your graveyard" use the card
/// itself and are not part of the class.
/// </summary>
public sealed class CardCostChoiceInventoryGuardTests(ITestOutputHelper output)
{
    private static readonly EmbeddedCardRepository Repo = new();

    /// <summary>Implemented cards with the wording whose built costs do not
    /// ask, each with its reason. Exact, both ways (shrink-only).</summary>
    private static readonly IReadOnlyDictionary<string, string> NotAsked = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Falkenrath Pit Fighter"] = "#4226: built with another card's ability; the printed discard-and-sacrifice ability is missing",
    };

    private static readonly Regex Reminder = new(@"\([^)]*\)", RegexOptions.CultureInvariant);

    /// <summary>The cost part of each activated ability line (before the
    /// first colon outside quotes).</summary>
    private static readonly Regex ActivatedCost = new(@"^(?<cost>[^:\n""•]+):", RegexOptions.Multiline | RegexOptions.CultureInvariant);

    private static readonly Regex AdditionalCost = new(
        @"As an additional cost to cast this spell, (?<cost>[^.]+)\.", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>A cost that uses cards the player chooses.</summary>
    private static readonly Regex ChosenCards = new(
        @"\bexile (?!this card\b|it\b)[^,]*? from your graveyard|\bdiscard (?!this card\b|it\b|your hand\b)[^,]+|\breveal an? [^,]*?card\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static bool CostUsesChosenCards(string cost, string name) =>
        ChosenCards.Matches(cost).Any(m => !m.Value.Contains(name, StringComparison.OrdinalIgnoreCase));

    public static IReadOnlyList<(string Name, bool Activated, bool Spell)> Inventory()
    {
        var found = new List<(string, bool, bool)>();
        foreach (var e in Repo.Search(null, implementedOnly: true, limit: int.MaxValue))
        {
            if (e.OracleText is not { } oracle) continue;
            var text = Reminder.Replace(oracle.Replace("\r", ""), "");
            var activated = ActivatedCost.Matches(text).Any(m => CostUsesChosenCards(m.Groups["cost"].Value, e.Name));
            var spell = AdditionalCost.Matches(text).Any(m => CostUsesChosenCards(m.Groups["cost"].Value, e.Name));
            if (activated || spell) found.Add((e.Name, activated, spell));
        }
        return found.DistinctBy(f => f.Item1).OrderBy(f => f.Item1, StringComparer.Ordinal).ToList();
    }

    [Fact]
    public void EveryImplementedCardWhoseCostUsesChosenCards_AsksWhichCards_OrIsListed()
    {
        var inventory = Inventory();
        inventory.Should().HaveCountGreaterThan(20, "Psychic Frog, Grim Lavamancer, Bitter Triumph, Fauna Shaman and more");

        var silent = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (name, activated, spell) in inventory)
        {
            var asks = (!activated || ActivatedAbilityAsks(name)) && (!spell || SpellCostAsks(name));
            output.WriteLine($"{name}: {(asks ? "asks" : NotAsked.GetValueOrDefault(name, "NOT LISTED"))}");
            if (!asks) silent.Add(name);
        }

        silent.Should().BeSubsetOf(NotAsked.Keys,
            "a cost that uses cards the player chooses is a cost that asks (IChooseCardsCost / IChooseCardToDiscardCost), paid at cast or activation (CR 601.2h, 602.2b)");
        NotAsked.Keys.Should().BeSubsetOf(silent, "a listed card that now asks must be removed from the list");
    }

    [Theory]
    [InlineData("Psychic Frog")]
    [InlineData("Grim Lavamancer")]
    [InlineData("Scrapheap Scrounger")]
    [InlineData("Hostile Desert")]
    [InlineData("Bitter Triumph")]
    [InlineData("Abhorrent Oculus")]
    public void TheInventory_FindsTheKnownCards(string name) =>
        Inventory().Select(i => i.Name).Should().Contain(name);

    private static bool IsChooser(object cost) => cost switch
    {
        IChooseCardsCost or IChooseCardToDiscardCost or DiscardXCardsAdditionalCost => true,
        OneOfAdditionalCost oneOf => oneOf.Options.Any(IsChooser),
        _ => false,
    };

    private static (Player Owner, ICard Card, GameServices Services)? Build(string name)
    {
        var owner = new Player("Alice");
        var opponent = new Player("Bob");
        var s = GameServices.Scratch(() => new[] { owner, opponent });
        try
        {
            var card = DeckCardBuilder.Build(name, owner, Repo, s.Replacements, s.Effects,
                s.Triggers, s.Zones, s.EventBus, routeThroughNamedFactories: true, services: s);
            owner.Zones.Library.AddCard(card);
            card.SetZone(ZoneType.Library);
            return (owner, card, s);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static bool ActivatedAbilityAsks(string name)
    {
        if (Build(name) is not var (owner, card, s)) return false;
        if (AnyAbilityAsks(card)) return true;
        // Some abilities are registered while the card is on the battlefield.
        s.Zones.MoveCard(card, ZoneType.Library, ZoneType.Battlefield, owner);
        return AnyAbilityAsks(card);
    }

    private static bool AnyAbilityAsks(ICard card) =>
        card.Abilities.OfType<IActivatedAbility>().Any(a => a.Costs.Any(IsChooser));

    private static bool SpellCostAsks(string name)
    {
        if (Build(name) is not var (owner, card, s)) return false;
        var resolver = SpellDefinitionResolverFactory.Create(Repo, s);
        var definition = resolver?.Invoke(card, owner, null);
        return definition?.AdditionalCosts is { } costs && costs.Any(IsChooser);
    }
}
