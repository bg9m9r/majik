using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.CardData.Factories;

/// <summary>
/// Unit tests for <see cref="FestivalOfEmbersFactory"/>.
///
/// Card: Festival of Embers — Enchantment {4}{R} (Modern Horizons 3).
/// Oracle text (verified against Scryfall):
///   "During your turn, you may cast instant and sorcery spells from your
///    graveyard by paying 1 life in addition to their other costs.
///    If a card or token would be put into your graveyard from anywhere,
///    exile it instead.
///    {1}{R}: Sacrifice this enchantment."
///
/// Covers the card's UNIQUE behaviour:
///   - Identity (name, type, mana cost, color).
///   - The graveyard-cast permission: instants and sorceries, your turn,
///     while on the battlefield, printed mana cost + 1 life.
///   - Graveyard→exile replacement: controller-scoped, battlefield-gated,
///     NOT EOT-expirable.
///   - "{1}{R}: Sacrifice this enchantment" activated ability.
/// </summary>
[Trait("Color", "R")]
public class FestivalOfEmbersFactoryTests
{
    private readonly Player _alice = new("Alice", 20);
    private readonly Player _bob = new("Bob", 20);

    // -----------------------------------------------------------------------
    // Identity
    // -----------------------------------------------------------------------

    [Fact]
    public void FestivalOfEmbers_Identity()
    {
        var c = FestivalOfEmbersFactory.Create(_alice);

        c.Name.Should().Be("Festival of Embers");
        c.ManaCost.Should().Be("{4}{R}");
        c.HasType(CardType.Enchantment).Should().BeTrue();
        c.Owner.Should().BeSameAs(_alice);
        c.Controller.Should().BeSameAs(_alice);
    }

    // -----------------------------------------------------------------------
    // The graveyard-cast permission
    // -----------------------------------------------------------------------

    [Fact]
    public void Permission_CoversInstantsAndSorceries_ForTheirCostAndOneLife()
    {
        using var game = new TestGame();
        game.Place(game.Alice, "Festival of Embers");
        game.Place(game.Alice, "Lightning Bolt", ZoneType.Graveyard);
        game.Place(game.Alice, "Mind Rot", ZoneType.Graveyard);
        game.Place(game.Alice, "Grizzly Bears", ZoneType.Graveyard);

        var casts = Permitted(game, game.Alice);

        casts.Select(c => c.Card.Name).Should().BeEquivalentTo("Lightning Bolt", "Mind Rot");
        var bolt = (GraveyardCastAlternativeCost)casts.Single(c => c.Card.Name == "Lightning Bolt").Cost!;
        bolt.AlternativeManaCost.TotalValue.Should().Be(1, "\"in addition to their other costs\"");
        bolt.LifeCost.Should().Be(1);
    }

    [Fact]
    public void Permission_IsOnlyDuringTheControllersTurn_AndOnlyWhileOnTheBattlefield()
    {
        using var game = new TestGame();
        var festival = game.Place(game.Alice, "Festival of Embers");
        game.Place(game.Alice, "Lightning Bolt", ZoneType.Graveyard);

        Permitted(game, game.Bob).Should().BeEmpty("\"During your turn\"");

        game.Services.Zones.MoveCardTo(festival, ZoneType.Exile);

        Permitted(game, game.Alice).Should().BeEmpty();
    }

    private static IReadOnlyList<PermittedCast> Permitted(TestGame game, Player activePlayer) =>
        PlayPermissions.Casts(game.Alice, game.Players, activePlayer, turnNumber: 1).ToList();

    // -----------------------------------------------------------------------
    // Graveyard → exile replacement
    // -----------------------------------------------------------------------

    [Fact]
    public void Replacement_RewritesControllersGraveyardMove_ToExile()
    {
        var bus = new ReplacementBus();
        var c = FestivalOfEmbersFactory.Create(_alice, replacements: bus, eventBus: null);
        PlaceOnBattlefield(c, _alice);

        // "a card or token … from anywhere" — covers any source zone.
        var spell = new Instant("Bolt", "{R}") { Owner = _alice };
        var intent = new ZoneMoveIntent(spell, ZoneType.Stack, ZoneType.Graveyard, _alice);
        bus.Apply(intent)!.ToZone.Should().Be(ZoneType.Exile);

        var creature = new Creature("Goyf", "{1}{G}", 4, 5) { Owner = _alice };
        var dying = new ZoneMoveIntent(creature, ZoneType.Battlefield, ZoneType.Graveyard, _alice);
        bus.Apply(dying)!.ToZone.Should().Be(ZoneType.Exile,
            "\"a card or token would be put into your graveyard from anywhere\" — a dying creature too");
    }

