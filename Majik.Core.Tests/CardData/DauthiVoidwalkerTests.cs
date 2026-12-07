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
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;
using Creature = Majik.Core.Cards.Creature;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// Tests for Dauthi Voidwalker (Modern Horizons 2, {B}{B}).
///
/// Covers:
///  - Card identity + NamedCardFactory dispatch (Dauthi Rogue, 3/2, Shadow).
///  - Opponent's creature dying → exiled with void counter under Voidwalker
///    (not in graveyard).
///  - Opponent's hand→graveyard (discard-shape move) → same replacement
///    fires (the oracle says "from anywhere").
///  - Activated ability's costs: {T}, Sacrifice this creature.
///  - Controller's own card going to graveyard is NOT replaced.
/// </summary>
public class DauthiVoidwalkerTests
{
    private readonly Player _alice = new("Alice", 20);
    private readonly Player _bob = new("Bob", 20);

    // ── Card identity + dispatch ──────────────────────────────────────────

    [Fact]
    public void DauthiVoidwalker_IsCreature_DauthiRogue_3_2_AtCost1B()
    {
        var dauthi = DauthiVoidwalkerFactory.Create(_alice);

        dauthi.Name.Should().Be("Dauthi Voidwalker");
        dauthi.ManaCost.Should().Be("{B}{B}");
        dauthi.HasType(CardType.Creature).Should().BeTrue();
        dauthi.HasSubtype(CardSubtype.Dauthi).Should().BeTrue();
        dauthi.HasSubtype(CardSubtype.Rogue).Should().BeTrue();
        dauthi.BasePower.Should().Be(3);
        dauthi.BaseToughness.Should().Be(2);
    }

    [Fact]
    public void DauthiVoidwalker_HasShadow()
    {
        var dauthi = DauthiVoidwalkerFactory.Create(_alice);

        var keywords = dauthi.Abilities.OfType<KeywordAbility>()
            .Select(k => k.Keyword).ToList();
        keywords.Should().Contain("Shadow");
    }

    [Fact]
    public void NamedCardFactory_Dispatches_DauthiVoidwalker()
    {
        var card = NamedCardFactory.Create("Dauthi Voidwalker", _alice);

        card.Should().BeOfType<Creature>();
        card.Name.Should().Be("Dauthi Voidwalker");
        card.HasType(CardType.Creature).Should().BeTrue();
        card.HasSubtype(CardSubtype.Dauthi).Should().BeTrue();
        card.HasSubtype(CardSubtype.Rogue).Should().BeTrue();
        ((Creature)card).BasePower.Should().Be(3);
        ((Creature)card).BaseToughness.Should().Be(2);
        card.Owner.Should().Be(_alice);

        card.Abilities.OfType<KeywordAbility>()
            .Select(k => k.Keyword).Should().Contain("Shadow");
        card.Abilities.OfType<ActivatedAbility>().Should().HaveCount(1);
    }

    // ── Replacement effect — opponent's grave-bound card → exile ──────────

    [Fact]
    public void OpponentsCreatureDying_IsExiledWithVoidCounterInsteadOfGraveyard()
    {
        var bus = new EventBus();
        var rep = new ReplacementBus();
        var zones = new ZoneService(bus, rep);

        var (dauthi, _) = DauthiVoidwalkerFactory.Create(_alice, rep);
        PutOnBattlefield(dauthi, _alice);

        // Bob's creature on the battlefield → moved to graveyard (mimics
        // SBA dying after lethal damage / destroy).
        var bobCreature = new Creature("Grizzly Bears", "{1}{G}", 2, 2);
        bobCreature.SetOwner(_bob);
        PutOnBattlefield(bobCreature, _bob);

        zones.MoveCardTo(bobCreature, ZoneType.Graveyard);

        // The replacement rewrote Graveyard → Exile.
        bobCreature.Zone.Should().Be(ZoneType.Exile);
        _bob.Zones.Graveyard.GetCards().Should().NotContain(bobCreature);
        _bob.Zones.Exile.GetCards().Should().Contain(bobCreature);

        bobCreature.HasVoidCounter.Should().BeTrue(
            "the dying card is exiled with a void counter on it (CR 122.1)");
    }

