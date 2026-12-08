using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Combat;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.CardData.Factories;

/// <summary>
/// Unit tests for <see cref="HellsparkElementalFactory"/>.
///
/// Hellspark Elemental — Creature — Elemental {1}{R} (Eventide):
///   "Trample, haste
///    At the beginning of the end step, sacrifice this creature.
///    Unearth {1}{R}"
///
/// Covers:
///   - Card identity (name, type, 3/1, mana cost, Elemental, owner/controller).
///   - <see cref="NamedCardFactory"/> dispatch by name.
///   - Trample + Haste keyword markers present (CombatAbilities.HasHaste true).
///   - End-step sacrifice trigger fires (battlefield → graveyard) on any
///     end step.
///
/// Unearth is bound from the keyword line (ZoneKeywords, #4863) and proved in real games (ZoneKeywordsInAGameTests).
/// </summary>
[Trait("Color", "R")]
public class HellsparkElementalFactoryTests
{
    private readonly Player _alice = new("Alice", 20);
    private readonly EventBus _bus = new();
    private readonly ZoneService _zones;

    public HellsparkElementalFactoryTests()
    {
        _zones = new ZoneService(_bus);
    }

    // -----------------------------------------------------------------------
    // Identity + dispatch
    // -----------------------------------------------------------------------

    [Fact]
    public void Identity_CreatureRed_ThreeOne_Elemental()
    {
        var card = HellsparkElementalFactory.Create(_alice);

        card.Name.Should().Be("Hellspark Elemental");
        card.Should().BeOfType<Creature>();
        card.ManaCost.Should().Be("{1}{R}");
        card.HasType(CardType.Creature).Should().BeTrue();
        card.GetPower().Should().Be(3);
        card.GetToughness().Should().Be(1);
        card.HasSubtype(CardSubtype.Elemental).Should().BeTrue();
        card.Owner.Should().BeSameAs(_alice);
        card.Controller.Should().BeSameAs(_alice);
    }
    // -----------------------------------------------------------------------
    // Keywords
    // -----------------------------------------------------------------------

    [Fact]
    public void HasTrampleAndHaste_KeywordMarkers()
    {
        var card = HellsparkElementalFactory.Create(_alice);

        card.Abilities.OfType<KeywordAbility>().Select(k => k.Keyword)
            .Should().Contain(new[] { "Trample", "Haste" });
        CombatAbilities.HasHaste(card).Should().BeTrue(
            "printed Haste lets Hellspark attack the turn it enters (CR 702.10)");
    }

    // -----------------------------------------------------------------------
    // End-step sacrifice trigger
    // -----------------------------------------------------------------------

    [Fact]
    public void EndStep_SacrificesItself_BattlefieldToGraveyard()
    {
        var stack = new Majik.Core.Stack.Stack(_bus);
        var triggers = new TriggerManager(stack, _bus);

        var card = HellsparkElementalFactory.Create(_alice, _zones, triggers);
        _alice.Zones.Battlefield.AddCard(card);
        card.SetZone(ZoneType.Battlefield);

        card.Zone.Should().Be(ZoneType.Battlefield);

        // Begin an end step — the sacrifice trigger fires.
        _bus.Publish(new StepStartedEvent(StepStateType.End, _alice));
        triggers.PutPendingTriggersOnStack(_alice);

        var resolver = new StackResolver(_bus, _zones);
        while (!stack.IsEmpty)
        {
            resolver.ResolveTop(stack);
        }

        card.Zone.Should().Be(ZoneType.Graveyard,
            "CR 603.2 / CR 701.16 — at the beginning of the end step, sacrifice this creature");
        _alice.Zones.Graveyard.GetCards().Should().Contain(card);
        _alice.Zones.Battlefield.GetCards().Should().NotContain(card);
    }

    [Fact]
    public void SelfSac_OnProdPath_PublishesPermanentSacrificedEvent()
    {
        // resolve-time-fx-sacrifice-bus pay-down: the routed prod overload
        // (Create(Player, ContinuousEffectsService)) threads effects.EventBus
        // into the end-step self-sac resolve closure so the CR 701.16
        // sacrifice publishes a PermanentSacrificedEvent (CR 701.16a). Drives
        // the card EXACTLY as the prod GameFacade build does.
        var bus = new EventBus();
        var effects = new ContinuousEffectsService(bus);

        var captured = new System.Collections.Generic.List<PermanentSacrificedEvent>();
        bus.Subscribe<PermanentSacrificedEvent>(captured.Add);

        var built = NamedCardFactory.Create("Hellspark Elemental", _alice, effects);
        built.Should().BeOfType<Creature>();
        var card = (Creature)built;
        _alice.Zones.Battlefield.AddCard(card);
        card.SetZone(ZoneType.Battlefield);

        var trigger = card.Abilities.OfType<TriggeredAbility>()
            .Single(t => t.Condition is EventTriggerCondition<StepStartedEvent>);
        foreach (var e in trigger.Effects) e.Execute();

        captured.Should().ContainSingle(
            "the prod effects-aware dispatch threads the bus so the end-step "
            + "self-sacrifice publishes PermanentSacrificedEvent (CR 701.16a)")
            .Which.SacrificingPlayer.Should().BeSameAs(_alice);
        card.Zone.Should().Be(ZoneType.Graveyard);
        _alice.Zones.Graveyard.GetCards().Should().Contain(card);
    }
}
