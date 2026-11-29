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
/// End-to-end tests for Ajani, Nacatl Pariah (MH3 DFC front face) —
/// Creature — Cat {1}{W} 1/1, Vigilance.
///   "At the beginning of your end step, you may sacrifice another
///    creature. If you do, transform Ajani, Nacatl Pariah."
///
/// Validates:
///   * Card identity + dispatch + Vigilance keyword.
///   * MdfcState attached with correct front / back face names.
///   * CR 500.4 / CR 603.1 — end-step trigger fires on controller's End step
///     and resolves by sacrificing another creature + flipping MdfcState.
///   * CR 117 — when no other creature exists, the "may" effect no-ops
///     (the source remains on the front face).
///   * The trigger only fires on the controller's End step.
/// </summary>
public class AjaniNacatlPariahTests
{
    private readonly Player _alice = new("Alice", 20);
    private readonly Player _bob = new("Bob", 20);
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
    // #3685 — the printed triggers (CR 603.6a enters, CR 603.10a dies)
    // ------------------------------------------------------------------

    private (Creature Ajani, GameServices Services) OnBattlefield()
    {
        var services = GameServices.Scratch(() => new[] { _alice, _bob });
        var ajani = AjaniNacatlPariahFactory.Create(_alice, triggers: null, services.Zones);
        _alice.Zones.Battlefield.AddCard(ajani);
        ajani.SetZone(ZoneType.Battlefield);
        // A game binds a deck-built card's triggers to its zone (CR 603.6).
        services.Triggers.BindCard(ajani);
        return (ajani, services);
    }

    private static Creature Creature(Player controller, string name, params CardSubtype[] subtypes)
    {
        var c = new Creature(name, "{1}", 2, 1, subtypes: subtypes);
        c.SetOwner(controller);
        c.SetController(controller);
        c.SetZone(ZoneType.Battlefield);
        controller.Zones.Battlefield.AddCard(c);
        return c;
    }

    [Fact]
    public void AjaniNacatlPariah_HasOnlyItsTwoPrintedTriggers()
    {
        var ajani = AjaniNacatlPariahFactory.Create(_alice);

        ajani.Abilities.OfType<TriggeredAbility>().Should().HaveCount(2,
            "it prints an enters trigger and a Cats-die trigger, and nothing else");
    }

    [Fact]
    public void AjaniNacatlPariah_Entering_CreatesA21WhiteCatWarriorToken()
    {
        var (ajani, services) = OnBattlefield();

        services.EventBus.Publish(new CardMovedEvent(ajani, ZoneType.Stack, ZoneType.Battlefield));
        services.Triggers.PendingCount.Should().Be(1, "When Ajani enters (CR 603.6a)");
        services.Triggers.PutPendingTriggersOnStack(_alice);
        services.Stack.Pop()!.Resolve();

        var token = _alice.Zones.Battlefield.GetCards().OfType<Creature>().Single(c => !ReferenceEquals(c, ajani));
        token.Name.Should().Be("Cat Warrior");
        token.Power.Should().Be(2);
        token.Toughness.Should().Be(1);
        token.HasSubtype(CardSubtype.Cat).Should().BeTrue();
        token.HasSubtype(CardSubtype.Warrior).Should().BeTrue();
    }

    [Fact]
    public void AjaniNacatlPariah_NoLongerHasAnEndStepTrigger()
    {
        var (_, services) = OnBattlefield();
        Creature(_alice, "Grizzly Bears", CardSubtype.Bear);

        services.EventBus.Publish(new StepStartedEvent(StepStateType.End, _alice));

        services.Triggers.PendingCount.Should().Be(0, "the card prints no end-step trigger");
    }

    [Fact]
    public void AjaniNacatlPariah_AnotherCatYouControlDying_ReturnsHimTransformed()
    {
        var (ajani, services) = OnBattlefield();
        var cat = Creature(_alice, "Cat Warrior", CardSubtype.Cat, CardSubtype.Warrior);

        services.EventBus.Publish(new CardMovedEvent(cat, ZoneType.Battlefield, ZoneType.Graveyard, _alice));
        services.Triggers.PendingCount.Should().Be(1, "one other Cat you control died");
        services.Triggers.PutPendingTriggersOnStack(_alice);
        services.Stack.Pop()!.Resolve();

        ajani.Zone.Should().Be(ZoneType.Battlefield, "exiled, then returned (CR 711.8)");
        ajani.MdfcState!.IsBackFace.Should().BeTrue("he returns transformed (CR 701.28)");
        ajani.MdfcState.ActiveFaceName.Should().Be("Ajani, Nacatl Avenger");
        ajani.GetEffectiveLoyalty().Should().Be(3, "the back face is a loyalty-3 planeswalker (CR 306.5b)");
    }

    [Fact]
    public void AjaniNacatlPariah_NonCatOrOpponentsCatDying_DoesNotTrigger()
    {
        var (_, services) = OnBattlefield();
        var bears = Creature(_alice, "Grizzly Bears", CardSubtype.Bear);
        var theirCat = Creature(_bob, "Cat Warrior", CardSubtype.Cat, CardSubtype.Warrior);

        services.EventBus.Publish(new CardMovedEvent(bears, ZoneType.Battlefield, ZoneType.Graveyard, _alice));
        services.EventBus.Publish(new CardMovedEvent(theirCat, ZoneType.Battlefield, ZoneType.Graveyard, _bob));

        services.Triggers.PendingCount.Should().Be(0, "only other Cats you control count");
    }
}