    [Fact]
    public void OpponentsDiscard_HandToGraveyard_IsExiledWithVoidCounter()
    {
        // Oracle says "from ANYWHERE" — hand → graveyard (e.g. discard
        // from Thoughtseize / Liliana) should also fire the replacement.
        var bus = new EventBus();
        var rep = new ReplacementBus();
        var zones = new ZoneService(bus, rep);

        var (dauthi, _) = DauthiVoidwalkerFactory.Create(_alice, rep);
        PutOnBattlefield(dauthi, _alice);

        var bobSpell = new Sorcery("Thoughtseize", "{B}") { Owner = _bob };
        _bob.Zones.Hand.AddCard(bobSpell);
        bobSpell.SetZone(ZoneType.Hand);

        zones.MoveCardTo(bobSpell, ZoneType.Graveyard);

        bobSpell.Zone.Should().Be(ZoneType.Exile);
        _bob.Zones.Graveyard.GetCards().Should().NotContain(bobSpell);
        _bob.Zones.Exile.GetCards().Should().Contain(bobSpell);

        bobSpell.HasVoidCounter.Should().BeTrue();
    }

    [Fact]
    public void ControllersOwnCardGoingToGraveyard_IsNotReplaced()
    {
        // Replacement is opponent-only — Alice's own card going to her
        // graveyard should NOT be exiled.
        var bus = new EventBus();
        var rep = new ReplacementBus();
        var zones = new ZoneService(bus, rep);

        var (dauthi, _) = DauthiVoidwalkerFactory.Create(_alice, rep);
        PutOnBattlefield(dauthi, _alice);

        var aliceCreature = new Creature("Grizzly Bears", "{1}{G}", 2, 2);
        aliceCreature.SetOwner(_alice);
        PutOnBattlefield(aliceCreature, _alice);

        zones.MoveCardTo(aliceCreature, ZoneType.Graveyard);

        aliceCreature.Zone.Should().Be(ZoneType.Graveyard);
        _alice.Zones.Graveyard.GetCards().Should().Contain(aliceCreature);
        _alice.Zones.Exile.GetCards().Should().NotContain(aliceCreature);

        aliceCreature.HasVoidCounter.Should().BeFalse();
    }

    // ── Activated ability shape + behavior ─────────────────────────────────

    [Fact]
    public void ActivatedAbility_CostsAreTapAndSacrificeThisCreature()
    {
        var dauthi = DauthiVoidwalkerFactory.Create(_alice);
        var ability = dauthi.Abilities.OfType<ActivatedAbility>().Single();

        ability.Costs.Should().HaveCount(2, "{T}, Sacrifice this creature");
        ability.Costs.OfType<ManaCostCost>().Should().BeEmpty();
        ability.Costs.OfType<AdditionalCost>()
            .Should().ContainSingle(c => c.CostType == AdditionalCostType.Tap);
        ability.Costs.OfType<AdditionalCost>()
            .Should().ContainSingle(c => c.CostType == AdditionalCostType.Sacrifice);
    }

    // The ability in a real game: ObjectChoicesAndExileLinksTests.

    // ── Helpers ───────────────────────────────────────────────────────────

    private static void PutOnBattlefield(ICard card, Player controller) =>
        Put(card, controller, ZoneType.Battlefield);

    private static void Put(ICard card, Player controller, ZoneType zone)
    {
        card.SetOwner(card.Owner ?? controller);
        card.SetController(controller);
        if (zone == ZoneType.Exile) controller.Zones.Exile.AddCard(card);
        else controller.Zones.Battlefield.AddCard(card);
        card.SetZone(zone);
    }
}
