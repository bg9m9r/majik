using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// End-to-end tests for Tamiyo, Inquisitive Student // Tamiyo, Seasoned
/// Scholar (MH3 transform DFC front face) — Legendary Creature — Moonfolk
/// Wizard {U} 0/3, Flying.
///   "Whenever Tamiyo attacks, investigate."
///   "When you draw your third card in a turn, exile Tamiyo, then return her
///    to the battlefield transformed under her owner's control."
///
/// Validates identity, dispatch and when the front face's abilities trigger.
/// The return and the back face are played in real games in
/// <c>TransformingPlaneswalkersInAGameTests</c> (Majik.Core.Api.Tests).
/// </summary>
public class TamiyoInquisitiveStudentTests
{
    private readonly Player _alice = new("Alice", 20);
    private readonly Player _bob = new("Bob", 20);

    private static (EventBus bus, ZoneService zones, Majik.Core.Stack.Stack stack, TriggerManager triggers) BuildEngine()
    {
        var bus = new EventBus();
        var rep = new ReplacementBus();
        var zones = new ZoneService(bus, rep);
        var stack = new Majik.Core.Stack.Stack(bus);
        var triggers = new TriggerManager(stack, bus);
        return (bus, zones, stack, triggers);
    }

    private static ICard MakeLibraryCard(string name, Player owner)
    {
        var c = new Creature(name, "{1}", 1, 1);
        c.SetOwner(owner);
        return c;
    }

    // ------------------------------------------------------------------
    // Identity + dispatch
    // ------------------------------------------------------------------

    [Fact]
    public void Tamiyo_Identity_MoonfolkWizard_0_3_AtU()
    {
        var t = TamiyoInquisitiveStudentFactory.Create(_alice);

        t.Name.Should().Be("Tamiyo, Inquisitive Student");
        t.HasType(CardType.Creature).Should().BeTrue();
        t.HasSubtype(CardSubtype.Moonfolk).Should().BeTrue();
        t.HasSubtype(CardSubtype.Wizard).Should().BeTrue();
        t.HasSupertype(CardSupertype.Legendary).Should().BeTrue();
        t.ManaCost.Should().Be("{U}");
        t.BasePower.Should().Be(0);
        t.BaseToughness.Should().Be(3);
        t.Owner.Should().BeSameAs(_alice);
        t.Controller.Should().BeSameAs(_alice);

        // CR 702.9 — Flying.
        t.Abilities.OfType<KeywordAbility>()
            .Should().Contain(k => k.Keyword == "Flying");

        // Two front-face triggers: attack→investigate + draw-third→transform.
        t.Abilities.OfType<TriggeredAbility>().Should().HaveCount(2);
    }

    [Fact]
    public void Tamiyo_HasMdfcState_OnFrontFace()
    {
        var t = TamiyoInquisitiveStudentFactory.Create(_alice);

        t.MdfcState.Should().NotBeNull("DFC card must carry an MdfcState (CR 711)");
        t.MdfcState!.FrontFaceName.Should().Be("Tamiyo, Inquisitive Student");
        t.MdfcState.BackFaceName.Should().Be("Tamiyo, Seasoned Scholar");
        t.MdfcState.IsBackFace.Should().BeFalse("starts on the front face");
        t.MdfcState.ActiveFaceName.Should().Be("Tamiyo, Inquisitive Student");
    }

    [Fact]
    public void NamedCardFactory_Dispatches_Tamiyo_AsCreatureWithMdfc()
    {
        var dispatched = NamedCardFactory.Create(
            "Tamiyo, Inquisitive Student // Tamiyo, Seasoned Scholar", _alice);

        dispatched.Should().BeOfType<Creature>();
        dispatched.Name.Should().Be("Tamiyo, Inquisitive Student");
        dispatched.ManaCost.Should().Be("{U}");

        var t = (Creature)dispatched;
        t.MdfcState.Should().NotBeNull(
            "the dispatcher route must attach the DFC face-tracker");
        t.MdfcState!.BackFaceName.Should().Be("Tamiyo, Seasoned Scholar");
    }

