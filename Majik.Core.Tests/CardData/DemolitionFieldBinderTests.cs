using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// Unit tests for the Demolition Field both-players search-for-basic rider in
/// <see cref="LandActivatedAbilityBinder"/> (the PROD path for lands — the
/// <c>[CardName]</c> factory is never routed for lands; only the binder chain
/// runs on the live table).
///
/// <para>Oracle text (verified against Scryfall):
///   "{T}: Add {C}.
///    {2}, {T}, Sacrifice this land: Destroy target nonbasic land an opponent
///    controls. That land's controller may search their library for a basic
///    land card, put it onto the battlefield, then shuffle. You may search
///    your library for a basic land card, put it onto the battlefield, then
///    shuffle."</para>
///
/// <para>Before this seam shipped, <see cref="LandActivatedAbilityBinder"/>'s
/// destroy-target-land path bound only the destroy half and dropped the
/// two-player basic-land tutor rider (v1-deferrals
/// <c>demolition-field-search-rider</c>). These tests pin the rider: the
/// destroyed land's controller AND the activator each may tutor a basic
/// (UNtapped — Demolition Field's basics enter untapped, unlike the Panorama
/// cycle's tapped fetch).</para>
/// </summary>
public class DemolitionFieldBinderTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;
    private ContinuousEffectsService _effects => _game.Services.Effects;

    private const string DemolitionFieldOracle =
        "{T}: Add {C}.\n{2}, {T}, Sacrifice this land: Destroy target nonbasic land an opponent controls. " +
        "That land's controller may search their library for a basic land card, put it onto the battlefield, then shuffle. " +
        "You may search your library for a basic land card, put it onto the battlefield, then shuffle.";

    private static CardEntity Entity(string name, string oracle, string typeLine = "Land")
        => new() { Name = name, TypeLine = typeLine, OracleText = oracle };

    private Land Basic(Player owner, string name, CardSubtype subtype)
    {
        var land = new Land(name,
            supertypes: new[] { CardSupertype.Basic },
            subtypes: new[] { subtype });
        land.SetOwner(owner);
        _game.Place(owner, land, ZoneType.Library);
        return land;
    }

    private ActivatedAbility BindAndGetDestroyAbility(Land field)
    {
        var bound = LandActivatedAbilityBinder.Bind(
            field, Entity("Demolition Field", DemolitionFieldOracle), _alice, _effects);
        bound.Should().BeTrue();
        return field.Abilities
            .OfType<ActivatedAbility>()
            .Single(a => a.TargetRequests.Count == 1
                      && a.TargetRequests[0].Description.Contains("land"));
    }

    [Fact]
    public void Bind_DemolitionField_BindsDestroyAbilityWithTarget()
    {
        var field = new Land("Demolition Field") { Owner = _alice, Controller = _alice };

        var ability = BindAndGetDestroyAbility(field);

        ability.TargetRequests.Should().HaveCount(1);
        ability.TargetRequests[0].MinTargets.Should().Be(1);
        ability.TargetRequests[0].MaxTargets.Should().Be(1);
    }

    [Fact]
    public void Resolve_DestroysTarget_AndBothPlayersTutorBasic()
    {
        var alicePlains = Basic(_alice, "Plains", CardSubtype.Plains);
        var bobIsland = Basic(_bob, "Island", CardSubtype.Island);

        var target = new Land("Wasteland");
        target.SetOwner(_bob);
        target.SetController(_bob);
        _game.Place(_bob, target);

        var field = new Land("Demolition Field") { Owner = _alice, Controller = _alice };
        _game.Place(_alice, field);

        var ability = BindAndGetDestroyAbility(field);
        ability.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { target } });
        EachPlayerSearches();
        ability.Resolve();

        // Destroy half.
        target.Zone.Should().Be(ZoneType.Graveyard);

        // Both the destroyed land's controller (Bob) and the activator (Alice)
        // tutored a basic onto the battlefield, UNtapped (CR — Demolition Field
        // does NOT print "tapped").
        alicePlains.Zone.Should().Be(ZoneType.Battlefield);
        _alice.Zones.Battlefield.GetCards().Should().Contain(alicePlains);
        alicePlains.IsTapped.Should().BeFalse();

        bobIsland.Zone.Should().Be(ZoneType.Battlefield);
        _bob.Zones.Battlefield.GetCards().Should().Contain(bobIsland);
        bobIsland.IsTapped.Should().BeFalse();
    }

    [Fact]
    public void Resolve_IllegalTarget_NobodyTutors()
    {
        // Targeting the activator's OWN land is illegal ("an opponent
        // controls"). With its only target illegal the ability does nothing,
        // the activator's own search included (CR 608.2b).
        var alicePlains = Basic(_alice, "Plains", CardSubtype.Plains);
        var bobIsland = Basic(_bob, "Island", CardSubtype.Island);

        var ownLand = new Land("Karakas",
            supertypes: new[] { CardSupertype.Legendary }, subtypes: null);
        ownLand.SetOwner(_alice);
        ownLand.SetController(_alice);
        _game.Place(_alice, ownLand);

        var field = new Land("Demolition Field") { Owner = _alice, Controller = _alice };
        _game.Place(_alice, field);

        var ability = BindAndGetDestroyAbility(field);
        ability.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { ownLand } });
        ability.Resolve();

        ownLand.Zone.Should().Be(ZoneType.Battlefield);
        alicePlains.Zone.Should().Be(ZoneType.Library);
        bobIsland.Zone.Should().Be(ZoneType.Library);
    }

    /// <summary>Both "may search" prompts are answered yes.</summary>
    private void EachPlayerSearches()
    {
        _game.Script(_alice).QueueYesNo(true);
        _game.Script(_bob).QueueYesNo(true);
    }

    [Fact]
    public void Resolve_NoBasicInLibrary_DoesNotThrow()
    {
        var target = new Land("Wasteland");
        target.SetOwner(_bob);
        target.SetController(_bob);
        _game.Place(_bob, target);

        var field = new Land("Demolition Field") { Owner = _alice, Controller = _alice };
        _game.Place(_alice, field);

        var ability = BindAndGetDestroyAbility(field);
        ability.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { target } });
        EachPlayerSearches();

        Action act = () => ability.Resolve();
        act.Should().NotThrow();
        target.Zone.Should().Be(ZoneType.Graveyard);
    }
}
