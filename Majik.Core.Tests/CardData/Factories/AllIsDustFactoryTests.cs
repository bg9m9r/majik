using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.CardData.Factories;

/// <summary>
/// Unit tests for All Is Dust: the card's shape, and the spell definition a game
/// casts resolved outside one. Real games: <c>Fix4368AllIsDustInAGameTests</c>
/// and <c>EldraziTronSideboardSpellsInAGameTests</c>.
/// </summary>
[Trait("Color", "C")]
public class AllIsDustFactoryTests
{
    private readonly Player _alice = new("Alice", 20);
    private readonly Player _bob = new("Bob", 20);

    // -----------------------------------------------------------------------
    // Identity / dispatch
    // -----------------------------------------------------------------------

    [Fact]
    public void AllIsDust_IsSorceryEldrazi_At7()
    {
        var card = AllIsDustFactory.Create(_alice);

        card.Name.Should().Be("All Is Dust");
        card.ManaCost.Should().Be("{7}");
        card.HasType(CardType.Sorcery).Should().BeTrue();
        // The Kindred (formerly "Tribal") card type was removed by the 2024
        // type-line errata; the seed type line is "Sorcery — Eldrazi" with
        // no Kindred/Tribal type, and the engine no longer stamps it.
        card.HasType(CardType.Tribal).Should().BeFalse(
            "CR 205.3 — Kindred/Tribal was removed; All Is Dust is a plain " +
            "Sorcery with the Eldrazi subtype on the spell.");
        card.HasSubtype(CardSubtype.Eldrazi).Should().BeTrue();
        card.Owner.Should().BeSameAs(_alice);
        card.Controller.Should().BeSameAs(_alice);
    }

    [Fact]
    public void AllIsDust_IsColourless()
    {
        var card = AllIsDustFactory.Create(_alice);
        // CR 105 — no coloured pips in the printed cost {7}.
        CardColors.GetColors(card).Should().BeEmpty();
    }
    // -----------------------------------------------------------------------
    // Sweep semantics
    // -----------------------------------------------------------------------

    [Fact]
    public void Resolve_SacrificesColouredCreatures_ColourlessEldraziSurvive()
    {
        // Alice: coloured bear (green) + colourless Eldrazi titan analogue.
        var bear = SeedCreature(_alice, "Grizzly Bears", "{1}{G}");
        var titan = SeedCreature(_alice, "Endless One", "{X}");

        // Bob: coloured spirit (blue).
        var spirit = SeedCreature(_bob, "Mausoleum Wanderer", "{U}");

        var effects = Effects(_alice, _bob);
        foreach (var e in effects) e.Execute();

        bear.Zone.Should().Be(ZoneType.Graveyard,
            "coloured creature (green) is sacrificed.");
        _alice.Zones.Graveyard.GetCards().Should().Contain(bear);

        titan.Zone.Should().Be(ZoneType.Battlefield,
            "colourless Eldrazi-shaped creature survives — this is the " +
            "whole reason the deck plays All Is Dust.");
        _alice.Zones.Battlefield.GetCards().Should().Contain(titan);

        spirit.Zone.Should().Be(ZoneType.Graveyard,
            "Bob's coloured creature is sacrificed too — 'each player'.");
        _bob.Zones.Graveyard.GetCards().Should().Contain(spirit);
    }

    [Fact]
    public void Resolve_SacrificesColouredNonCreaturePermanents()
    {
        // Coloured enchantment (white) + coloured planeswalker analogue
        // (black) + colourless artifact (no pips).
        var enchant = SeedEnchantment(_alice, "Honor of the Pure", "{W}");
        var blackEnchant = SeedEnchantment(_alice, "Bitterblossom", "{1}{B}");
        var colourlessArtifact = SeedArtifact(_alice, "Sol Ring", "{1}");

        var effects = Effects(_alice);
        foreach (var e in effects) e.Execute();

        enchant.Zone.Should().Be(ZoneType.Graveyard,
            "coloured enchantment is sacrificed alongside creatures " +
            "(printed text says 'all coloured permanents').");
        blackEnchant.Zone.Should().Be(ZoneType.Graveyard);
        colourlessArtifact.Zone.Should().Be(ZoneType.Battlefield,
            "colourless artifact survives — no coloured pips in cost.");
    }

