using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.CardData.Factories;

/// <summary>
/// Unit tests for <see cref="ForebodingRuinsFactory"/> — Foreboding Ruins, a
/// Shadows over Innistrad "buddy land" / "slow land" (B/R). Oracle text:
///   "As this land enters, you may reveal a Swamp or Mountain card from your
///    hand. If you don't, this land enters tapped.
///    {T}: Add {B} or {R}."
///
/// Covers:
/// - Identity (Land, nonbasic, no printed subtype).
/// - Two mana abilities producing {B} and {R} respectively (CR 605.1).
/// - No activated / triggered abilities beyond mana.
/// - ETB-tapped predicate via <see cref="ConditionalEntersTappedReplacement"/>
///   (CR 614.1c), reveal asked of the controller (#4006 review), so: empty hand -> tapped; a Swamp card in
///   hand -> untapped; a Mountain card in hand -> untapped; an unrelated
///   (non-Swamp/Mountain) card in hand -> tapped; opponent's hand doesn't
///   count; self excluded from the hand search.
/// - Dispatcher routing through <see cref="NamedCardFactory"/>.
/// - Single-arg path registers no replacement.
/// </summary>
[Trait("Color", "BR")]
public class ForebodingRuinsFactoryTests
{
    private readonly Player _alice = new("Alice", 20);

    // -----------------------------------------------------------------------
    // Identity + dispatch
    // -----------------------------------------------------------------------
    [Fact]
    public void ForebodingRuins_IsNotBasic()
    {
        var land = ForebodingRuinsFactory.Create(_alice);
        land.HasSupertype(CardSupertype.Basic).Should().BeFalse(
            "buddy lands are nonbasic");
    }

    [Fact]
    public void ForebodingRuins_HasTwoManaAbilities_ProducingBR()
    {
        var land = (Land)NamedCardFactory.Create("Foreboding Ruins", _alice);
        var mana = land.Abilities.OfType<ManaAbility>().ToList();

        mana.Should().HaveCount(2, "Foreboding Ruins taps for {B} or {R}");
        mana.Should().Contain(m => m.ManaGenerated.Black == 1);
        mana.Should().Contain(m => m.ManaGenerated.Red == 1);
    }

    [Fact]
    public void ForebodingRuins_HasNoActivatedOrTriggeredAbilities()
    {
        var land = ForebodingRuinsFactory.Create(_alice);

        land.Abilities.OfType<ActivatedAbility>().Should().BeEmpty(
            "buddy lands have no non-mana activated abilities");
        land.Abilities.OfType<TriggeredAbility>().Should().BeEmpty(
            "the ETB-tapped clause is a replacement effect, not a trigger");
    }

    // -----------------------------------------------------------------------
    // ETB-tapped predicate (CR 614.1c) — "reveal a Swamp or Mountain card"
    // -----------------------------------------------------------------------

    [Fact]
    public async Task ForebodingRuins_EntersTapped_WhenHandHasNoSwampOrMountain()
    {
        var bus = new ReplacementBus();
        var land = ForebodingRuinsFactory.Create(_alice, replacements: bus);

        var after = await ApplyEtbAsync(bus, land, _alice, reveal: true);

        after.EntersTapped.Should().BeTrue(
            "no Swamp-or-Mountain card in hand to reveal");
    }

    [Fact]
    public async Task ForebodingRuins_EntersUntapped_WhenHandHasSwamp()
    {
        var bus = new ReplacementBus();
        SeedHand("Swamp", _alice);
        var land = ForebodingRuinsFactory.Create(_alice, replacements: bus);

        var after = await ApplyEtbAsync(bus, land, _alice, reveal: true);

        after.EntersTapped.Should().BeFalse(
            "a Swamp card in hand can be revealed -> untapped");
    }

    [Fact]
    public async Task ForebodingRuins_EntersUntapped_WhenHandHasMountain()
    {
        var bus = new ReplacementBus();
        SeedHand("Mountain", _alice);
        var land = ForebodingRuinsFactory.Create(_alice, replacements: bus);

        var after = await ApplyEtbAsync(bus, land, _alice, reveal: true);

        after.EntersTapped.Should().BeFalse(
            "a Mountain card in hand can be revealed -> untapped");
    }

