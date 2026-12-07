using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Rules;
using Xunit;

namespace Majik.Core.Tests.Costs;

/// <summary>
/// #4455 — the class guard over card data. Mana that does something to what it
/// is spent on says which spells that is (<see cref="ManaAbility.ProvenanceAppliesTo"/>,
/// or a spend restriction that allows only those), because that is how a payment
/// knows whether to spend it or keep it (CR 106.6, 601.2h).
/// </summary>
public sealed class ManaEffectCardsGuardTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    private static readonly Regex Wording = new(
        @"(if|when) that mana is spent (on|to cast)|spend this mana only [^.]*, and that spell can't be countered",
        RegexOptions.IgnoreCase);

    /// <summary>Cards whose mana effect is not built yet. The list is exact and
    /// may only shrink.</summary>
    private static readonly string[] NotBuilt =
    [
        "Pyromancer's Goggles", // #4418
    ];

    [Fact]
    public void EveryImplementedCardWithAManaEffect_SaysWhichSpellsItAppliesTo()
    {
        var withWording = new List<string>();
        var noEffect = new List<string>();
        var noScope = new List<string>();

        foreach (var name in ImplementedCardNames.All.Order(StringComparer.Ordinal))
        {
            if (Repo.GetByName(name) is not { } row || !Wording.IsMatch(row.OracleText ?? "")) continue;
            withWording.Add(name);
            using var scope = CastingRestrictions.PushScope();
            using var activation = ActivatedAbilityRestrictions.PushScope();
            var owner = new Player("Alice");
            var s = GameServices.Scratch(() => new[] { owner });
            var card = DeckCardBuilder.Build(name, owner, Repo, s.Replacements, s.Effects,
                s.Triggers, s.Zones, s.EventBus, routeThroughNamedFactories: true, services: s);

            var effects = card.Abilities.OfType<ManaAbility>().Where(a => a.ProvenanceReaction is not null).ToList();
            if (effects.Count == 0) noEffect.Add(name);
            else if (effects.Any(a => a.ProvenanceAppliesTo is null && a.SpendRestriction is null)) noScope.Add(name);
        }

        withWording.Should().Contain(
            ["Arena of Glory", "Boseiju, Who Shelters All", "Cavern of Souls", "Delighted Halfling"],
            "the scan must reach the class");
        noScope.Should().BeEmpty("without it the effect counts as wanted by every spell, and the mana is wasted");
        noEffect.Should().Equal(NotBuilt);
    }
}