    [Fact]
    public void Resolve_IndestructibleColouredPermanent_StillSacrificed()
    {
        // CR 702.12b — indestructible only saves from DESTROY effects.
        // Sacrifice (CR 701.16) bypasses indestructible.
        var avacyn = new Creature("Avacyn, Angel of Hope", "{5}{W}{W}{W}", 8, 8);
        avacyn.SetOwner(_alice);
        avacyn.SetController(_alice);
        avacyn.SetZone(ZoneType.Battlefield);
        _alice.Zones.Battlefield.AddCard(avacyn);
        avacyn.AddAbility(new KeywordAbility("Indestructible", avacyn, _alice));

        var effects = Effects(_alice);
        foreach (var e in effects) e.Execute();

        avacyn.Zone.Should().Be(ZoneType.Graveyard,
            "indestructible coloured permanents are still sacrificed by " +
            "All Is Dust — sacrifice isn't a destroy effect.");
    }

    [Fact]
    public void Resolve_LandsSurvive_UnlessColoured()
    {
        // Plains has no mana cost (printed cost is empty) so it counts
        // as colourless and survives. v1 does not promote a basic land's
        // type-derived colour into the colour set (CR 305.6 talks about
        // mana-producing colour, but CR 105 keys colour off pips in the
        // printed cost, and basics have no printed cost).
        var plains = new Land("Plains");
        plains.SetOwner(_alice);
        plains.SetController(_alice);
        plains.SetZone(ZoneType.Battlefield);
        _alice.Zones.Battlefield.AddCard(plains);

        var effects = Effects(_alice);
        foreach (var e in effects) e.Execute();

        plains.Zone.Should().Be(ZoneType.Battlefield,
            "Plains has no printed mana cost → colourless under CR 105 → " +
            "survives All Is Dust.");
    }

    [Fact]
    public void Resolve_EmptyBattlefields_IsCleanNoOp()
    {
        var effects = Effects(_alice, _bob);
        var act = () => { foreach (var e in effects) e.Execute(); };

        act.Should().NotThrow();
        _alice.Zones.Battlefield.GetCards().Should().BeEmpty();
        _bob.Zones.Battlefield.GetCards().Should().BeEmpty();
        _alice.Zones.Graveyard.GetCards().Should().BeEmpty();
        _bob.Zones.Graveyard.GetCards().Should().BeEmpty();
    }

    // -----------------------------------------------------------------------
    // Helpers
    // -----------------------------------------------------------------------

    /// <summary>The effects of the spell a game casts, resolved outside one.</summary>
    private static IReadOnlyList<IEffect> Effects(Player caster, params Player[] others)
    {
        var definition = AllIsDustFactory.Definition(new SpellBindContext(
            new CardEntity { Name = AllIsDustFactory.CardName }, caster, o => o, null, null));
        return definition.EffectFactory(new ChosenSpellParams(
            ModeIndex: null, X: null, Targets: Array.Empty<IReadOnlyList<object>>(),
            Mana: new ManaPayment(Array.Empty<ICard>()), AllPlayers: new[] { caster }.Concat(others).ToList()));
    }

    private static Creature SeedCreature(Player owner, string name, string cost)
    {
        var c = new Creature(name, cost, power: 2, toughness: 2);
        c.SetOwner(owner);
        c.SetController(owner);
        owner.Zones.Battlefield.AddCard(c);
        c.SetZone(ZoneType.Battlefield);
        return c;
    }

    private static Enchantment SeedEnchantment(Player owner, string name, string cost)
    {
        var e = new Enchantment(name, cost);
        e.SetOwner(owner);
        e.SetController(owner);
        owner.Zones.Battlefield.AddCard(e);
        e.SetZone(ZoneType.Battlefield);
        return e;
    }

    private static Artifact SeedArtifact(Player owner, string name, string cost)
    {
        var a = new Artifact(name, cost);
        a.SetOwner(owner);
        a.SetController(owner);
        owner.Zones.Battlefield.AddCard(a);
        a.SetZone(ZoneType.Battlefield);
        return a;
    }
}
