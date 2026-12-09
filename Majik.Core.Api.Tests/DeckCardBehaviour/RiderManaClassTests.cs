using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Costs;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4384 — the class: every playable card whose mana does something to the spell
/// it pays for (CR 106.6), as a game builds it. Where the effect costs nothing
/// beyond tapping, the card's ability carries the reaction the payment prefers.
/// The others are listed here with why the payment does not choose them.
/// </summary>
[Trait("Category", "Guard")]
public sealed class RiderManaClassTests
{
    private static readonly Regex RiderLine = new(
        @"\bAdd\b[^\n]*?(that mana is spent|that spell can't be countered)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The rider has a cost, so the player chooses it by making the
    /// mana first (CR 605.3a) or by naming a source with no other ability.</summary>
    private static readonly Dictionary<string, string> CostsSomething = new()
    {
        ["Arena of Glory"] = "{R} and exert",
        ["Boseiju, Who Shelters All"] = "2 life",
    };

    /// <summary>The rider is not implemented; each has an open issue. Shrink-only.</summary>
    private static readonly Dictionary<string, string> NotImplemented = new()
    {
        ["Pyromancer's Goggles"] = "#4418",
    };

    private static IReadOnlyList<string> Cards()
    {
        var repo = new EmbeddedCardRepository();
        return ImplementedCardNames.All
            .Where(n => repo.GetByName(n)?.OracleText is { } text && RiderLine.IsMatch(text))
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    [Fact]
    public void EveryCardWhoseManaAffectsTheSpell_IsAccountedFor()
    {
        var preferred = new List<string>();
        var unaccounted = new List<string>();
        foreach (var name in Cards())
        {
            var t = LiveTable.Create(new Seat(Battlefield: [name]), new Seat());
            var riders = t.In(t.Alice, ZoneType.Battlefield, name).Abilities.OfType<ManaAbility>()
                .Where(a => a.Rider is not null).ToList();
            if (NotImplemented.ContainsKey(name))
                riders.Should().BeEmpty($"{name} now implements its rider: take it off the list");
            else if (riders.Count > 0 && riders.All(ManaPaymentResolver.IsFree)) preferred.Add(name);
            else if (riders.Count == 0 || !CostsSomething.ContainsKey(name)) unaccounted.Add(name);
        }
        unaccounted.Should().BeEmpty("a payment must be able to choose a rider, or the list says why it does not");
        preferred.Should().Equal("Cavern of Souls", "Delighted Halfling");
    }
}
