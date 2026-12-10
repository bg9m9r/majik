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
/// Tests for Delver of Secrets — DFC front face (Innistrad, {U}).
///
/// Covers:
///   - Card identity (name, type, subtypes, P/T, mana cost).
///   - MdfcState attached with correct front / back face names (CR 711).
///   - Upkeep trigger structure (filtered to controller's own upkeep,
///     active only on the battlefield).
///   - Mechanic: upkeep peek + transform when top is instant or sorcery.
///   - Non-instant/sorcery top: no transform, no reveal event.
///   - Empty-library edge: no transform, no draw-from-empty flag.
///   - Live wiring: TriggerManager surfaces the trigger as pending on the
///     controller's Upkeep StepStartedEvent.
///   - Reveal event emission on the trigger flip case.
///   - NamedCardFactory dispatch.
/// </summary>
public class DelverOfSecretsTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    [Fact]
    public void DelverOfSecrets_IsCreature_HumanWizard_1_1_AtCostU()
    {
        var delver = (Creature)_game.Game.CreateCard(_alice, "Delver of Secrets");

        delver.Name.Should().Be("Delver of Secrets");
        delver.ManaCost.Should().Be("{U}");
        delver.HasType(CardType.Creature).Should().BeTrue();
        delver.HasSubtype(CardSubtype.Human).Should().BeTrue();
        delver.HasSubtype(CardSubtype.Wizard).Should().BeTrue();
        delver.BasePower.Should().Be(1);
        delver.BaseToughness.Should().Be(1);
        delver.Owner.Should().BeSameAs(_alice);
        delver.Controller.Should().BeSameAs(_alice);
    }

    [Fact]
    public void DelverOfSecrets_HasMdfcStateOnFrontFace()
    {
        var delver = (Creature)_game.Game.CreateCard(_alice, "Delver of Secrets");

        delver.MdfcState.Should().NotBeNull("DFC card must carry an MdfcState (CR 711)");
        delver.MdfcState!.FrontFaceName.Should().Be("Delver of Secrets");
        delver.MdfcState.BackFaceName.Should().Be("Insectile Aberration");
        delver.MdfcState.IsBackFace.Should().BeFalse("starts on the front face");
        delver.MdfcState.ActiveFaceName.Should().Be("Delver of Secrets");
    }

    [Fact]
    public void DelverOfSecrets_HasUpkeepTrigger_OnlyOnBattlefield()
    {
        var delver = (Creature)_game.Game.CreateCard(_alice, "Delver of Secrets");

        var triggers = delver.Abilities.OfType<TriggeredAbility>().ToList();
        triggers.Should().HaveCount(1);

        var trigger = triggers[0];
        trigger.ActiveZones.Should().Contain(ZoneType.Battlefield);
        trigger.ActiveZones.Should().NotContain(ZoneType.Hand);
    }

    [Fact]
    public void DelverOfSecrets_Upkeep_TopIsInstant_Transforms()
    {
        // Lightning Bolt (Instant) on top of Alice's library → Delver flips.
        var bolt = new Instant("Lightning Bolt", "R") { Owner = _alice };
        _game.Place(_alice, bolt, ZoneType.Library);
        _game.Script(_alice).QueueYesNo(true);

        var delver = (Creature)_game.Game.CreateCard(_alice, "Delver of Secrets");
        _game.Place(_alice, delver);

        var trigger = delver.Abilities.OfType<TriggeredAbility>().Single();
        foreach (var e in trigger.Effects) e.Execute();

        // Bolt stays on top of library — peek does not move it.
        _alice.Zones.Library.GetCards().Should().Contain(bolt);
        _alice.Zones.Hand.GetCards().Should().NotContain(bolt);

        // MdfcState flipped to back face.
        delver.MdfcState!.IsBackFace.Should().BeTrue(
            "CR 701.28 — instant on top transforms Delver to Insectile Aberration");
        delver.MdfcState.ActiveFaceName.Should().Be("Insectile Aberration");
    }

    [Fact]
    public void DelverOfSecrets_Upkeep_TopIsSorcery_Transforms()
    {
        var divination = new Sorcery("Divination", "2U") { Owner = _alice };
        _game.Place(_alice, divination, ZoneType.Library);
        _game.Script(_alice).QueueYesNo(true);

        var delver = (Creature)_game.Game.CreateCard(_alice, "Delver of Secrets");
        _game.Place(_alice, delver);

        var trigger = delver.Abilities.OfType<TriggeredAbility>().Single();
        foreach (var e in trigger.Effects) e.Execute();

        delver.MdfcState!.IsBackFace.Should().BeTrue(
            "sorcery on top also flips Delver");
    }

    [Fact]
    public void DelverOfSecrets_Upkeep_TopIsCreature_DoesNotTransform()
    {
        // A non-instant/sorcery on top → no flip, no reveal.
        var grizzly = new Creature(
            "Grizzly Bears", "1G", 2, 2,
            subtypes: new[] { CardSubtype.Bear }) { Owner = _alice };
        _game.Place(_alice, grizzly, ZoneType.Library);
        _game.Script(_alice).QueueYesNo(true);

        var delver = (Creature)_game.Game.CreateCard(_alice, "Delver of Secrets");
        _game.Place(_alice, delver);

        var trigger = delver.Abilities.OfType<TriggeredAbility>().Single();
        foreach (var e in trigger.Effects) e.Execute();

        delver.MdfcState!.IsBackFace.Should().BeFalse(
            "non-instant/sorcery top card does not transform Delver");
        delver.MdfcState.ActiveFaceName.Should().Be("Delver of Secrets");
    }

    [Fact]
    public void DelverOfSecrets_Upkeep_EmptyLibrary_NoTransform_NoDrawFromEmpty()
    {
        // Looking at an empty library is not a draw — no transform and no
        // "tried to draw from empty library" flag (CR 701.19 vs CR 120.3).
        _alice.Zones.Library.GetCards().Should().BeEmpty();

        var delver = (Creature)_game.Game.CreateCard(_alice, "Delver of Secrets");
        _game.Place(_alice, delver);

        var trigger = delver.Abilities.OfType<TriggeredAbility>().Single();
        foreach (var e in trigger.Effects) e.Execute();

        delver.MdfcState!.IsBackFace.Should().BeFalse();
        _alice.TriedToDrawFromEmptyLibrary.Should().BeFalse(
            "looking is not drawing");
    }

    [Fact]
    public void DelverOfSecrets_LiveWiring_UpkeepStepRegistersPendingTrigger()
    {
        var bus = _game.Services.EventBus;
        var triggers = _game.Services.Triggers;

        var bolt = new Instant("Lightning Bolt", "R") { Owner = _alice };
        _game.Place(_alice, bolt, ZoneType.Library);

        var delver = (Creature)_game.Game.CreateCard(_alice, "Delver of Secrets");
        _game.Place(_alice, delver);

        // Bob's upkeep — Alice's Delver does NOT trigger (only her own).
        bus.Publish(new StepStartedEvent(StepStateType.Upkeep, _bob));
        triggers.PendingCount.Should().Be(0,
            "Delver only triggers on its controller's own upkeep");

        // Alice's upkeep — trigger surfaces as pending.
        bus.Publish(new StepStartedEvent(StepStateType.Upkeep, _alice));
        triggers.PendingCount.Should().Be(1);
    }

    [Fact]
    public async Task DelverOfSecrets_EmitsRevealedEvent_WhenInstantOnTop()
    {
        var bus = _game.Services.EventBus;

        var bolt = new Instant("Lightning Bolt", "R") { Owner = _alice };
        _game.Place(_alice, bolt, ZoneType.Library);
        _game.Script(_alice).QueueYesNo(true);

        var revealed = new List<CardRevealedEvent>();
        bus.Subscribe<CardRevealedEvent>(revealed.Add);

        var delver = (Creature)_game.Game.CreateCard(_alice, "Delver of Secrets");
        _game.Place(_alice, delver);

        var trigger = delver.Abilities.OfType<TriggeredAbility>().Single();
        await trigger.ResolveAsync(agent: null, game: _game.Context(_alice));

        revealed.Should().HaveCount(1);
        revealed[0].Card.Should().BeSameAs(bolt);
        revealed[0].Reason.Should().Be("Delver of Secrets");
        revealed[0].From.Should().Be(ZoneType.Library);
    }

    [Fact]
    public async Task DelverOfSecrets_EmitsNoRevealedEvent_WhenControllerDeclines()
    {
        var bus = _game.Services.EventBus;

        var grizzly = new Creature(
            "Grizzly Bears", "1G", 2, 2,
            subtypes: new[] { CardSubtype.Bear }) { Owner = _alice };
        _game.Place(_alice, grizzly, ZoneType.Library);
        _game.Script(_alice).QueueYesNo(false);

        var revealed = new List<CardRevealedEvent>();
        bus.Subscribe<CardRevealedEvent>(revealed.Add);

        var delver = (Creature)_game.Game.CreateCard(_alice, "Delver of Secrets");
        _game.Place(_alice, delver);

        var trigger = delver.Abilities.OfType<TriggeredAbility>().Single();
        await trigger.ResolveAsync(agent: null, game: _game.Context(_alice));

        revealed.Should().BeEmpty("the controller declined to reveal the card");
    }

    [Fact]
    public void NamedCardFactory_Dispatches_DelverOfSecrets_AsCreatureWithMdfc()
    {
        var card = NamedCardFactory.Create("Delver of Secrets", _alice);

        card.Should().BeOfType<Creature>();
        card.Name.Should().Be("Delver of Secrets");
        card.HasType(CardType.Creature).Should().BeTrue();
        card.HasSubtype(CardSubtype.Human).Should().BeTrue();
        card.HasSubtype(CardSubtype.Wizard).Should().BeTrue();
        card.Owner.Should().Be(_alice);
        card.Abilities.OfType<TriggeredAbility>().Should().HaveCount(1);

        var delver = (Creature)card;
        delver.BasePower.Should().Be(1);
        delver.BaseToughness.Should().Be(1);

        delver.MdfcState.Should().NotBeNull(
            "DelverOfSecretsFactory must attach an MdfcState (CR 711)");
        delver.MdfcState!.FrontFaceName.Should().Be("Delver of Secrets");
        delver.MdfcState.BackFaceName.Should().Be("Insectile Aberration");
    }
}
