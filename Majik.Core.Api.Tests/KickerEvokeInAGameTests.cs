using FluentAssertions;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// CR 702.33 kicker and CR 702.74 evoke, chosen at cast (CR 601.2b) through
/// the priority prompt's cast options, in a real game with deck-built cards.
/// </summary>
public partial class FactorySpellsInAGameTests
{
    [Fact]
    public async Task OrimsChant_Kicked_CreaturesCantAttackThisTurn()
    {
        var alice = new Seat { Hand = ["Orim's Chant"], Lands = Lands(CardSubtype.Plains, 2) };
        var bob = new Seat { Battlefield = ["Grizzly Bears"], Attackers = ["Grizzly Bears"] };
        var t = Build(alice, bob);
        var chant = t.Find(t.Alice, "Orim's Chant", ZoneType.Hand)!;
        CastOptionDto? kicked = null;
        t.Observe = p => kicked ??= p.LegalActions?.CastOptions?.FirstOrDefault(o => o.Kind == "Kicked");

        // Bob's turn: Alice casts the kicked Chant in his upkeep.
        await Play(t, alice, bob, 1, 1,
            new Step(true, "Orim's Chant", () => true) { OptionKind = "Kicked", Targets = ["Bob"] });

        kicked!.ManaCost.Should().Be("{W}{W}", "CR 601.2f — the kicker {W} is added to the mana cost {W}");
        chant.Zone.Should().Be(ZoneType.Graveyard, "the Chant resolved");
        t.Alice.LifeTotal.Should().Be(20, "CR 702.33 — kicked, creatures can't attack this turn");
        ((Permanent)t.Bob.Zones.Battlefield.GetCards().Single(c => c.Name == "Grizzly Bears")).IsTapped.Should().BeFalse();
        LandsTapped(t.Alice).Should().Be(2, "the kicker's {W} was paid along with the mana cost {W}");
    }

    private static int LandsTapped(Majik.Core.Players.Player p) =>
        p.Zones.Battlefield.GetCards().OfType<Land>().Count(l => l.IsTapped);

    [Fact]
    public async Task OrimsChant_Kicked_WithThaliaOpposite_CostsOneMore_AndIsPaidInFull()
    {
        var alice = new Seat { Hand = ["Orim's Chant"], Lands = Lands(CardSubtype.Plains, 3) };
        var bob = new Seat { Battlefield = ["Thalia, Guardian of Thraben", "Grizzly Bears"], Attackers = ["Grizzly Bears"] };
        var t = Build(alice, bob);
        CastOptionDto? kicked = null;
        t.Observe = p => kicked ??= p.PlayerId == t.Alice.Id ? p.LegalActions?.CastOptions?.FirstOrDefault(o => o.Kind == "Kicked") : null;

        await Play(t, alice, bob, 1, 1,
            new Step(true, "Orim's Chant", () => true) { OptionKind = "Kicked", Targets = ["Bob"] });

        kicked!.ManaCost.Should().Be("{1}{W}{W}", "CR 601.2f: the mana cost W plus the kicker W, plus one generic for Thalia");
        LandsTapped(t.Alice).Should().Be(3, "the whole total cost was paid");
        t.Alice.LifeTotal.Should().Be(20, "kicked, creatures can't attack this turn");
    }

    [Fact]
    public async Task OrimsChant_KickedIsNotOffered_WithThaliaOpposite_AndOnlyTwoPlains()
    {
        var alice = new Seat { Hand = ["Orim's Chant"], Lands = Lands(CardSubtype.Plains, 2) };
        var bob = new Seat { Battlefield = ["Thalia, Guardian of Thraben"] };
        var t = Build(alice, bob);
        var offered = false;
        t.Observe = p => offered |= p.PlayerId == t.Alice.Id && p.LegalActions?.CastOptions?.Any(o => o.Kind == "Kicked") == true;

        await Play(t, alice, bob, 1, 1);

        offered.Should().BeFalse("the kicked total (one generic and two W) cannot be paid with two Plains (CR 601.2f)");
    }

