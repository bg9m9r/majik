using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Random;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4132 — whole printed lines of Burn (#3827) and Yawgmoth (#3825) cards, in
/// real games through <see cref="GameFacade"/>, each with a control. Line 0
/// of every card is #4118's. Blocked combat damage amounts are not asserted
/// (#4125). Kor Firewalker line 2 is not here: its "you may gain" is not
/// asked (#4141).
/// </summary>
public partial class FactorySpellsInAGameTests
{
    // ---- Burn ----

    // CR 702.10 — haste: the Guide attacks the turn it is cast; the Bears,
    // cast the same turn without haste, cannot.
    [Fact]
    [Validates("Goblin Guide", 1)]
    public async Task GoblinGuide_Haste_AttacksTheTurnItIsCast_TheBearsDoNot()
    {
        var alice = new Seat
        {
            Hand = ["Goblin Guide", "Grizzly Bears"], Lands = [CardSubtype.Mountain, CardSubtype.Forest, CardSubtype.Forest],
            Attackers = ["Goblin Guide", "Grizzly Bears"],
        };
        var bob = new Seat();
        var t = Build(alice, bob);
        var watch = new CombatWatch(t);
        t.Observe = watch.Observe;

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Goblin Guide", () => true), new Step(true, "Grizzly Bears", () => true));

        watch.EligibleAttackers.Should().Contain("Goblin Guide").And.NotContain("Grizzly Bears",
            "the Bears came under Alice's control this turn and has no haste (CR 302.6)");
        t.Bob.LifeTotal.Should().Be(18);
    }

    // Its attack trigger: the defending player reveals the top card; a land
    // goes to their hand, anything else stays on top.
    [Theory]
    [Validates("Goblin Guide", 2)]
    [InlineData("Mountain", true)]
    [InlineData("Lightning Bolt", false)]
    public async Task GoblinGuide_Attacks_TheDefendersTopCard_ToHandOnlyIfALand(string top, bool toHand)
    {
        var alice = new Seat { Battlefield = ["Goblin Guide"], Attackers = ["Goblin Guide"] };
        var bob = new Seat { LibraryTop = [top, "Grizzly Bears"] };
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0);

        var card = t.Bob.Zones.Library.GetCards().Concat(t.Bob.Zones.Hand.GetCards()).First(c => c.Name == top);
        if (toHand)
        {
            card.Zone.Should().Be(ZoneType.Hand, "a revealed land card goes to the defending player's hand");
            t.Bob.Zones.Library.GetCards().First().Name.Should().Be("Grizzly Bears");
        }
        else
        {
            card.Zone.Should().Be(ZoneType.Library, "a nonland card stays");
            t.Bob.Zones.Library.GetCards().First().Should().BeSameAs(card, "on top");
        }
        t.Bob.LifeTotal.Should().Be(18);
        t.Alice.Zones.Hand.GetCards().Should().NotContain(c => c.Name == top, "it is the defending player's card");
    }

    [Fact]
    [Validates("Monastery Swiftspear", 1)]
    public async Task MonasterySwiftspear_Haste_AttacksTheTurnItIsCast()
    {
        var alice = new Seat { Hand = ["Monastery Swiftspear"], Lands = [CardSubtype.Mountain], Attackers = ["Monastery Swiftspear"] };
        var bob = new Seat();
        var t = Build(alice, bob);
        var watch = new CombatWatch(t);
        t.Observe = watch.Observe;

        await Play(t, alice, bob, 1, 0, new Step(true, "Monastery Swiftspear", () => true));

        watch.EligibleAttackers.Should().Contain("Monastery Swiftspear");
        t.Bob.LifeTotal.Should().Be(19, "the 1/2 attacked the turn it was cast");
    }

    // CR 702.108 — prowess: a noncreature spell gives +1/+1 until end of
    // turn; a creature spell does not. Only the Swiftspear attacks.
    [Theory]
    [Validates("Monastery Swiftspear", 2)]
    [InlineData("Lightning Bolt", 15)] // Bolt 3 + the pumped Swiftspear 2
    [InlineData("Goblin Guide", 19)]   // the unpumped Swiftspear 1
    public async Task MonasterySwiftspear_Prowess_ANoncreatureSpellPumps_ACreatureSpellDoesNot(string spell, int bobLife)
    {
        var alice = new Seat
        {
            Battlefield = ["Monastery Swiftspear"], Hand = [spell], Lands = [CardSubtype.Mountain],
            Attackers = ["Monastery Swiftspear"],
        };
        var bob = new Seat();
        var t = Build(alice, bob);
        var swiftspear = (Creature)t.Find(t.Alice, "Monastery Swiftspear", ZoneType.Battlefield)!;

        await Play(t, alice, bob, 2, 0,
            new Step(true, spell, () => true) { Targets = spell == "Lightning Bolt" ? ["Bob"] : [] });

        t.Bob.LifeTotal.Should().Be(bobLife);
        (swiftspear.GetPower(), swiftspear.GetToughness()).Should().Be((1, 2), "the bonus lasts until end of turn");
    }

    // Prowess counts only spells its controller casts (CR 702.108a: "whenever
    // you cast"). Bob's Bolt at Alice in her precombat main does not pump it:
    // the Swiftspear attacks for 1 and stays 1/2 through the turn.
    [Fact]
    [Validates("Monastery Swiftspear", 2)]
    public async Task MonasterySwiftspear_Prowess_AnOpponentsNoncreatureSpell_DoesNotPump()
    {
        var alice = new Seat { Battlefield = ["Monastery Swiftspear"], Attackers = ["Monastery Swiftspear"] };
        var bob = new Seat { Hand = ["Lightning Bolt"], Lands = [CardSubtype.Mountain] };
        var t = Build(alice, bob);
        var swiftspear = (Creature)t.Find(t.Alice, "Monastery Swiftspear", ZoneType.Battlefield)!;
        (int, int)? afterBolt = null;
        t.Facade.EventBus.Subscribe<CardMovedEvent>(e =>
        {
            if (e.Card.Name == "Lightning Bolt" && e.ToZone == ZoneType.Graveyard)
                afterBolt = (swiftspear.GetPower(), swiftspear.GetToughness());
        });

        await Play(t, alice, bob, 1, 0,
            new Step(false, "Lightning Bolt", () => t.Facade.CurrentTurn == 1 && t.Facade.CurrentPhase == StepStateType.PreCombatMain) { Targets = ["Alice"] });

        t.Alice.LifeTotal.Should().Be(17, "Bob's Bolt resolved");
        afterBolt.Should().Be((1, 2), "an opponent's spell does not trigger prowess");
        t.Bob.LifeTotal.Should().Be(19, "the Swiftspear attacked for 1, not 2");
    }

    // CR 702.16 — protection from red: a red creature cannot block it, and
    // damage from a red source is prevented (the targeting half is proved by
    // KorFirewalker_IsNotOfferedToARedBolt). Controls: a green creature
    // can block it, and the Bears beside it take Anger of the Gods' 3.
    [Fact]
    [Validates("Kor Firewalker", 1)]
    public async Task KorFirewalker_ProtectionFromRed_NotBlockedByRed_NoDamageFromRed()
    {
        var alice = new Seat { Battlefield = ["Kor Firewalker"], Attackers = ["Kor Firewalker"] };
        var bob = new Seat { Battlefield = ["Goblin Guide", "Grizzly Bears"], Blocks = [("Goblin Guide", "Kor Firewalker")] };
        var t = Build(alice, bob);
        var watch = new CombatWatch(t);
        t.Observe = watch.Observe;

        await Play(t, alice, bob, 1, 0);

        watch.BlockPromptSeen.Should().BeTrue();
        watch.BlocksOffered.Should().Contain("Grizzly Bears>Kor Firewalker", "a green creature can block it (control)")
            .And.NotContain("Goblin Guide>Kor Firewalker", "a red creature cannot block it (CR 702.16e)");

        var alice2 = new Seat { Hand = ["Anger of the Gods"], Battlefield = ["Kor Firewalker", "Grizzly Bears"], Lands = Lands(CardSubtype.Mountain, 3) };
        var bob2 = new Seat();
        var t2 = Build(alice2, bob2);
        var firewalker = (Creature)t2.Find(t2.Alice, "Kor Firewalker", ZoneType.Battlefield)!;
        var bears = t2.Find(t2.Alice, "Grizzly Bears", ZoneType.Battlefield)!;

        await Play(t2, alice2, bob2, 1, 0, new Step(true, "Anger of the Gods", () => true));

        bears.Zone.Should().NotBe(ZoneType.Battlefield, "the Bears took 3 (control)");
        firewalker.Zone.Should().Be(ZoneType.Battlefield);
        firewalker.Damage.Should().Be(0, "damage from a red source is prevented (CR 702.16e)");
    }

    // CR 702.16c — protection from red: it cannot be equipped by red
    // Equipment. Equipping Cori-Steel Cutter offers Alice her Bears (control),
    // not her Kor Firewalker, and the Cutter ends attached to the Bears.
    [Fact]
    [Validates("Kor Firewalker", 1)]
    public async Task KorFirewalker_ProtectionFromRed_CannotBeEquippedByRedEquipment()
    {
        var alice = new Seat
        {
            Battlefield = ["Kor Firewalker", "Grizzly Bears", "Cori-Steel Cutter"],
            Lands = Lands(CardSubtype.Mountain, 2),
        };
        var bob = new Seat();
        var t = Build(alice, bob);
        var offered = new List<string>();
        t.Observe = p =>
        {
            if (p.PlayerId == t.Alice.Id && p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand)) && p.Candidates is { } c)
                lock (offered) offered.AddRange(c.Select(x => x.Name));
        };

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Cori-Steel Cutter", () => true) { Activate = true, From = ZoneType.Battlefield, Targets = ["Grizzly Bears"] });

        offered.Should().Contain("Grizzly Bears", "a green creature can be equipped (control)")
            .And.NotContain("Kor Firewalker", "red Equipment cannot equip it (CR 702.16c)");
        var cutter = (Permanent)t.Find(t.Alice, "Cori-Steel Cutter", ZoneType.Battlefield)!;
        cutter.AttachedTo.Should().BeSameAs(t.Find(t.Alice, "Grizzly Bears", ZoneType.Battlefield));
    }

    // At the beginning of each player's upkeep, 1 damage to that player.
    [Fact]
    [Validates("Roiling Vortex", 1)]
    public async Task RoilingVortex_EachPlayersUpkeep_OneDamageToThem()
    {
        var alice = new Seat { Battlefield = ["Roiling Vortex"] };
        var bob = new Seat();
        var t = Build(alice, bob);

        await Play(t, alice, bob, 3, 0);

        (t.Alice.LifeTotal, t.Bob.LifeTotal).Should().Be((18, 19),
            "three upkeeps: Alice's twice, Bob's once; each hit only the player whose upkeep it was");
    }

    // Whenever a player casts a spell with no mana spent, 5 damage to that
    // player; a spell paid with mana does nothing.
    [Fact]
    [Validates("Roiling Vortex", 2)]
    public async Task RoilingVortex_ASpellCastWithNoMana_FiveToItsCaster_OnePaidWithMana_None()
    {
        var alice = new Seat { Battlefield = ["Roiling Vortex"], Hand = ["Grizzly Bears"], Lands = [CardSubtype.Forest, CardSubtype.Forest] };
        var bob = new Seat { Hand = ["Memnite"] };
        var t = Build(alice, bob);

        await Play(t, alice, bob, 2, 0,
            new Step(true, "Grizzly Bears", () => true),
            new Step(false, "Memnite", () => t.Facade.CurrentPhase == StepStateType.PreCombatMain));

        t.Cast.Should().Contain(["Grizzly Bears", "Memnite"]);
        t.Alice.LifeTotal.Should().Be(19, "her upkeep's 1; the Bears was paid with mana");
        t.Bob.LifeTotal.Should().Be(14, "his upkeep's 1, and 5 for Memnite cast with no mana spent");
    }

    // ---- Yawgmoth ----

    [Fact]
    [Validates("Endurance", 1)]
    public async Task Endurance_Flash_IsCastOnTheOpponentsTurn()
    {
        var alice = new Seat { Hand = ["Endurance"], Lands = [CardSubtype.Forest, CardSubtype.Forest, CardSubtype.Forest] };
        var bob = new Seat();
        var t = Build(alice, bob);
        var castTurn = 0;
        t.Facade.EventBus.Subscribe<SpellCastEvent>(e => { if (e.Spell.Card.Name == "Endurance") castTurn = t.Facade.CurrentTurn; });

        await Play(t, alice, bob, 2, 0, new Step(true, "Endurance", () => t.Facade.CurrentTurn == 2) { Targets = ["none"] });

        castTurn.Should().Be(2, "flash: cast on Bob's turn (CR 702.8a)");
        t.Find(t.Alice, "Endurance", ZoneType.Battlefield).Should().NotBeNull();
    }

    [Fact]
    [Validates("Endurance", 2)]
    public async Task Endurance_Reach_CanBlockAFlyer_TheBearsCannot()
    {
        var alice = new Seat { Battlefield = ["Spectral Sailor"], Attackers = ["Spectral Sailor"] };
        var bob = new Seat { Battlefield = ["Endurance", "Grizzly Bears"], Blocks = [("Endurance", "Spectral Sailor")] };
        var t = Build(alice, bob);
        var watch = new CombatWatch(t);
        t.Observe = watch.Observe;

        await Play(t, alice, bob, 1, 0);

        watch.BlocksOffered.Should().Contain("Endurance>Spectral Sailor", "reach blocks flying (CR 702.17b)")
            .And.NotContain("Grizzly Bears>Spectral Sailor");
        t.Bob.LifeTotal.Should().Be(20, "Endurance blocked the Sailor");
    }

    // When it enters, up to one target player puts all the cards from their
    // graveyard on the bottom of their library; the other player's is untouched.
    [Fact]
    [Validates("Endurance", 3)]
    public async Task Endurance_Enters_TheTargetPlayersGraveyard_GoesToTheBottomOfTheirLibrary()
    {
        var alice = new Seat
        {
            Hand = ["Endurance"], Graveyard = ["Lightning Bolt"],
            Lands = [CardSubtype.Forest, CardSubtype.Forest, CardSubtype.Forest],
        };
        var bob = new Seat { Graveyard = ["Grizzly Bears", "Shock", "Opt"] };
        var t = Build(alice, bob);
        List<ICard>? before = null;
        var expectedBottom = t.Bob.Zones.Graveyard.GetCards().ToList();
        const int seed = 1;
        new GameRandom(seed).Shuffle(expectedBottom);
        t.Facade.EventBus.Subscribe<CardMovedEvent>(move =>
        {
            if (move.Card.Name == "Endurance" && move.ToZone == ZoneType.Battlefield)
                GameRandomRegistry.Set(t.Bob, new GameRandom(seed));
        });

        await Play(t, alice, bob, 1, 0, new Step(true, "Endurance", () =>
        {
            before = t.Bob.Zones.Library.GetCards().ToList();
            return true;
        }) { Targets = ["Bob"] });

        t.Bob.Zones.Graveyard.Count.Should().Be(0, "all of Bob's graveyard");
        var library = t.Bob.Zones.Library.GetCards().ToList();
        library.Take(before!.Count).Should().Equal(before, "the library above them is not shuffled");
        library.Skip(before.Count).Should().Equal(expectedBottom, "only the arriving cards use the seeded shuffle");
        t.Find(t.Alice, "Lightning Bolt", ZoneType.Graveyard).Should().NotBeNull("only the target player's graveyard");
    }

    [Fact]
    [Validates("Endurance", 3)]
    public async Task Endurance_Enters_UpToOne_NoTarget_MovesNothing()
    {
        var alice = new Seat { Hand = ["Endurance"], Lands = [CardSubtype.Forest, CardSubtype.Forest, CardSubtype.Forest] };
        var bob = new Seat { Graveyard = ["Grizzly Bears"] };
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0, new Step(true, "Endurance", () => true) { Targets = ["none"] });

        t.Find(t.Alice, "Endurance", ZoneType.Battlefield).Should().NotBeNull();
        t.Find(t.Bob, "Grizzly Bears", ZoneType.Graveyard).Should().NotBeNull("\"up to one\": no target, nothing moves");
    }

    // CR 702.2 — deathtouch: the 6/4 Wurm that blocks it is destroyed.
    [Fact]
    [Validates("Plague Engineer", 1)]
    public async Task PlagueEngineer_Deathtouch_TheWurmThatBlocksItDies()
    {
        var alice = new Seat { Battlefield = ["Plague Engineer"], Attackers = ["Plague Engineer"] };
        var bob = new Seat { Battlefield = ["Craw Wurm"], Blocks = [("Craw Wurm", "Plague Engineer")] };
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0);

        t.Find(t.Bob, "Craw Wurm", ZoneType.Graveyard).Should().NotBeNull("any damage from a deathtouch source is lethal (CR 704.5h)");
    }

    [Fact]
    [Validates("Plague Engineer", 1)]
    public async Task PlagueEngineer_Control_TheBearsDoesNotKillTheWurm()
    {
        var alice = new Seat { Battlefield = ["Grizzly Bears"], Attackers = ["Grizzly Bears"] };
        var bob = new Seat { Battlefield = ["Craw Wurm"], Blocks = [("Craw Wurm", "Grizzly Bears")] };
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0);

        t.Find(t.Bob, "Craw Wurm", ZoneType.Battlefield).Should().NotBeNull("without deathtouch the Wurm survives");
    }

    // Target player reveals their hand; Alice chooses a nonland card; they
    // discard it; Alice loses 2.
    [Fact]
    [Validates("Thoughtseize", 1)]
    public async Task Thoughtseize_DiscardsTheChosenNonland_LandsAreNotOffered_AndTwoLife()
    {
        var alice = new Seat { Hand = ["Thoughtseize"], Lands = [CardSubtype.Swamp], Picks = ["Grizzly Bears"] };
        var bob = new Seat { Hand = ["Mountain", "Lightning Bolt", "Grizzly Bears"] };
        var t = Build(alice, bob);
        var offered = new List<string>();
        t.Observe = p =>
        {
            if (p.PlayerId != t.Alice.Id) return;
            lock (offered)
            {
                offered.AddRange((p.ChoiceOptions ?? []).Select(o => o.Label));
                offered.AddRange((p.Candidates ?? []).Select(c => c.Name));
                offered.AddRange(FactorySpellsInAGameTests.Offered(p).Select(c => c.Name));
            }
        };

        await Play(t, alice, bob, 1, 0, new Step(true, "Thoughtseize", () => true) { Targets = ["Bob"] });

        t.Find(t.Bob, "Grizzly Bears", ZoneType.Graveyard).Should().NotBeNull("the chosen card was discarded");
        t.Find(t.Bob, "Lightning Bolt", ZoneType.Hand).Should().NotBeNull("only one card");
        t.Find(t.Bob, "Mountain", ZoneType.Hand).Should().NotBeNull();
        offered.Should().Contain(["Grizzly Bears", "Lightning Bolt"]).And.NotContain("Mountain", "a nonland card");
        t.Alice.LifeTotal.Should().Be(18, "Alice loses 2 life");
    }

    // Grist is a 1/1 Insect creature card off the battlefield: its −5 counts
    // the second Grist in the graveyard as a creature card, and the Bears,
    // and not the Bolt. On the battlefield it is not a creature.
    [Fact]
    [Validates("Grist, the Hunger Tide", 4)]
    public async Task Grist_MinusFive_CountsCreatureCards_AGristInTheGraveyardIsOne()
    {
        var alice = new Seat
        {
            Battlefield = ["Grist, the Hunger Tide"], Graveyard = ["Grist, the Hunger Tide", "Grizzly Bears", "Lightning Bolt"],
        };
        var bob = new Seat();
        var t = Build(alice, bob);
        var onField = (Planeswalker)t.Find(t.Alice, "Grist, the Hunger Tide", ZoneType.Battlefield)!;
        onField.AddLoyalty(3); // 6: the −5 leaves it on the battlefield, so it does not count itself
        var inGraveyard = t.Find(t.Alice, "Grist, the Hunger Tide", ZoneType.Graveyard)!;

        inGraveyard.HasType(CardType.Creature).Should().BeTrue("off the battlefield Grist is a creature card");
        inGraveyard.HasSubtype(CardSubtype.Insect).Should().BeTrue();
        var gristCard = (Card)inGraveyard;
        (gristCard.OffBattlefieldPower, gristCard.OffBattlefieldToughness).Should().Be(((int?)1, (int?)1),
            "off the battlefield Grist is a 1/1 (CR 604.3), not a 0/0");
        onField.HasType(CardType.Creature).Should().BeFalse("on the battlefield it is not a creature");

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Grist, the Hunger Tide", () => true)
            { Activate = true, Loyalty = true, Ability = 2, From = ZoneType.Battlefield });

        t.Bob.LifeTotal.Should().Be(18, "two creature cards: the Grist and the Bears; the Bolt is not one");
        t.Alice.LifeTotal.Should().Be(20, "each opponent, not Alice");
        onField.Loyalty.Should().Be(1);
        onField.Zone.Should().Be(ZoneType.Battlefield);
    }
}
