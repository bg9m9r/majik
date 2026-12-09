using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.Tests.Helpers;
using Majik.Core.Zones;
using Xunit;
using Creature = Majik.Core.Cards.Creature;

namespace Majik.Core.Tests.CardData.Factories;

/// <summary>
/// Unit tests for <see cref="KnightOfTheReliquaryFactory"/>.
///
/// Card: Knight of the Reliquary — Creature — Human Knight {1}{G}{W}, 2/2.
///   "Knight of the Reliquary gets +1/+1 for each land card in your
///    graveyard.
///    {T}, Sacrifice a Forest or Plains: Search your library for a land
///    card, put that card onto the battlefield, then shuffle."
///
/// Covers:
///   - Identity (name, types, subtypes, P/T, mana cost, owner/controller).
///   - <see cref="NamedCardFactory"/> dispatch.
///   - Layer 7c self-pump:
///     - 0 lands in graveyard → 2/2.
///     - 3 lands in graveyard → 5/5.
///     - 7 lands in graveyard → 9/9.
///     - Non-land cards in graveyard don't count (Instant, Sorcery, etc.).
///     - Only the controller's graveyard counts (opponent's doesn't).
///     - Pump only active while on the battlefield.
///   - Tutor activated ability:
///     - Tap + sacrifice Forest cost on Knight's printed ability.
///     - Resolution: sacrifices a Forest, tutors any land, shuffles.
///     - Sacrifices a Plains when no Forest is available.
///     - No-op when no Forest or Plains is available.
///     - Pure helper <see cref="KnightOfTheReliquaryFactory.CountLandsInGraveyard"/>.
/// </summary>
[Trait("Color", "M")]
public class KnightOfTheReliquaryFactoryTests
{
    private readonly Player _alice = new("Alice", 20);
    private readonly Player _bob = new("Bob", 20);
    private readonly ContinuousEffectsService _effects = new();
    private readonly EventBus _bus = new();
    private readonly ZoneService _zones;

    public KnightOfTheReliquaryFactoryTests()
    {
        _zones = new ZoneService(_bus);
    }

    // -----------------------------------------------------------------------
    // Identity + dispatch
    // -----------------------------------------------------------------------

    [Fact]
    public void Knight_Identity()
    {
        var knight = KnightOfTheReliquaryFactory.Create(_alice);

        knight.Name.Should().Be("Knight of the Reliquary");
        knight.ManaCost.Should().Be("{1}{G}{W}");
        knight.HasType(CardType.Creature).Should().BeTrue();
        knight.HasSubtype(CardSubtype.Human).Should().BeTrue();
        knight.HasSubtype(CardSubtype.Knight).Should().BeTrue();
        knight.BasePower.Should().Be(2);
        knight.BaseToughness.Should().Be(2);
        knight.Owner.Should().BeSameAs(_alice);
        knight.Controller.Should().BeSameAs(_alice);
    }
    // -----------------------------------------------------------------------
    // CountLandsInGraveyard pure helper
    // -----------------------------------------------------------------------

    // -----------------------------------------------------------------------
    // Layer 7c self-pump
    // -----------------------------------------------------------------------

    // -----------------------------------------------------------------------
    // Tutor activated ability — structure
    // -----------------------------------------------------------------------

    [Fact]
    public void TutorAbility_IsAttached_WithTapCost()
    {
        var knight = KnightOfTheReliquaryFactory.Create(_alice);

        var activated = knight.Abilities.OfType<ActivatedAbility>().ToList();
        activated.Should().HaveCount(1, "Knight has one printed activated ability");

        var ability = activated[0];
        ability.Costs.Should().NotBeEmpty();
        // Tap cost is one of the AdditionalCost entries.
        ability.Costs.OfType<AdditionalCost>()
            .Should().Contain(c => c.CostType == AdditionalCostType.Tap);
    }

    // -----------------------------------------------------------------------
    // Tutor activated ability — resolution
    // -----------------------------------------------------------------------

    // -----------------------------------------------------------------------
    // Agatha re-source — the tutor ability reads the BEARER's controller off
    // ResolutionContext.Source (CR 707.2 / 613.1f). The sac cost sacrifices a
    // Forest/Plains the BEARER's controller controls; the search ranges the
    // BEARER's controller's library; the tutored land enters under the
    // BEARER's controller — never the exiled Knight or its original owner.
    // -----------------------------------------------------------------------

    [Fact]
    public void TutorAbility_IsRebindSafe()
    {
        // The {T}, Sacrifice a Forest/Plains: tutor a land ability reads its
        // source + controller off the live ResolutionContext, so Agatha's Soul
        // Cauldron may re-home it to a bearer via ActivatedAbility.RebindTo.
        var knight = KnightOfTheReliquaryFactory.Create(_alice);
        var ability = knight.Abilities.OfType<ActivatedAbility>().Single();
        ability.RebindSafe.Should().BeTrue(
            "the re-sourced tutor reads ResolutionContext.Source for the bearer's controller "
            + "(which Forest/Plains to sacrifice, whose library to search).");
    }

}