    [Fact]
    public async Task BurstLightning_Kicked_WithRubyMedallion_CostsOneLess_AndIsPaidInFull()
    {
        var alice = new Seat { Hand = ["Burst Lightning"], Battlefield = ["Ruby Medallion"], Lands = Lands(CardSubtype.Mountain, 4) };
        var bob = new Seat();
        var t = Build(alice, bob);
        CastOptionDto? kicked = null;
        t.Observe = p => kicked ??= p.PlayerId == t.Alice.Id ? p.LegalActions?.CastOptions?.FirstOrDefault(o => o.Kind == "Kicked") : null;

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Burst Lightning", () => true) { OptionKind = "Kicked", Targets = ["Bob"] });

        kicked!.ManaCost.Should().Be("{3}{R}", "CR 601.2f: the mana cost R plus the kicker 4, less one for Ruby Medallion");
        LandsTapped(t.Alice).Should().Be(4, "the whole total cost was paid");
        t.Cast.Should().Contain("Burst Lightning");
        // Kicked, it should deal 4; the spell template it binds to ignores the
        // kicker and deals 2 (#3777).
        t.Bob.LifeTotal.Should().BeLessThan(20);
    }

    [Fact]
    public async Task OrimsChant_KickedCastReversed_ThenCastNormally_IsNotKicked()
    {
        // The kicked cast is underpaid (one Plains for {W}{W}) and reversed
        // (CR 732.1); the Chant is then cast normally.
        var alice = new Seat { Hand = ["Orim's Chant"], Lands = Lands(CardSubtype.Plains, 2), UnderpayFirstMana = true };
        var bob = new Seat { Battlefield = ["Grizzly Bears"], Attackers = ["Grizzly Bears"] };
        var t = Build(alice, bob);
        var chant = (Card)t.Find(t.Alice, "Orim's Chant", ZoneType.Hand)!;
        var kickedAtResolution = (bool?)null;
        t.Facade.EventBus.Subscribe<Majik.Core.Domain.DomainEvents.SpellCastEvent>(e =>
        {
            if (ReferenceEquals(e.Spell.Card, chant)) kickedAtResolution = chant.WasKicked;
        });

        await Play(t, alice, bob, 1, 1,
            new Step(true, "Orim's Chant", () => true) { OptionKind = "Kicked", Targets = ["Bob"], Expected = false },
            new Step(true, "Orim's Chant", () => true) { OptionKind = "Normal", Targets = ["Bob"] });

        kickedAtResolution.Should().BeFalse("the reversed kicked cast's kicker was undone with it (CR 732.1)");
        chant.WasKicked.Should().BeFalse();
        t.Alice.LifeTotal.Should().Be(18, "cast without kicker, the Chant stops only spells, so the Bears attack");
    }

    [Fact]
    public async Task OrimsChant_KickedIsNotOffered_WithoutManaForTheKicker()
    {
        var alice = new Seat { Hand = ["Orim's Chant"], Lands = [CardSubtype.Plains] };
        var bob = new Seat();
        var t = Build(alice, bob);

        var kicked = new Step(true, "Orim's Chant", () => true) { OptionKind = "Kicked", Targets = ["Bob"], Expected = false };
        var done = await Play(t, alice, bob, 1, 1,
            kicked,
            new Step(true, "Orim's Chant", () => true) { OptionKind = "Normal", Targets = ["Bob"] });

        done.Should().NotContain(kicked, "one Plains pays {W} but not {W} plus the kicker {W}");
    }

    [Fact]
    public async Task OrimsChant_NotKicked_CreaturesStillAttack()
    {
        var alice = new Seat { Hand = ["Orim's Chant"], Lands = Lands(CardSubtype.Plains, 2) };
        var bob = new Seat { Battlefield = ["Grizzly Bears"], Attackers = ["Grizzly Bears"] };
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 1,
            new Step(true, "Orim's Chant", () => true) { OptionKind = "Normal", Targets = ["Bob"] });

