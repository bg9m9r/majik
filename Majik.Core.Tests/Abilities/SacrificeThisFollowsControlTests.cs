using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.Abilities;

/// <summary>
/// #4225 — "sacrifice this unless you pay" is done by the ability's
/// controller (CR 603.3a), and a player can sacrifice only a permanent they
/// control (CR 701.21a). If control of the source changes while the trigger
/// waits on the stack, the unpaid sacrifice does nothing and the permanent
/// stays where it is, in one zone. A sacrificed permanent goes to its owner's
/// graveyard (CR 400.3), whoever controlled it.
/// </summary>
public sealed class SacrificeThisFollowsControlTests
{
    private readonly Player _alice = new("Alice", 20);
    private readonly Player _bob = new("Bob", 20);
    private readonly EventBus _bus = new();

    private static void OnBattlefield(Permanent card, Player controller)
    {
        card.ChangeController(controller);
        controller.Zones.Battlefield.AddCard(card);
        card.SetZone(ZoneType.Battlefield);
    }

    private int ZonesHolding(ICard card) =>
        new[] { _alice, _bob }
            .SelectMany(p => new[] { p.Zones.Battlefield, p.Zones.Graveyard, p.Zones.Exile, p.Zones.Hand, p.Zones.Library })
            .Count(z => z.ContainsCard(card));

    private static TriggeredAbility UpkeepTrigger(Permanent card) =>
        card.Abilities.OfType<TriggeredAbility>().Single();

    [Fact]
    public void Stasis_ControlChangesBeforeItResolves_ItsUnpaidSacrificeDoesNothing()
    {
        var stasis = StasisFactory.Create(_alice, triggers: null, eventBus: _bus);
        OnBattlefield(stasis, _alice);
        var trigger = UpkeepTrigger(stasis);
        trigger.NoteSourceWhenTriggered(waitsForTheStack: true);

        // Bob takes Stasis (and its place among his permanents) while Alice's
        // trigger waits on the stack; Alice cannot pay {U}.
        stasis.ChangeController(_bob);
        _alice.Zones.Battlefield.RemoveCard(stasis);
        _bob.Zones.Battlefield.AddCard(stasis);
        trigger.Resolve();

        stasis.Zone.Should().Be(ZoneType.Battlefield, "Alice cannot sacrifice a permanent she no longer controls (CR 701.21a)");
        _bob.Zones.Battlefield.ContainsCard(stasis).Should().BeTrue();
        ZonesHolding(stasis).Should().Be(1);
    }

    [Fact]
    public void Stasis_ControlChangesBeforeItResolves_StillInOneZone_WhenItsListDidNotMove()
    {
        var stasis = StasisFactory.Create(_alice, triggers: null, eventBus: _bus);
        OnBattlefield(stasis, _alice);
        var trigger = UpkeepTrigger(stasis);
        trigger.NoteSourceWhenTriggered(waitsForTheStack: true);

        stasis.ChangeController(_bob);
        trigger.Resolve();

        stasis.Zone.Should().Be(ZoneType.Battlefield);
        ZonesHolding(stasis).Should().Be(1);
    }

    [Fact]
    public void StolenConversion_UnpaidByTheThief_GoesToItsOwnersGraveyard()
    {
        var conversion = ConversionFactory.Create(_alice);
        OnBattlefield(conversion, _bob);
        var trigger = UpkeepTrigger(conversion);
        trigger.NoteSourceWhenTriggered(waitsForTheStack: true);

        trigger.Resolve();

        conversion.Zone.Should().Be(ZoneType.Graveyard, "Bob controls it and cannot pay {W}{W}");
        _alice.Zones.Graveyard.ContainsCard(conversion).Should().BeTrue("a card goes to its owner's graveyard (CR 400.3)");
        _bob.Zones.Graveyard.ContainsCard(conversion).Should().BeFalse();
        ZonesHolding(conversion).Should().Be(1);
    }

    [Fact]
    public void Conversion_ControlChangesBeforeItResolves_ItsUnpaidSacrificeDoesNothing()
    {
        var conversion = ConversionFactory.Create(_alice);
        OnBattlefield(conversion, _alice);
        var trigger = UpkeepTrigger(conversion);
        trigger.NoteSourceWhenTriggered(waitsForTheStack: true);

        conversion.ChangeController(_bob);
        _alice.Zones.Battlefield.RemoveCard(conversion);
        _bob.Zones.Battlefield.AddCard(conversion);
        trigger.Resolve();

        conversion.Zone.Should().Be(ZoneType.Battlefield);
        _bob.Zones.Battlefield.ContainsCard(conversion).Should().BeTrue();
        ZonesHolding(conversion).Should().Be(1);
    }

    [Fact]
    public void Stasis_Unstolen_Unpaid_IsSacrificedToItsOwnersGraveyard()
    {
        var stasis = StasisFactory.Create(_alice, triggers: null, eventBus: _bus);
        OnBattlefield(stasis, _alice);
        var trigger = UpkeepTrigger(stasis);
        trigger.NoteSourceWhenTriggered(waitsForTheStack: true);

        trigger.Resolve();

        stasis.Zone.Should().Be(ZoneType.Graveyard);
        _alice.Zones.Graveyard.ContainsCard(stasis).Should().BeTrue();
        ZonesHolding(stasis).Should().Be(1);
    }
}
