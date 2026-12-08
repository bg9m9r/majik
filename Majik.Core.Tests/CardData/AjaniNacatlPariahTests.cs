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
using Majik.TestSupport;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// Ajani, Nacatl Pariah // Ajani, Nacatl Avenger: identity, dispatch and what
/// does not trigger. Both faces are played in real games in
/// <c>TransformingPlaneswalkersInAGameTests</c> (Majik.Core.Api.Tests).
/// </summary>
public class AjaniNacatlPariahTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Majik.Core.Events.IEventBus _bus => _game.Services.EventBus;

    // ------------------------------------------------------------------
    // Card identity + dispatch
    // ------------------------------------------------------------------

    [Fact]
    public void AjaniNacatlPariah_IsCreatureCat_AtCost1W_1_2()
    {
        var ajani = (Creature)_game.Game.CreateCard(_alice, "Ajani, Nacatl Pariah // Ajani, Nacatl Avenger");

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
    public void AjaniNacatlPariah_HasNoVigilance()
    {
        var ajani = (Creature)_game.Game.CreateCard(_alice, "Ajani, Nacatl Pariah // Ajani, Nacatl Avenger");

        ajani.Abilities.OfType<KeywordAbility>()
            .Should().NotContain(k => k.Keyword == "Vigilance", "the card prints none");
    }

    [Fact]
    public void AjaniNacatlPariah_HasMdfcStateOnFrontFace()
    {
        var ajani = (Creature)_game.Game.CreateCard(_alice, "Ajani, Nacatl Pariah // Ajani, Nacatl Avenger");

        ajani.MdfcState.Should().NotBeNull("DFC card must carry an MdfcState (CR 711)");
        ajani.MdfcState!.FrontFaceName.Should().Be("Ajani, Nacatl Pariah");
        ajani.MdfcState.BackFaceName.Should().Be("Ajani, Nacatl Avenger");
        ajani.MdfcState.IsBackFace.Should().BeFalse("starts on the front face");
        ajani.MdfcState.ActiveFaceName.Should().Be("Ajani, Nacatl Pariah");
    }

    [Fact]
    public void NamedCardFactory_Dispatches_AjaniNacatlPariah_AsCreatureWithMdfc()
    {
        var dispatched = NamedCardFactory.Create(
            "Ajani, Nacatl Pariah // Ajani, Nacatl Avenger", _alice);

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
        var triggers = _game.Services.Triggers;

        var ajani = (Creature)_game.Game.CreateCard(_alice, "Ajani, Nacatl Pariah // Ajani, Nacatl Avenger");
        _game.Place(_alice, ajani);
        triggers.BindCard(ajani);

        _bus.Publish(new StepStartedEvent(StepStateType.End, _alice));

        triggers.PendingCount.Should().Be(0);
    }
}