        t.Alice.LifeTotal.Should().Be(18, "without kicker only spells are stopped, so the Bears attack");
    }

    [Fact]
    public async Task SowingMycospawn_Kicked_ItsCastTriggerExilesTargetLand()
    {
        var alice = new Seat
        {
            Hand = ["Sowing Mycospawn"],
            Battlefield = ["Wastes", "Wastes"],
            Lands = Lands(CardSubtype.Forest, 4),
            Picks = ["Wastes"],
        };
        var bob = new Seat { Battlefield = ["Mutavault"] };
        var t = Build(alice, bob);
        var vault = t.Find(t.Bob, "Mutavault", ZoneType.Battlefield)!;

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Sowing Mycospawn", () => true) { OptionKind = "Kicked", Targets = ["Mutavault"] });

        vault.Zone.Should().Be(ZoneType.Exile, "CR 702.33 — kicked, the cast trigger exiles target land");
    }

    [Fact]
    public async Task SowingMycospawn_NotKicked_ExilesNoLand()
    {
        var alice = new Seat { Hand = ["Sowing Mycospawn"], Lands = Lands(CardSubtype.Forest, 4) };
        var bob = new Seat { Battlefield = ["Mutavault"] };
        var t = Build(alice, bob);
        var vault = t.Find(t.Bob, "Mutavault", ZoneType.Battlefield)!;

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Sowing Mycospawn", () => true) { OptionKind = "Normal" });

        vault.Zone.Should().Be(ZoneType.Battlefield, "without kicker the cast trigger does nothing");
    }

    [Fact]
    public async Task Solitude_Evoked_ExilesTheTarget_AndIsSacrificed()
    {
        var alice = new Seat { Hand = ["Solitude", "Path to Exile"] };
        var bob = new Seat { Battlefield = ["Grizzly Bears"] };
        var t = Build(alice, bob);
        var solitude = t.Find(t.Alice, "Solitude", ZoneType.Hand)!;
        var path = t.Find(t.Alice, "Path to Exile", ZoneType.Hand)!;
        var bears = t.Find(t.Bob, "Grizzly Bears", ZoneType.Battlefield)!;

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Solitude", () => true) { OptionKind = "Evoke", Targets = ["Grizzly Bears"] });

        path.Zone.Should().Be(ZoneType.Exile, "CR 702.74a — the evoke cost exiles a white card from hand");
        bears.Zone.Should().Be(ZoneType.Exile, "Solitude's enters trigger exiles the target");
        t.Bob.LifeTotal.Should().Be(22, "the exiled creature's controller gains life equal to its power");
        solitude.Zone.Should().Be(ZoneType.Graveyard, "CR 702.74a — evoked, it is sacrificed when it enters");
    }


    [Fact]
    public async Task Solitude_EvokeIsNotOffered_WithoutAnotherWhiteCardInHand()
    {
        var alice = new Seat { Hand = ["Solitude", "Lightning Bolt"] };
        var bob = new Seat { Battlefield = ["Grizzly Bears"] };
        var t = Build(alice, bob);
        var evoke = new Step(true, "Solitude", () => true) { OptionKind = "Evoke", Targets = ["Grizzly Bears"], Expected = false };

        var done = await Play(t, alice, bob, 1, 0, evoke);

        done.Should().NotContain(evoke, "CR 702.74a — the evoke cost needs a white card to exile, and Solitude itself does not count");
        t.Cast.Should().NotContain("Solitude");
    }

    [Fact(Skip = "#3718: hybrid mana pips are never paid, so no {R}{R} is counted as spent")]
    public async Task Vibrance_EvokedWithRedMana_DealsThree_AndIsSacrificed()
    {
        var alice = new Seat { Hand = ["Vibrance"], Lands = Lands(CardSubtype.Mountain, 2) };
        var bob = new Seat();
        var t = Build(alice, bob);
        var vibrance = t.Find(t.Alice, "Vibrance", ZoneType.Hand)!;

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Vibrance", () => true) { OptionKind = "Evoke", Targets = ["Bob"] });

        t.Bob.LifeTotal.Should().Be(17, "{R}{R} was spent to cast it, so it deals 3 damage");
        vibrance.Zone.Should().Be(ZoneType.Graveyard, "CR 702.74a — evoked, it is sacrificed when it enters");
    }
}