    // ------------------------------------------------------------------
    // CR 508.1f / CR 701.30 — attack → investigate
    // ------------------------------------------------------------------

    [Fact]
    public void Tamiyo_WhenAttacks_Investigates_CreatingOneClue()
    {
        var (bus, zones, stack, triggers) = BuildEngine();

        var t = TamiyoInquisitiveStudentFactory.Create(_alice, zones);
        t.SetZone(ZoneType.Battlefield);
        _alice.Zones.Battlefield.AddCard(t);
        triggers.BindCard(t);

        bus.Publish(new CreatureAttacksEvent(t, _bob));

        triggers.PendingCount.Should().Be(1,
            "the attack trigger fires when Tamiyo is declared as an attacker");

        triggers.PutPendingTriggersOnStack(_alice);
        stack.Pop()!.Resolve();

        var clues = _alice.Zones.Battlefield.GetCards()
            .OfType<Artifact>()
            .Where(a => a.HasSubtype(CardSubtype.Clue))
            .ToList();
        clues.Should().HaveCount(1, "investigate creates one Clue token (CR 701.30)");
        clues[0].IsToken.Should().BeTrue();
    }

    [Fact]
    public void Tamiyo_AttackTrigger_DoesNotFire_ForAnotherAttacker()
    {
        var (bus, zones, _, triggers) = BuildEngine();

        var t = TamiyoInquisitiveStudentFactory.Create(_alice, zones);
        t.SetZone(ZoneType.Battlefield);
        _alice.Zones.Battlefield.AddCard(t);
        triggers.BindCard(t);

        var bears = new Creature("Grizzly Bears", "{1}{G}", 2, 2);
        bears.SetOwner(_alice);
        bears.SetController(_alice);
        bears.SetZone(ZoneType.Battlefield);
        _alice.Zones.Battlefield.AddCard(bears);

        // A different creature attacking must not fire Tamiyo's per-attacker
        // trigger (CR 508.1f — "Whenever Tamiyo attacks").
        bus.Publish(new CreatureAttacksEvent(bears, _bob));

        triggers.PendingCount.Should().Be(0);
    }

    // ------------------------------------------------------------------
    // CR 603.2 — your third draw in a turn
    // ------------------------------------------------------------------

    private void Draw(EventBus bus, Player player)
    {
        player.RecordCardDrawn();
        bus.Publish(new CardDrawnEvent(MakeLibraryCard("card", player), player));
    }

    [Fact]
    public void Tamiyo_TriggersOnYourThirdDraw_Once()
    {
        var (bus, zones, _, triggers) = BuildEngine();
        var t = TamiyoInquisitiveStudentFactory.Create(_alice, zones);
        t.SetZone(ZoneType.Battlefield);
        _alice.Zones.Battlefield.AddCard(t);
        triggers.BindCard(t);

        Draw(bus, _alice);
        Draw(bus, _alice);
        triggers.PendingCount.Should().Be(0);
        Draw(bus, _alice);
        triggers.PendingCount.Should().Be(1);
        Draw(bus, _alice);
        triggers.PendingCount.Should().Be(1, "only the third");
    }

    [Fact]
    public void Tamiyo_OpponentDraws_DoNotCountTowardThird()
    {
        var (bus, zones, _, triggers) = BuildEngine();
        var t = TamiyoInquisitiveStudentFactory.Create(_alice, zones);
        t.SetZone(ZoneType.Battlefield);
        _alice.Zones.Battlefield.AddCard(t);
        triggers.BindCard(t);

        Draw(bus, _bob);
        Draw(bus, _bob);
        Draw(bus, _bob);

        triggers.PendingCount.Should().Be(0, "the trigger is \"you draw\"");
    }
}
