using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Layers;

/// <summary>
/// #4589 — what the layer 4 and 5 effects get right once they are data: each of
/// these was wrong while the effect was a class with a test of its own.
/// </summary>
[Trait("Category", "LayerEngine")]
public sealed class TypeAndColorEffectsInAGameTests : IDisposable
{
    private readonly TestGame _game = new();

    public void Dispose() => _game.Dispose();

    /// <summary>CR 305.7, 205.1b — "each land" is each land, Dryad Arbor, a land creature, among them.</summary>
    [Fact]
    public void Rule205_1b_UrborgMakesDryadArborASwamp()
    {
        var arbor = (Permanent)_game.Place(_game.Alice, "Dryad Arbor");

        _game.Enter(_game.Alice, "Urborg, Tomb of Yawgmoth");

        CurrentTypes.HasSubtype(arbor, CardSubtype.Swamp).Should().BeTrue();
        CurrentTypes.HasSubtype(arbor, CardSubtype.Forest).Should().BeTrue("in addition to its other types");
    }

    /// <summary>CR 305.7 — a nonbasic land creature is a Mountain under Blood Moon and keeps its creature type.</summary>
    [Fact]
    public void Rule305_7_BloodMoonMakesDryadArborAMountain()
    {
        var arbor = (Permanent)_game.Place(_game.Alice, "Dryad Arbor");

        _game.Enter(_game.Bob, "Blood Moon");

        CurrentTypes.HasSubtype(arbor, CardSubtype.Mountain).Should().BeTrue();
        CurrentTypes.HasSubtype(arbor, CardSubtype.Forest).Should().BeFalse();
        CurrentTypes.HasSubtype(arbor, CardSubtype.Dryad).Should().BeTrue("a creature type is not a land type");
        var mana = EffectiveManaAbilities.For(arbor, _game.Services.Effects).Should().ContainSingle().Subject;
        mana.ManaGenerated.Red.Should().Be(1, "CR 305.6: it taps for the Mountain's mana");
        mana.ManaGenerated.Green.Should().Be(0);
    }

    /// <summary>CR 105.3, 613.1e — "each nonland permanent": a land creature is a land.</summary>
    [Fact]
    public void Rule613_1e_LeylineOfTheGuildpactLeavesALandCreaturesColour()
    {
        var arbor = (Permanent)_game.Place(_game.Alice, "Dryad Arbor");

        // Refused in a deck until it is wired (#3654): built with the game's services here.
        _game.Enter(_game.Alice, LeylineOfTheGuildpactFactory.Create(
            _game.Alice, _game.Services.Effects, _game.Services.EventBus));

        arbor.GetEffectiveColors().Should().BeEquivalentTo([ManaColor.Green]);
    }

    /// <summary>CR 514.2 — Koth's Mountain is red until end of turn, like the rest of the animation.</summary>
    [Fact]
    public async Task Rule514_2_KothsMountainStopsBeingRedAtCleanup()
    {
        _game.SetTurn(_game.Alice);
        var koth = (Permanent)_game.Place(_game.Alice, "Koth of the Hammer");
        var mountain = (Permanent)_game.Place(_game.Alice, "Mountain");
        var plusOne = koth.Abilities.OfType<LoyaltyAbility>().Single(a => a.LoyaltyChange == 1);

        _game.Script(_game.Alice).QueueTargets([mountain]);
        (await _game.ActAsync(_game.Alice, new PriorityAction.ActivateLoyaltyAbility(plusOne, [])))
            .Should().BeTrue();
        await _game.ResolveAsync();
        mountain.GetEffectiveColors().Should().BeEquivalentTo([ManaColor.Red]);

        _game.Services.Effects.ExpireEndOfTurn();

        CurrentTypes.HasType(mountain, CardType.Creature).Should().BeFalse();
        mountain.GetEffectiveColors().Should().BeEmpty();
    }

    /// <summary>CR 400.7 — the card that returned as an enchantment is a creature
    /// again when it is a new object.</summary>
    [Fact]
    public async Task Rule400_7_AnEnduringCardIsACreatureAgainAfterItLeaves()
    {
        var tenacity = EnterEnduringTenacity();

        _game.Services.Zones.MoveCard(tenacity, ZoneType.Battlefield, ZoneType.Graveyard);
        await _game.ResolveAsync();
        tenacity.Zone.Should().Be(ZoneType.Battlefield, "it returns");
        CurrentTypes.HasType(tenacity, CardType.Creature).Should().BeFalse("it's an enchantment");

        _game.Services.Zones.MoveCard(tenacity, ZoneType.Battlefield, ZoneType.Hand);
        _game.Services.Zones.MoveCard(tenacity, ZoneType.Hand, ZoneType.Battlefield);

        CurrentTypes.HasType(tenacity, CardType.Creature).Should().BeTrue("a new object (CR 400.7)");
    }

    /// <summary>CR 603.4 — "if it was a creature": dying as an enchantment, it stays dead.</summary>
    [Fact]
    public async Task Rule603_4_AnEnduringCardThatDiesAsAnEnchantmentStaysDead()
    {
        var tenacity = EnterEnduringTenacity();
        _game.Services.Zones.MoveCard(tenacity, ZoneType.Battlefield, ZoneType.Graveyard);
        await _game.ResolveAsync();

        _game.Services.Zones.MoveCard(tenacity, ZoneType.Battlefield, ZoneType.Graveyard);
        await _game.ResolveAsync();

        tenacity.Zone.Should().Be(ZoneType.Graveyard);
    }

    private Creature EnterEnduringTenacity() =>
        _game.Enter(_game.Alice, EnduringTenacityFactory.Create(
            _game.Alice, _game.Services.Triggers, _game.Services.Effects, _game.Services.Zones));
}
