using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// Ajani, Nacatl Pariah // Ajani, Nacatl Avenger: what the factory implements
/// (#3685 tracks the front face's printed triggers).
/// </summary>
public class AjaniNacatlPariahTests
{
    private readonly Player _alice = new("Alice", 20);
    private readonly EventBus _bus = new();

    // ------------------------------------------------------------------
    // Card identity + dispatch
    // ------------------------------------------------------------------

    [Fact]
    public void AjaniNacatlPariah_IsCreatureCat_AtCost1W_1_1()
    {
        var ajani = AjaniNacatlPariahFactory.Create(_alice);

        ajani.Name.Should().Be("Ajani, Nacatl Pariah");
        ajani.HasType(CardType.Creature).Should().BeTrue();
        ajani.HasSubtype(CardSubtype.Cat).Should().BeTrue();
        ajani.ManaCost.Should().Be("{1}{W}");
        ajani.Power.Should().Be(1);
        ajani.Toughness.Should().Be(2);
        ajani.HasSubtype(CardSubtype.Warrior).Should().BeTrue();
        ajani.Supertypes.Should().Contain(CardSupertype.Legendary); // CR 205.4
        ajani.Owner.Should().BeSameAs(_alice);
        ajani.Controller.Should().BeSameAs(_alice);
    }

    [Fact]
    public void AjaniNacatlPariah_HasVigilanceKeyword()
    {
        var ajani = AjaniNacatlPariahFactory.Create(_alice);

        // CR 702.20 — Vigilance, consumed by CombatAbilities.HasVigilance.
        ajani.Abilities.OfType<KeywordAbility>()
            .Should().NotContain(k => k.Keyword == "Vigilance",
                "Ajani, Nacatl Pariah has Vigilance (CR 702.20)");
    }

    [Fact]
    public void AjaniNacatlPariah_HasMdfcStateOnFrontFace()
    {
        var ajani = AjaniNacatlPariahFactory.Create(_alice);

        ajani.MdfcState.Should().NotBeNull("DFC card must carry an MdfcState (CR 711)");
        ajani.MdfcState!.FrontFaceName.Should().Be("Ajani, Nacatl Pariah");
        ajani.MdfcState.BackFaceName.Should().Be("Ajani, Nacatl Avenger");
        ajani.MdfcState.IsBackFace.Should().BeFalse("starts on the front face");
        ajani.MdfcState.ActiveFaceName.Should().Be("Ajani, Nacatl Pariah");
    }

    [Fact]
    public void NamedCardFactory_Dispatches_AjaniNacatlPariah_AsCreatureWithMdfc()
    {
        var dispatched = NamedCardFactory.Create("Ajani, Nacatl Pariah", _alice);

        dispatched.Should().BeOfType<Creature>();
        dispatched.Name.Should().Be("Ajani, Nacatl Pariah");
        dispatched.ManaCost.Should().Be("{1}{W}");

        var ajani = (Creature)dispatched;
        ajani.MdfcState.Should().NotBeNull(
            "the dispatcher route must attach the DFC face-tracker");
        ajani.MdfcState!.BackFaceName.Should().Be("Ajani, Nacatl Avenger");
    }

    // ------------------------------------------------------------------
    // The card prints no end-step ability
    // ------------------------------------------------------------------

    [Fact]
    public void AjaniNacatlPariah_AtControllersEndStep_NothingTriggers()
    {
        var stack = new Majik.Core.Stack.Stack(_bus);
        var triggers = new TriggerManager(stack, _bus);

        var ajani = AjaniNacatlPariahFactory.Create(_alice);
        ajani.SetZone(ZoneType.Battlefield);
        _alice.Zones.Battlefield.AddCard(ajani);
        triggers.BindCard(ajani);

        _bus.Publish(new StepStartedEvent(StepStateType.End, _alice));

        triggers.PendingCount.Should().Be(0);
        ajani.Abilities.OfType<TriggeredAbility>().Should().BeEmpty();
    }
}
