using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Layers;
using Majik.Core.Layers.Legacy;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.LayerMatrix;

/// <summary>
/// #4584 — <see cref="LayerEngine.Compute"/> on the boards of real games, through
/// the legacy adapter (<see cref="LegacyBoard"/>): every card of every zone is on
/// the board, every legacy effect takes part in its declared layer, and the view
/// answers what the game answers today. Nothing reads the view yet (structural
/// step 6.10); these are the first boards of the shadow mode of step 6.5.
/// </summary>
[Trait("Category", "LayerMatrix")]
[LayerShadowed]
public sealed class LayerEngineInAGameTests
{
    private static LegacyCapture Capture(LiveTable t) => LegacyBoard.Capture(t.Facade.Game);

    private static ActivatedAbility Animation(Permanent land) =>
        land.Abilities.OfType<ActivatedAbility>().First(a => a is not IManaAbility);

    /// <summary>The board holds each card of each zone once, hidden zones included, as the
    /// object it is now (CR 400.1, 400.7), with the values it has before any effect.</summary>
    [Fact]
    public async Task TheBoard_HoldsEveryCardOfEveryZone()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Grizzly Bears", "Mountain"], Graveyard: ["Shock"]),
            new Seat(Battlefield: ["Island"]));
        var bolt = (Card)t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var bears = (Card)t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var island = (Card)t.In(t.Bob, ZoneType.Battlefield, "Island");
        LegacyCapture? capture = null;
        var cards = 0;
        await t.RunAsync(Look.InMain(t, () =>
        {
            capture = Capture(t);
            cards = t.Facade.Game.Players.Sum(p => Enum.GetValues<ZoneType>()
                .Where(z => z is not (ZoneType.None or ZoneType.Sideboard)).Sum(z => p.Zones.GetZone(z).CardsView.Count));
            return null;
        }));

        t.Problems.Should().BeEmpty();
        var board = capture!.Board;
        board.Objects.Length.Should().Be(cards).And.BeGreaterThan(5);
        board.Players.Select(p => p.Ref).Should().Equal(t.Alice.Ref, t.Bob.Ref);
        var inHand = board.Find(bolt.Ref)!;
        inHand.Zone.Should().Be(ZoneType.Hand);
        inHand.Owner.Should().Be(t.Alice.Ref);
        inHand.Printed.Types.Should().BeEquivalentTo([CardType.Instant]);
        inHand.Printed.Colors.Should().BeEquivalentTo([ManaColor.Red]);
        board.Find(bears.Ref)!.Printed.Should().BeEquivalentTo(
            new { Name = "Grizzly Bears", Power = 2, Toughness = 2, Controller = t.Alice.Ref },
            o => o.ExcludingMissingMembers());

        var view = capture.Compute();
        (view[bears.Ref].Power, view[bears.Ref].Toughness).Should().Be((2, 2));
        view[island.Ref].Controller.Should().Be(t.Bob.Ref);
        view[island.Ref].Abilities.Select(a => a.Def).Should().Equal(new AbilityDef.BasicLandMana(CardSubtype.Island));
        LayerShadow.Compare(t.Facade.Game, view).Should().BeEmpty();
    }

    /// <summary>A lord's static ability is an ability of the lord on the board: the engine finds
    /// its effect in the view, in the layers of its parts (CR 613.1f, 613.4c).</summary>
    [Fact]
    public async Task ALordsStaticAbility_IsFoundOnTheLord_AndAppliesInItsLayers()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Lord of Atlantis", "Silvergill Adept"]), new Seat());
        var lord = (Card)t.In(t.Alice, ZoneType.Battlefield, "Lord of Atlantis");
        var adept = (Card)t.In(t.Alice, ZoneType.Battlefield, "Silvergill Adept");
        LegacyCapture? capture = null;
        IReadOnlyList<LayerShadow.Difference>? differences = null;
        await t.RunAsync(Look.InMain(t, () =>
        {
            capture = Capture(t);
            differences = LayerShadow.Compare(t.Facade.Game, capture.Compute());
            return null;
        }));

        t.Problems.Should().BeEmpty();
        var statics = capture!.Board.Find(lord.Ref)!.Printed.Abilities.Select(a => a.Def).OfType<AbilityDef.Static>().ToList();
        statics.Should().NotBeEmpty("the lord's effects are static abilities of the lord, not effects apart from it");
        // #4588 — the lord is data, so the engine is handed its definition, nothing to wrap.
        statics.SelectMany(s => s.Effect.Parts).Select(p => p.GetType())
            .Should().BeEquivalentTo([typeof(LayerPart.Abilities), typeof(LayerPart.PtModify)]);
        capture.OpaqueParts.Should().Be(0);
        capture.Effects.Should().BeEmpty();

        var view = capture.Compute();
        (view[adept.Ref].Power, view[adept.Ref].Toughness).Should().Be((3, 2), "Silvergill Adept is a 2/1 Merfolk");
        view[adept.Ref].HasKeyword("Islandwalk").Should().BeTrue();
        (view[lord.Ref].Power, view[lord.Ref].Toughness).Should().Be((2, 2), "other Merfolk");
        differences.Should().BeEmpty();
    }

    /// <summary>The lord loses all abilities (Merfolk Trickster): its static abilities are gone from
    /// the view in layer 6, so they give nothing in layer 6 or 7c (CR 613.1f, 613.6).</summary>
    [Fact]
    public async Task Rule613_1f_ALordThatLosesAllAbilities_GivesNothing()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Merfolk Trickster"], Battlefield: ["Island", "Island"]),
            new Seat(Battlefield: ["Lord of Atlantis", "Silvergill Adept"]));
        var trickster = t.In(t.Alice, ZoneType.Hand, "Merfolk Trickster");
        var lord = (Card)t.In(t.Bob, ZoneType.Battlefield, "Lord of Atlantis");
        var adept = (Card)t.In(t.Bob, ZoneType.Battlefield, "Silvergill Adept");
        t.PreferTargets.Add(lord.InstanceId);
        CharacteristicsView? view = null;
        IReadOnlyList<LayerShadow.Difference>? differences = null;
        await t.RunAsync(Look.InMain(t,
            () => LiveTable.Cast(trickster),
            () =>
            {
                view = Capture(t).Compute();
                differences = LayerShadow.Compare(t.Facade.Game, view);
                return null;
            }));

        t.Problems.Should().BeEmpty();
        view![lord.Ref].Abilities.Should().BeEmpty();
        (view[adept.Ref].Power, view[adept.Ref].Toughness).Should().Be((2, 1));
        view[adept.Ref].HasKeyword("Islandwalk").Should().BeFalse();
        differences.Should().BeEmpty();
    }

    /// <summary>Tarmogoyf's characteristic-defining ability is an ability of the object in every
    /// zone (CR 604.3), applied in layer 7a (CR 613.4a).</summary>
    [Fact]
    public async Task Rule604_3_Tarmogoyf_HasItsNumbersOnTheBattlefieldAndInTheGraveyard()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Tarmogoyf"], Graveyard: ["Lightning Bolt", "Mountain", "Tarmogoyf"]), new Seat());
        var onBattlefield = (Card)t.In(t.Alice, ZoneType.Battlefield, "Tarmogoyf");
        var inGraveyard = (Card)t.In(t.Alice, ZoneType.Graveyard, "Tarmogoyf");
        CharacteristicsView? view = null;
        IReadOnlyList<LayerShadow.Difference>? differences = null;
        await t.RunAsync(Look.InMain(t, () =>
        {
            view = Capture(t).Compute();
            differences = LayerShadow.Compare(t.Facade.Game, view);
            return null;
        }));

        t.Problems.Should().BeEmpty();
        (view![onBattlefield.Ref].Power, view[onBattlefield.Ref].Toughness).Should().Be((3, 4), "instant, land and creature cards in the graveyard");
        (view[inGraveyard.Ref].Power, view[inGraveyard.Ref].Toughness).Should().Be((3, 4), "it defines them in every zone");
        differences.Should().BeEmpty();
    }

    /// <summary>An animated Mutavault is a creature with every creature type from layer 4, a 2/2
    /// from layer 7b, and a Merfolk for the lord in layers 6 and 7c (CR 613.1d, 613.4b, 613.4c).</summary>
    [Fact]
    public async Task Rule613_4_AnAnimatedLand_IsACreatureWithNumbers_AndTheLordSeesIt()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Mutavault", "Lord of Atlantis", "Wastes"]), new Seat());
        var vault = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Mutavault");
        CharacteristicsView? before = null, during = null;
        IReadOnlyList<LayerShadow.Difference>? differences = null, stale = null;
        await t.RunAsync(Look.InMain(t,
            () => { before = Capture(t).Compute(); return new ActivateAbilityCommand(vault.InstanceId, Animation(vault).Id); },
            () =>
            {
                during = Capture(t).Compute();
                differences = LayerShadow.Compare(t.Facade.Game, during);
                stale = LayerShadow.Compare(t.Facade.Game, before!);
                return null;
            }));

        t.Problems.Should().BeEmpty();
        before![vault.Ref].Types.Should().BeEquivalentTo([CardType.Land]);
        (before[vault.Ref].Power, before[vault.Ref].Toughness).Should().Be(((int?)null, (int?)null), "a land has no power or toughness (CR 208.3)");
        during![vault.Ref].Types.Should().BeEquivalentTo([CardType.Land, CardType.Creature]);
        (during[vault.Ref].Power, during[vault.Ref].Toughness).Should().Be((3, 3));
        during[vault.Ref].HasKeyword("Islandwalk").Should().BeTrue();
        differences.Should().BeEmpty();
        // The comparison is not empty by construction: the view of the board before the
        // animation differs from what the game answers after it.
        stale!.Select(d => (d.Object, d.Characteristic)).Should().BeEquivalentTo(
        [
            ("Mutavault", "types"), ("Mutavault", "subtypes"), ("Mutavault", "keywords"), ("Mutavault", "power and toughness"),
        ]);
    }

    /// <summary>A control-changing effect is a layer 2 part on the object it names (CR 613.1b).</summary>
    [Fact]
    public async Task Rule613_1b_AStolenCreature_HasItsNewController()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Welcome to the Fold"], Battlefield: ["Island", "Island", "Island", "Island"]),
            new Seat(Battlefield: ["Silvergill Adept"]));
        var fold = t.In(t.Alice, ZoneType.Hand, "Welcome to the Fold");
        var adept = (Card)t.In(t.Bob, ZoneType.Battlefield, "Silvergill Adept");
        t.PreferTargets.Add(adept.InstanceId);
        CharacteristicsView? before = null, after = null;
        IReadOnlyList<LayerShadow.Difference>? differences = null;
        await t.RunAsync(Look.InMain(t,
            () => { before = Capture(t).Compute(); return LiveTable.Cast(fold); },
            () =>
            {
                after = Capture(t).Compute();
                differences = LayerShadow.Compare(t.Facade.Game, after);
                return null;
            }));

        t.Problems.Should().BeEmpty();
        before![adept.Ref].Controller.Should().Be(t.Bob.Ref);
        after!.TryGet(adept.Ref, out var stolen).Should().BeTrue("a change of control is no change of zone (CR 400.7)");
        stolen!.Controller.Should().Be(t.Alice.Ref);
        differences.Should().BeEmpty();
    }

    // ---- #4586: dependency (CR 613.8), the cells of matrix row 1 in the view ----

    /// <summary>Urborg first, then Blood Moon. Urborg's effect depends on Blood Moon's: applying
    /// Blood Moon removes Urborg's ability (CR 305.7, 613.8a). So in the view Blood Moon applies
    /// first though it is newer, Urborg is a Mountain with no ability of its own, and no land is
    /// a Swamp. The game still answers from the legacy system, which has no dependency (#4479;
    /// <c>Cr613TypeLayerInAGameTests</c> holds that expected failure until the reads switch).</summary>
    [Fact]
    public async Task Rule613_8a_BloodMoonCastAfterUrborg_InTheView_UrborgIsAMountain_AndNoLandIsASwamp()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Blood Moon", "Urborg, Tomb of Yawgmoth"], Battlefield: ["Plains", "Mountain", "Mountain", "Mountain"]),
            new Seat());
        var moon = t.In(t.Alice, ZoneType.Hand, "Blood Moon");
        var urborg = (Card)t.In(t.Alice, ZoneType.Hand, "Urborg, Tomb of Yawgmoth");
        var plains = (Card)t.In(t.Alice, ZoneType.Battlefield, "Plains");
        CharacteristicsView? before = null, view = null;
        LayerEngine.Work work = default;
        await t.RunAsync(Look.InMain(t,
            () => new PlayLandCommand(urborg.InstanceId),
            () => { before = Capture(t).Compute(); return LiveTable.Cast(moon); },
            () =>
            {
                var capture = Capture(t);
                view = LayerEngine.Compute(capture.Board, capture.Effects, out work);
                return null;
            }));

        t.Problems.Should().BeEmpty();
        moon.Zone.Should().Be(ZoneType.Battlefield);
        before![urborg.Ref].Subtypes.Should().BeEquivalentTo([CardSubtype.Swamp], "Urborg works before Blood Moon arrives");
        before[plains.Ref].Subtypes.Should().BeEquivalentTo([CardSubtype.Plains, CardSubtype.Swamp]);
        view![urborg.Ref].Subtypes.Should().BeEquivalentTo([CardSubtype.Mountain], "Blood Moon sets Urborg's land type (CR 305.7)");
        view[urborg.Ref].Abilities.Select(a => a.Def).Should().Equal(new AbilityDef.BasicLandMana(CardSubtype.Mountain));
        view[plains.Ref].Subtypes.Should().BeEquivalentTo([CardSubtype.Plains], "Urborg lost its ability before it applied (CR 613.8a)");
        work.Dependencies.Should().Be(1, "Urborg's effect on Blood Moon's, found by trying it");
    }

    /// <summary>Blood Moon first, then Urborg: the same answer whichever came first (CR 613.8a).</summary>
    [Fact]
    public async Task Rule613_8a_UrborgPlayedAfterBloodMoon_InTheView_UrborgIsAMountain_AndNoLandIsASwamp()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Blood Moon", "Urborg, Tomb of Yawgmoth"], Battlefield: ["Plains", "Mountain", "Mountain", "Mountain"]),
            new Seat());
        var moon = t.In(t.Alice, ZoneType.Hand, "Blood Moon");
        var urborg = (Card)t.In(t.Alice, ZoneType.Hand, "Urborg, Tomb of Yawgmoth");
        var plains = (Card)t.In(t.Alice, ZoneType.Battlefield, "Plains");
        CharacteristicsView? view = null;
        await t.RunAsync(Look.InMain(t,
            () => LiveTable.Cast(moon),
            () => new PlayLandCommand(urborg.InstanceId),
            () => { view = Capture(t).Compute(); return null; }));

        t.Problems.Should().BeEmpty();
        urborg.Zone.Should().Be(ZoneType.Battlefield);
        view![urborg.Ref].Subtypes.Should().BeEquivalentTo([CardSubtype.Mountain]);
        view[urborg.Ref].Abilities.Select(a => a.Def).Should().Equal(new AbilityDef.BasicLandMana(CardSubtype.Mountain));
        view[plains.Ref].Subtypes.Should().BeEquivalentTo([CardSubtype.Plains], "Urborg has no ability under Blood Moon, whatever the order");
    }
}