    [Fact]
    public void Replacement_DoesNotRewrite_OpponentsGraveyardMove()
    {
        var bus = new ReplacementBus();
        var c = FestivalOfEmbersFactory.Create(_alice, replacements: bus, eventBus: null);
        PlaceOnBattlefield(c, _alice);

        var bobsCard = new Instant("Bob's Bolt", "{R}") { Owner = _bob };
        var intent = new ZoneMoveIntent(bobsCard, ZoneType.Stack, ZoneType.Graveyard, _bob);
        bus.Apply(intent)!.ToZone.Should().Be(ZoneType.Graveyard,
            "Festival is scoped to \"your graveyard\" — opponent moves are unaffected");
    }

    [Fact]
    public void Replacement_IsInert_WhileNotOnBattlefield()
    {
        var bus = new ReplacementBus();
        var c = FestivalOfEmbersFactory.Create(_alice, replacements: bus, eventBus: null);
        // Not placed on the battlefield.

        var spell = new Instant("Bolt", "{R}") { Owner = _alice };
        var intent = new ZoneMoveIntent(spell, ZoneType.Stack, ZoneType.Graveyard, _alice);
        bus.Apply(intent)!.ToZone.Should().Be(ZoneType.Graveyard,
            "the replacement is gated on Festival being on the battlefield (CR 614.6)");
    }

    [Fact]
    public void Replacement_IsNotEndOfTurnExpirable()
    {
        var bus = new ReplacementBus();
        var c = FestivalOfEmbersFactory.Create(_alice, replacements: bus, eventBus: null);
        PlaceOnBattlefield(c, _alice);

        bus.ExpireEndOfTurn();

        var spell = new Instant("Bolt", "{R}") { Owner = _alice };
        var intent = new ZoneMoveIntent(spell, ZoneType.Stack, ZoneType.Graveyard, _alice);
        bus.Apply(intent)!.ToZone.Should().Be(ZoneType.Exile,
            "Festival is a persistent enchantment — its replacement survives the EOT sweep");
    }

    [Fact]
    public void SingleArgPath_DoesNotRegisterReplacement()
    {
        var c = FestivalOfEmbersFactory.Create(_alice);
        PlaceOnBattlefield(c, _alice);

        var emptyBus = new ReplacementBus();
        var spell = new Instant("Bolt", "{R}") { Owner = _alice };
        var intent = new ZoneMoveIntent(spell, ZoneType.Stack, ZoneType.Graveyard, _alice);
        emptyBus.Apply(intent)!.ToZone.Should().Be(ZoneType.Graveyard,
            "no replacement is registered on the single-arg path");
    }

    // -----------------------------------------------------------------------
    // {1}{R}: Sacrifice this enchantment
    // -----------------------------------------------------------------------

    [Fact]
    public void SacrificeAbility_HasManaCost_AndSacrificesSelf()
    {
        var c = FestivalOfEmbersFactory.Create(_alice);
        PlaceOnBattlefield(c, _alice);

        var sac = c.Abilities.OfType<ActivatedAbility>().Single();
        sac.Costs.OfType<ManaCostCost>().Single()
            .Cost.TotalValue.Should().Be(2, "the sac ability costs {1}{R} — mana value 2");

        // Resolve the effect — Festival moves itself to the graveyard
        // (no bus → direct zone move, no PermanentSacrificedEvent).
        foreach (var e in sac.Effects) e.Execute();

        c.Zone.Should().Be(ZoneType.Graveyard);
        _alice.Zones.Graveyard.GetCards().Should().Contain(c);
        _alice.Zones.Battlefield.GetCards().Should().NotContain(c);
    }

    // -----------------------------------------------------------------------
    // Helpers
    // -----------------------------------------------------------------------

    private static void PlaceOnBattlefield(Enchantment c, Player owner)
    {
        owner.Zones.Battlefield.AddCard(c);
        c.SetZone(ZoneType.Battlefield);
    }

    private Instant GraveInstant(string name, string cost, Player owner)
    {
        var i = new Instant(name, cost) { Owner = owner };
        i.SetZone(ZoneType.Graveyard);
        owner.Zones.Graveyard.AddCard(i);
        return i;
    }

    private Sorcery GraveSorcery(string name, string cost, Player owner)
    {
        var s = new Sorcery(name, cost) { Owner = owner };
        s.SetZone(ZoneType.Graveyard);
        owner.Zones.Graveyard.AddCard(s);
        return s;
    }
}
