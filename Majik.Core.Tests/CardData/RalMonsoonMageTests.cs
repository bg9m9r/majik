using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Spells;
using Majik.Core.Targeting;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// End-to-end tests for Ral, Monsoon Mage // Ral, Leyline Prodigy (MH3-style
/// transform DFC). Front face: Legendary Creature — Human Wizard {1}{R} 1/3.
///   "Instant and sorcery spells you cast cost {1} less to cast.
///    Whenever you cast an instant or sorcery spell during your turn, flip a
///    coin. If you lose the flip, Ral deals 1 damage to you. If you win the
///    flip, you may exile Ral. If you do, return him to the battlefield
///    transformed under his owner's control."
/// Back face: Legendary Planeswalker — Ral (Ral, Leyline Prodigy), loyalty 2.
///
/// Validates identity, dispatch, the cost reduction and which casts trigger.
/// The flip, the return and the back face are played in real games in
/// <c>TransformingPlaneswalkersInAGameTests</c> (Majik.Core.Api.Tests).
/// </summary>
public class RalMonsoonMageTests
{
    private readonly Player _alice = new("Alice", 20);
    private readonly Player _bob = new("Bob", 20);

    private static (EventBus bus, Majik.Core.Stack.Stack stack, TriggerManager triggers) BuildEngine()
    {
        var bus = new EventBus();
        var stack = new Majik.Core.Stack.Stack(bus);
        var triggers = new TriggerManager(stack, bus);
        return (bus, stack, triggers);
    }

    private static ISpell MakeSpell(string name, string cost, CardType type, Player controller)
    {
        Card card = type == CardType.Instant
            ? new Instant(name, cost)
            : type == CardType.Sorcery
                ? new Sorcery(name, cost)
                : new Creature(name, cost, 1, 1);
        card.SetOwner(controller);
        card.SetController(controller);
        return new Majik.Core.Spells.Spell(card, controller, new List<ITarget>(), new List<ICost>());
    }

    // ------------------------------------------------------------------
    // Identity + dispatch
    // ------------------------------------------------------------------

    [Fact]
    public void Ral_Identity_HumanWizard_1_3_At1R()
    {
        var ral = RalMonsoonMageFactory.Create(_alice);

        ral.Name.Should().Be("Ral, Monsoon Mage");
        ral.HasType(CardType.Creature).Should().BeTrue();
        ral.HasSubtype(CardSubtype.Human).Should().BeTrue();
        ral.HasSubtype(CardSubtype.Wizard).Should().BeTrue();
        ral.HasSupertype(CardSupertype.Legendary).Should().BeTrue();
        ral.ManaCost.Should().Be("{1}{R}");
        ral.BasePower.Should().Be(1);
        ral.BaseToughness.Should().Be(3);
        ral.Owner.Should().BeSameAs(_alice);
        ral.Controller.Should().BeSameAs(_alice);
    }

    [Fact]
    public void Ral_HasMdfcState_OnFrontFace()
    {
        var ral = RalMonsoonMageFactory.Create(_alice);

        ral.MdfcState.Should().NotBeNull("DFC card must carry an MdfcState (CR 711)");
        ral.MdfcState!.FrontFaceName.Should().Be("Ral, Monsoon Mage");
        ral.MdfcState.BackFaceName.Should().Be("Ral, Leyline Prodigy");
        ral.MdfcState.IsBackFace.Should().BeFalse("starts on the front face");
        ral.MdfcState.ActiveFaceName.Should().Be("Ral, Monsoon Mage");
    }

    [Fact]
    public void NamedCardFactory_Dispatches_Ral_AsCreatureWithMdfc()
    {
        var dispatched = NamedCardFactory.Create(
            "Ral, Monsoon Mage // Ral, Leyline Prodigy", _alice);

        dispatched.Should().BeOfType<Creature>();
        dispatched.Name.Should().Be("Ral, Monsoon Mage");
        dispatched.ManaCost.Should().Be("{1}{R}");

        var ral = (Creature)dispatched;
        ral.MdfcState.Should().NotBeNull(
            "the dispatcher route must attach the DFC face-tracker");
        ral.MdfcState!.BackFaceName.Should().Be("Ral, Leyline Prodigy");
    }

    // ------------------------------------------------------------------
    // CR 117.7 — instant/sorcery cost reduction (Baral shape)
    // ------------------------------------------------------------------

    [Fact]
    public void Ral_ReducesInstantAndSorceryCost_ByOneGeneric()
    {
        var ral = RalMonsoonMageFactory.Create(_alice);
        ral.SetZone(ZoneType.Battlefield);
        _alice.Zones.Battlefield.AddCard(ral);

        // {R} has no generic to shave, so verify the reducer is discovered and
        // applied on a spell that has generic mana: {2}{U} drops to {1}{U}.
        var divination = new Sorcery("Divination", "{2}{U}");
        divination.SetOwner(_alice);
        divination.SetController(_alice);
        var divCost = CostReduction.GetEffectiveCost(divination, _alice);
        divCost.Generic.Should().Be(1, "Ral shaves {1} generic off instant/sorcery casts");
    }

    // ------------------------------------------------------------------
    // CR 603.1 — cast trigger: your instant or sorcery
    // ------------------------------------------------------------------

    [Theory]
    [InlineData(CardType.Instant, 1)]
    [InlineData(CardType.Sorcery, 1)]
    [InlineData(CardType.Creature, 0)]
    public void Ral_CastTrigger_FiresOnlyForAnInstantOrSorcery(CardType type, int pending)
    {
        var (bus, _, triggers) = BuildEngine();
        var ral = RalMonsoonMageFactory.Create(_alice);
        ral.SetZone(ZoneType.Battlefield);
        _alice.Zones.Battlefield.AddCard(ral);
        triggers.BindCard(ral);

        bus.Publish(new SpellCastEvent(MakeSpell("Spell", "{U}", type, _alice)));

        triggers.PendingCount.Should().Be(pending);
    }

    [Fact]
    public void Ral_CastTrigger_DoesNotFire_ForAnOpponentsSpell()
    {
        var (bus, _, triggers) = BuildEngine();
        var ral = RalMonsoonMageFactory.Create(_alice);
        ral.SetZone(ZoneType.Battlefield);
        _alice.Zones.Battlefield.AddCard(ral);
        triggers.BindCard(ral);

        bus.Publish(new SpellCastEvent(MakeSpell("Opt", "{U}", CardType.Instant, _bob)));

        triggers.PendingCount.Should().Be(0);
    }
}
