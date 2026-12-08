using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Zones;
using Majik.TestSupport;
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
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    /// <summary>Alice's card (built as a deck builds it) on the battlefield
    /// under <paramref name="controller"/>'s control, as a control effect
    /// leaves it: its controller changes (CR 110.2) and it stays in the list
    /// of its owner's permanents, which is where the zone service finds it.</summary>
    private Permanent OnBattlefield(string name, Player controller)
    {
        var card = (Permanent)_game.Place(_alice, name);
        if (!ReferenceEquals(controller, _alice)) card.ChangeController(controller);
        return card;
    }

    /// <summary>A control change (CR 110.2): the permanent is among
    /// <paramref name="to"/>'s permanents.</summary>
    private static void GiveTo(Permanent card, Player to)
    {
        var from = card.Controller!;
        card.ChangeController(to);
        if (from.Zones.Battlefield.ContainsCard(card))
        {
            from.Zones.Battlefield.RemoveCard(card);
            to.Zones.Battlefield.AddCard(card);
        }
    }

    private Task Resolve(TriggeredAbility trigger) =>
        trigger.ResolveAsync(agent: null, game: _game.Context(trigger.Controller)).AsTask();

    private int ZonesHolding(ICard card) =>
        new[] { _alice, _bob }
            .SelectMany(p => new[] { p.Zones.Battlefield, p.Zones.Graveyard, p.Zones.Exile, p.Zones.Hand, p.Zones.Library })
            .Count(z => z.ContainsCard(card));

    private static TriggeredAbility UpkeepTrigger(Permanent card) =>
        card.Abilities.OfType<TriggeredAbility>().Single();

    [Fact]
    public async Task Stasis_ControlChangesBeforeItResolves_ItsUnpaidSacrificeDoesNothing()
    {
        var stasis = OnBattlefield("Stasis", _alice);
        var trigger = UpkeepTrigger(stasis);
        trigger.NoteSourceWhenTriggered(waitsForTheStack: true);

        // Bob takes Stasis (and its place among his permanents) while Alice's
        // trigger waits on the stack; Alice cannot pay {U}.
        GiveTo(stasis, _bob);
        await Resolve(trigger);

        stasis.Zone.Should().Be(ZoneType.Battlefield, "Alice cannot sacrifice a permanent she no longer controls (CR 701.21a)");
        _bob.Zones.Battlefield.ContainsCard(stasis).Should().BeTrue();
        ZonesHolding(stasis).Should().Be(1);
    }

    [Fact]
    public async Task Stasis_ControlChangesBeforeItResolves_StillInOneZone_WhenItsListDidNotMove()
    {
        var stasis = OnBattlefield("Stasis", _alice);
        var trigger = UpkeepTrigger(stasis);
        trigger.NoteSourceWhenTriggered(waitsForTheStack: true);

        stasis.ChangeController(_bob);
        await Resolve(trigger);

        stasis.Zone.Should().Be(ZoneType.Battlefield);
        ZonesHolding(stasis).Should().Be(1);
    }

    [Fact]
    public async Task StolenConversion_UnpaidByTheThief_GoesToItsOwnersGraveyard()
    {
        var conversion = OnBattlefield("Conversion", _bob);
        var trigger = UpkeepTrigger(conversion);
        trigger.NoteSourceWhenTriggered(waitsForTheStack: true);

        await Resolve(trigger);

        conversion.Zone.Should().Be(ZoneType.Graveyard, "Bob controls it and cannot pay {W}{W}");
        _alice.Zones.Graveyard.ContainsCard(conversion).Should().BeTrue("a card goes to its owner's graveyard (CR 400.3)");
        _bob.Zones.Graveyard.ContainsCard(conversion).Should().BeFalse();
        ZonesHolding(conversion).Should().Be(1);
    }

    [Fact]
    public async Task Conversion_ControlChangesBeforeItResolves_ItsUnpaidSacrificeDoesNothing()
    {
        var conversion = OnBattlefield("Conversion", _alice);
        var trigger = UpkeepTrigger(conversion);
        trigger.NoteSourceWhenTriggered(waitsForTheStack: true);

        GiveTo(conversion, _bob);
        await Resolve(trigger);

        conversion.Zone.Should().Be(ZoneType.Battlefield);
        _bob.Zones.Battlefield.ContainsCard(conversion).Should().BeTrue();
        ZonesHolding(conversion).Should().Be(1);
    }

    [Fact]
    public async Task Stasis_Unstolen_Unpaid_IsSacrificedToItsOwnersGraveyard()
    {
        var stasis = OnBattlefield("Stasis", _alice);
        var trigger = UpkeepTrigger(stasis);
        trigger.NoteSourceWhenTriggered(waitsForTheStack: true);

        await Resolve(trigger);

        stasis.Zone.Should().Be(ZoneType.Graveyard);
        _alice.Zones.Graveyard.ContainsCard(stasis).Should().BeTrue();
        ZonesHolding(stasis).Should().Be(1);
    }
}