    [Fact]
    public async Task ForebodingRuins_EntersTapped_WhenHandHasOnlyUnrelatedCard()
    {
        // A Plains is neither a Swamp nor a Mountain card, so nothing is
        // revealable -> enters tapped.
        var bus = new ReplacementBus();
        SeedHand("Plains", _alice);
        var land = ForebodingRuinsFactory.Create(_alice, replacements: bus);

        var after = await ApplyEtbAsync(bus, land, _alice, reveal: true);

        after.EntersTapped.Should().BeTrue(
            "a Plains is neither a Swamp nor a Mountain card");
    }

    [Fact]
    public async Task ForebodingRuins_EntersTapped_WhenOnlyOpponentHasSwamp()
    {
        // "from your hand" — opponent's hand doesn't satisfy the predicate.
        var bus = new ReplacementBus();
        var bob = new Player("Bob", 20);
        SeedHand("Swamp", bob);
        SeedHand("Mountain", bob);

        var land = ForebodingRuinsFactory.Create(_alice, replacements: bus);
        var after = await ApplyEtbAsync(bus, land, _alice, reveal: true);

        after.EntersTapped.Should().BeTrue(
            "only the controller's own hand can be revealed");
    }

    [Fact]
    public async Task ForebodingRuins_PredicateExcludesSelf()
    {
        // On a normal play the entering Foreboding Ruins is in hand at
        // predicate time. It is not a Swamp/Mountain card and is excluded by
        // reference, so an otherwise-empty hand still enters tapped.
        var bus = new ReplacementBus();
        var land = ForebodingRuinsFactory.Create(_alice, replacements: bus);
        _alice.Zones.Hand.AddCard(land);
        land.SetZone(ZoneType.Hand);

        var after = await ApplyEtbAsync(bus, land, _alice, reveal: true);

        after.EntersTapped.Should().BeTrue(
            "the land itself isn't a Swamp/Mountain card and can't reveal itself");
    }

    [Fact]
    public async Task ForebodingRuins_EntersTapped_WhenHandHasSwamp_ButTheRevealIsDeclined()
    {
        // CR 614.10: "you may reveal" is the player's choice, not the engine's.
        var bus = new ReplacementBus();
        SeedHand("Swamp", _alice);
        var land = ForebodingRuinsFactory.Create(_alice, replacements: bus);

        var after = await ApplyEtbAsync(bus, land, _alice, reveal: false);

        after.EntersTapped.Should().BeTrue("the player declined to reveal");
    }

    [Fact]
    public async Task ForebodingRuins_ARevealCountsOnlyForTheEntryItWasMadeFor()
    {
        // CR 400.7: entering again is a new object; last entry's reveal does not carry over.
        var bus = new ReplacementBus();
        SeedHand("Swamp", _alice);
        var land = ForebodingRuinsFactory.Create(_alice, replacements: bus);

        (await ApplyEtbAsync(bus, land, _alice, reveal: true)).EntersTapped.Should().BeFalse();
        (await ApplyEtbAsync(bus, land, _alice, reveal: false)).EntersTapped.Should().BeTrue(
            "the second entry was not revealed for");
    }

    // -----------------------------------------------------------------------
    // Args validation
    // -----------------------------------------------------------------------

    [Fact]
    public void ForebodingRuins_Create_ThrowsOnNullOwner()
    {
        var act = () => ForebodingRuinsFactory.Create((Player)null!);
        act.Should().Throw<ArgumentNullException>();
    }

    // -----------------------------------------------------------------------
    // Helpers
    // -----------------------------------------------------------------------

    private static void SeedHand(string name, Player owner)
    {
        var card = NamedCardFactory.Create(name, owner);
        owner.Zones.Hand.AddCard(card);
        card.SetZone(ZoneType.Hand);
    }

    /// <summary>The land enters from hand through the async path a real game
    /// takes; the controller's seat answers the reveal with
    /// <paramref name="reveal"/> if it is asked.</summary>
    private static async Task<ZoneMoveIntent> ApplyEtbAsync(ReplacementBus bus, Land land, Player controller, bool reveal)
    {
        var agent = new Majik.Core.Players.Agents.ScriptedAgent();
        agent.QueueYesNo(reveal);
        var ctx = ResolutionContext.For(controller, agent, game: null, chosenTargets: null);
        var intent = new ZoneMoveIntent(
            Card: land,
            FromZone: ZoneType.Hand,
            ToZone: ZoneType.Battlefield,
            Controller: controller);

        var after = await bus.ApplyAsync(intent, ctx);
        after.Should().NotBeNull();
        return after!;
    }
}
