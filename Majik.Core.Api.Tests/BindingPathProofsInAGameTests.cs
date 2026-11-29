using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #3538 — the Burn and Yawgmoth spells whose binding path changes: a
/// template matched only part of their text, so they now bind by their own
/// factory definition. Each printed line is proved in a real game: every
/// target kind of "target player or planeswalker", each mode, each
/// condition with its negative case, and the cost and timing (line 0).
/// </summary>
public partial class FactorySpellsInAGameTests
{
    private const string Walker = "Liliana of the Veil"; // loyalty 3

    /// <summary>Line 0 for a spell with several coloured pips: castable with
    /// <paramref name="pays"/>; not with each of <paramref name="cannotPay"/>;
    /// on the opponent's turn only when it is an instant (CR 202.1, 601.2f-h, 304.1, 307.1).</summary>
    private static async Task ProveCost(
        string card, CardSubtype[] pays, CardSubtype[][] cannotPay, bool instant, string[] bobsBattlefield, int mode = 0)
    {
        async Task<bool> Offered(CardSubtype[] lands, bool onBobsTurn)
        {
            var alice = new Seat { Hand = [card], Lands = lands };
            var bob = new Seat { Battlefield = bobsBattlefield };
            var t = Build(alice, bob);
            var step = new Step(true, card, () => (t.Facade.ActivePlayerId == t.Bob.Id) == onBobsTurn) { Mode = mode, Expected = false };
            var done = await Play(t, alice, bob, 1, onBobsTurn ? 1 : 0, step);
            if (done.Contains(step)) t.Cast.Should().Contain(card);
            return done.Contains(step);
        }

        (await Offered(pays, false)).Should().BeTrue($"{card} is cast with {string.Join(", ", pays)}");
        foreach (var lands in cannotPay)
            (await Offered(lands, false)).Should().BeFalse($"{string.Join(", ", lands)} cannot pay {card}");
        (await Offered(pays, true)).Should().Be(instant, instant ? "an instant is cast on the opponent's turn" : "a sorcery is not");
    }

    /// <summary>The names offered by Alice's target prompts, in order.</summary>
    private static List<List<string>> RecordTargetPrompts(Table t)
    {
        var offered = new List<List<string>>();
        t.Observe = p =>
        {
            if (p.PlayerId != t.Alice.Id || !p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand))) return;
            var names = (p.Candidates ?? []).Select(c => c.Name)
                .Concat((p.PlayerCandidates ?? []).Select(c => c.Id == t.Alice.Id ? "Alice" : "Bob")).ToList();
            lock (offered) offered.Add(names);
        };
        return offered;
    }


    // ---------------------------------------------------------------- Boros Charm

    [Fact]
    [Validates("Boros Charm", 0)]
    public Task BorosCharm_Characteristics_RedAndWhite_AnInstant() =>
        ProveCost("Boros Charm", [CardSubtype.Mountain, CardSubtype.Plains],
            [[CardSubtype.Mountain, CardSubtype.Mountain], [CardSubtype.Plains, CardSubtype.Plains], [CardSubtype.Mountain]],
            instant: true, []);

    [Fact]
    [Validates("Boros Charm", 1)]
    [Validates("Boros Charm", 2)]
    public async Task BorosCharm_FirstMode_DealsFourToAPlayer_NotACreature()
    {
        var alice = new Seat { Hand = ["Boros Charm"], Lands = [CardSubtype.Mountain, CardSubtype.Plains] };
        var bob = new Seat { Battlefield = ["Grizzly Bears"] };
        var t = Build(alice, bob);
        var offered = RecordTargetPrompts(t);
        await Play(t, alice, bob, 1, 0, new Step(true, "Boros Charm", () => true) { Targets = ["Bob"] });

        t.Bob.LifeTotal.Should().Be(16);
        offered.Should().ContainSingle().Which.Should().NotContain("Grizzly Bears", "a creature is not a player or planeswalker");
        t.Find(t.Bob, "Grizzly Bears", ZoneType.Battlefield).Should().NotBeNull();
    }

    [Fact]
    [Validates("Boros Charm", 2)]
    public async Task BorosCharm_FirstMode_DealsFourToAPlaneswalker()
    {
        var alice = new Seat { Hand = ["Boros Charm"], Lands = [CardSubtype.Mountain, CardSubtype.Plains] };
        var bob = new Seat { Battlefield = [Walker] };
        var t = Build(alice, bob);
        await Play(t, alice, bob, 1, 0, new Step(true, "Boros Charm", () => true) { Targets = [Walker] });

        t.Bob.LifeTotal.Should().Be(20);
        t.Find(t.Bob, Walker, ZoneType.Graveyard).Should().NotBeNull("4 damage removes its 3 loyalty (CR 120.3c)");
    }

    [Fact]
    [Validates("Boros Charm", 1)]
    [Validates("Boros Charm", 3)]
    public async Task BorosCharm_SecondMode_EveryPermanentAliceControlsIsIndestructible()
    {
        var alice = new Seat
        {
            Hand = ["Boros Charm", "Lightning Bolt", "Smash to Smithereens"], Battlefield = ["Grizzly Bears", "Mind Stone"],
            Lands = [CardSubtype.Mountain, CardSubtype.Plains, CardSubtype.Mountain, CardSubtype.Mountain, CardSubtype.Mountain],
        };
        var bob = new Seat();
        var t = Build(alice, bob);
        await Play(t, alice, bob, 1, 0,
            new Step(true, "Boros Charm", () => true) { Mode = 1 },
            new Step(true, "Lightning Bolt", () => t.Cast.Contains("Boros Charm") && t.Facade.LiveStack.Count == 0) { Targets = ["Grizzly Bears"] },
            new Step(true, "Smash to Smithereens", () => t.Cast.Contains("Lightning Bolt") && t.Facade.LiveStack.Count == 0) { Targets = ["Mind Stone"] });

        t.Find(t.Alice, "Grizzly Bears", ZoneType.Battlefield).Should().NotBeNull("a creature she controls is indestructible: lethal damage does not destroy it");
        t.Find(t.Alice, "Mind Stone", ZoneType.Battlefield).Should().NotBeNull("so is a noncreature permanent: \"Destroy target artifact\" does not destroy it");
        t.Alice.LifeTotal.Should().Be(17, "Smash to Smithereens still deals its 3 damage");
    }

    [Fact]
    [Validates("Boros Charm", 1)]
    [Validates("Boros Charm", 4)]
    public async Task BorosCharm_ThirdMode_TargetCreatureGainsDoubleStrike()
    {
        var alice = new Seat { Hand = ["Boros Charm"], Battlefield = ["Grizzly Bears"], Lands = [CardSubtype.Mountain, CardSubtype.Plains], Attackers = ["Grizzly Bears"] };
        var bob = new Seat();
        var t = Build(alice, bob);
        await Play(t, alice, bob, 1, 0,
            new Step(true, "Boros Charm", () => t.Facade.CurrentPhase == Majik.Core.StateMachine.StepStateType.PreCombatMain) { Mode = 2, Targets = ["Grizzly Bears"] });

        t.Bob.LifeTotal.Should().Be(16, "a 2/2 with double strike deals combat damage twice (CR 702.4b)");
    }

    // ---------------------------------------------------------------- Brotherhood's End

    [Fact]
    [Validates("Brotherhood's End", 0)]
    public Task BrotherhoodsEnd_Characteristics_OneAndTwoRed_ASorcery() =>
        ProveCost("Brotherhood's End", [CardSubtype.Mountain, CardSubtype.Mountain, CardSubtype.Plains],
            [[CardSubtype.Mountain, CardSubtype.Plains, CardSubtype.Plains], [CardSubtype.Mountain, CardSubtype.Mountain]],
            instant: false, []);

    [Fact]
    [Validates("Brotherhood's End", 1)]
    [Validates("Brotherhood's End", 2)]
    public async Task BrotherhoodsEnd_FirstMode_ThreeDamageToEachCreatureAndPlaneswalker_NotPlayers()
    {
        var alice = new Seat { Hand = ["Brotherhood's End"], Battlefield = ["Craw Wurm"], Lands = Lands(CardSubtype.Mountain, 3) };
        var bob = new Seat { Battlefield = ["Grizzly Bears", Walker] };
        var t = Build(alice, bob);
        await Play(t, alice, bob, 1, 0, new Step(true, "Brotherhood's End", () => true));

        t.Find(t.Bob, "Grizzly Bears", ZoneType.Graveyard).Should().NotBeNull();
        t.Find(t.Bob, Walker, ZoneType.Graveyard).Should().NotBeNull("3 damage removes its 3 loyalty");
        t.Find(t.Alice, "Craw Wurm", ZoneType.Battlefield).Should().NotBeNull("a 6/4 survives 3 damage; her own creature was dealt it too");
        ((Creature)t.Find(t.Alice, "Craw Wurm", ZoneType.Battlefield)!).Damage.Should().Be(3);
        (t.Alice.LifeTotal, t.Bob.LifeTotal).Should().Be((20, 20));
    }

    [Fact]
    [Validates("Brotherhood's End", 1)]
    [Validates("Brotherhood's End", 3)]
    public async Task BrotherhoodsEnd_SecondMode_DestroysEachArtifactWithManaValueThreeOrLess()
    {
        var alice = new Seat { Hand = ["Brotherhood's End"], Battlefield = ["Ornithopter"], Lands = Lands(CardSubtype.Mountain, 3) };
        var bob = new Seat { Battlefield = ["Mind Stone", "Coalition Relic", "Mindslaver", "Grizzly Bears"] };
        var t = Build(alice, bob);
        await Play(t, alice, bob, 1, 0, new Step(true, "Brotherhood's End", () => true) { Mode = 1 });

        t.Find(t.Bob, "Mind Stone", ZoneType.Graveyard).Should().NotBeNull("mana value 2");
        t.Find(t.Bob, "Coalition Relic", ZoneType.Graveyard).Should().NotBeNull("mana value 3");
        t.Find(t.Alice, "Ornithopter", ZoneType.Graveyard).Should().NotBeNull("mana value 0, and hers too");
        t.Find(t.Bob, "Mindslaver", ZoneType.Battlefield).Should().NotBeNull("mana value 6");
        t.Find(t.Bob, "Grizzly Bears", ZoneType.Battlefield).Should().NotBeNull("not an artifact");
    }

    // ---------------------------------------------------------------- Fatal Push

    [Fact]
    [Validates("Fatal Push", 0)]
    public Task FatalPush_Characteristics_OneBlack_AnInstant() =>
        ProveSpellCharacteristics("Fatal Push", CardSubtype.Swamp, CardSubtype.Forest, 1, instant: true, ["Grizzly Bears"]);

    [Theory]
    [Validates("Fatal Push", 1)]
    [InlineData("Grizzly Bears", true)]
    [InlineData("Centaur Courser", false)]
    public async Task FatalPush_WithoutRevolt_DestroysOnlyManaValueTwoOrLess(string creature, bool destroyed)
    {
        var alice = new Seat { Hand = ["Fatal Push"], Lands = [CardSubtype.Swamp] };
        var bob = new Seat { Battlefield = [creature] };
        var t = Build(alice, bob);
        await Play(t, alice, bob, 1, 0, new Step(true, "Fatal Push", () => true) { Targets = [creature] });

        t.Find(t.Bob, creature, destroyed ? ZoneType.Graveyard : ZoneType.Battlefield).Should().NotBeNull();
    }

    [Theory]
    [Validates("Fatal Push", 2)]
    [InlineData("Hill Giant", true)]
    [InlineData("Craw Wurm", false)]
    public async Task FatalPush_WithRevolt_DestroysManaValueFourOrLess(string creature, bool destroyed)
    {
        var alice = new Seat { Hand = ["Fatal Push"], Battlefield = ["Arid Mesa"], Library = ["Mountain"], Lands = [CardSubtype.Swamp] };
        var bob = new Seat { Battlefield = [creature] };
        var t = Build(alice, bob);
        await Play(t, alice, bob, 1, 0,
            new Step(true, "Arid Mesa", () => true) { From = ZoneType.Battlefield, Activate = true },
            new Step(true, "Fatal Push", () => t.Find(t.Alice, "Arid Mesa", ZoneType.Graveyard) is not null && t.Facade.LiveStack.Count == 0) { Targets = [creature] });

        t.Find(t.Alice, "Arid Mesa", ZoneType.Graveyard).Should().NotBeNull("a permanent left the battlefield under her control this turn");
        t.Find(t.Bob, creature, destroyed ? ZoneType.Graveyard : ZoneType.Battlefield).Should().NotBeNull();
    }

    // ---------------------------------------------------------------- Green Sun's Zenith

    [Fact]
    [Validates("Green Sun's Zenith", 0)]
    public Task GreenSunsZenith_Characteristics_XAndGreen_ASorcery() =>
        ProveSpellCharacteristics("Green Sun's Zenith", CardSubtype.Forest, CardSubtype.Swamp, 1, instant: false, []);

    [Theory]
    [Validates("Green Sun's Zenith", 1)]
    [InlineData(2, true)]
    [InlineData(1, false)]
    public async Task GreenSunsZenith_FindsAGreenCreatureWithManaValueXOrLess_ThenShufflesItselfIn(int x, bool found)
    {
        var alice = new Seat { Hand = ["Green Sun's Zenith"], Library = ["Grizzly Bears", "Craw Wurm", "Ornithopter"], Lands = Lands(CardSubtype.Forest, x + 1) };
        var bob = new Seat();
        var t = Build(alice, bob);
        var offered = new List<string>();
        t.Observe = p =>
        {
            if (p.ExpectedKinds.Contains(nameof(ChooseLibraryPickCommand)))
                lock (offered) offered.AddRange((p.Candidates ?? p.LibraryView ?? []).Select(c => c.Name));
        };
        await Play(t, alice, bob, 1, 0, new Step(true, "Green Sun's Zenith", () => true) { Xs = [x] });

        offered.Distinct().Should().BeEquivalentTo(found ? ["Grizzly Bears"] : Array.Empty<string>(),
            "only a green creature card with mana value X or less is found");
        (t.Find(t.Alice, "Grizzly Bears", ZoneType.Battlefield) is not null).Should().Be(found);
        t.Find(t.Alice, "Green Sun's Zenith", ZoneType.Library).Should().NotBeNull("it is shuffled into its owner's library, not put into the graveyard");
        t.Find(t.Alice, "Green Sun's Zenith", ZoneType.Graveyard).Should().BeNull();
    }

    // ---------------------------------------------------------------- Lava Spike

    [Fact]
    [Validates("Lava Spike", 0)]
    public Task LavaSpike_Characteristics_OneRed_ASorcery() =>
        ProveSpellCharacteristics("Lava Spike", CardSubtype.Mountain, CardSubtype.Island, 1, instant: false, []);

    [Fact]
    [Validates("Lava Spike", 1)]
    public async Task LavaSpike_DealsThreeToAPlayer_NotACreature()
    {
        var alice = new Seat { Hand = ["Lava Spike"], Lands = [CardSubtype.Mountain] };
        var bob = new Seat { Battlefield = ["Grizzly Bears"] };
        var t = Build(alice, bob);
        var offered = RecordTargetPrompts(t);
        await Play(t, alice, bob, 1, 0, new Step(true, "Lava Spike", () => true) { Targets = ["Bob"] });

        t.Bob.LifeTotal.Should().Be(17);
        offered.Should().ContainSingle().Which.Should().NotContain("Grizzly Bears");
    }

    [Fact]
    [Validates("Lava Spike", 1)]
    public async Task LavaSpike_DealsThreeToAPlaneswalker()
    {
        var alice = new Seat { Hand = ["Lava Spike"], Lands = [CardSubtype.Mountain] };
        var bob = new Seat { Battlefield = [Walker] };
        var t = Build(alice, bob);
        await Play(t, alice, bob, 1, 0, new Step(true, "Lava Spike", () => true) { Targets = [Walker] });

        t.Find(t.Bob, Walker, ZoneType.Graveyard).Should().NotBeNull();
        t.Bob.LifeTotal.Should().Be(20);
    }

    // ---------------------------------------------------------------- Nature's Claim

    [Fact]
    [Validates("Nature's Claim", 0)]
    public Task NaturesClaim_Characteristics_OneGreen_AnInstant() =>
        ProveSpellCharacteristics("Nature's Claim", CardSubtype.Forest, CardSubtype.Swamp, 1, instant: true, ["Mind Stone"]);

    [Theory]
    [Validates("Nature's Claim", 1)]
    [InlineData("Mind Stone")]
    [InlineData("Ghostly Prison")]
    public async Task NaturesClaim_DestroysAnArtifactOrEnchantment_AndItsControllerGainsFour(string permanent)
    {
        var alice = new Seat { Hand = ["Nature's Claim"], Lands = [CardSubtype.Forest] };
        var bob = new Seat { Battlefield = [permanent, "Grizzly Bears"] };
        var t = Build(alice, bob);
        var offered = RecordTargetPrompts(t);
        await Play(t, alice, bob, 1, 0, new Step(true, "Nature's Claim", () => true) { Targets = [permanent] });

        t.Find(t.Bob, permanent, ZoneType.Graveyard).Should().NotBeNull();
        t.Bob.LifeTotal.Should().Be(24, "its controller gains the life, not the caster");
        t.Alice.LifeTotal.Should().Be(20);
        offered.Should().ContainSingle().Which.Should().NotContain("Grizzly Bears");
    }

    // ---------------------------------------------------------------- Path to Exile

    [Fact]
    [Validates("Path to Exile", 0)]
    public Task PathToExile_Characteristics_OneWhite_AnInstant() =>
        ProveSpellCharacteristics("Path to Exile", CardSubtype.Plains, CardSubtype.Island, 1, instant: true, ["Grizzly Bears"]);

    [Theory]
    [Validates("Path to Exile", 1)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PathToExile_ExilesACreature_ItsControllerMaySearchForABasicLandTapped(bool search)
    {
        var alice = new Seat { Hand = ["Path to Exile"], Lands = [CardSubtype.Plains] };
        var bob = new Seat { Battlefield = ["Grizzly Bears"], Library = ["Plains", "Arid Mesa"], No = search ? [] : [""] };
        var t = Build(alice, bob);
        await Play(t, alice, bob, 1, 0, new Step(true, "Path to Exile", () => true) { Targets = ["Grizzly Bears"] });

        t.Find(t.Bob, "Grizzly Bears", ZoneType.Exile).Should().NotBeNull();
        var plains = t.Find(t.Bob, "Plains", ZoneType.Battlefield);
        if (search)
        {
            plains.Should().NotBeNull("its controller searched for a basic land card");
            ((Permanent)plains!).IsTapped.Should().BeTrue("it is put onto the battlefield tapped");
            t.Find(t.Bob, "Arid Mesa", ZoneType.Battlefield).Should().BeNull("not a basic land");
        }
        else plains.Should().BeNull("the search is optional");
        t.Alice.Zones.Battlefield.GetCards().OfType<Land>().Should().HaveCount(1, "the caster gets nothing");
    }

    // ---------------------------------------------------------------- Searing Blaze

    [Fact]
    [Validates("Searing Blaze", 0)]
    public Task SearingBlaze_Characteristics_TwoRed_AnInstant() =>
        ProveCost("Searing Blaze", [CardSubtype.Mountain, CardSubtype.Mountain],
            [[CardSubtype.Mountain, CardSubtype.Plains]], instant: true, ["Grizzly Bears"]);

    [Theory]
    [Validates("Searing Blaze", 1)]
    [Validates("Searing Blaze", 2)]
    [InlineData(false, 1)]
    [InlineData(true, 3)]
    public async Task SearingBlaze_DamagesAPlayerAndACreatureTheyControl_ThreeEachWithLandfall(bool landfall, int damage)
    {
        var alice = new Seat { Hand = landfall ? ["Searing Blaze", "Mountain"] : ["Searing Blaze"], Battlefield = ["Centaur Courser"], Lands = Lands(CardSubtype.Mountain, 2) };
        var bob = new Seat { Battlefield = ["Hill Giant"] };
        var t = Build(alice, bob);
        var offered = RecordTargetPrompts(t);
        var steps = new List<Step>();
        if (landfall) steps.Add(new Step(true, "Mountain", () => true) { PlayLand = true });
        steps.Add(new Step(true, "Searing Blaze", () => !landfall || t.Find(t.Alice, "Mountain", ZoneType.Battlefield) is not null) { Targets = ["Bob", "Hill Giant"] });
        await Play(t, alice, bob, 1, 0, steps.ToArray());

        t.Bob.LifeTotal.Should().Be(20 - damage);
        ((Creature)t.Find(t.Bob, "Hill Giant", ZoneType.Battlefield)!).Damage.Should().Be(damage);
        offered.Should().HaveCount(2);
        offered[1].Should().Contain("Hill Giant").And.NotContain("Centaur Courser",
            "the creature must be controlled by the player (or planeswalker's controller) chosen first");
    }

    // ---------------------------------------------------------------- Skullcrack

    [Fact]
    [Validates("Skullcrack", 0)]
    public Task Skullcrack_Characteristics_OneAndRed_AnInstant() =>
        ProveSpellCharacteristics("Skullcrack", CardSubtype.Mountain, CardSubtype.Island, 2, instant: true, []);

    [Fact]
    [Validates("Skullcrack", 1)]
    public async Task Skullcrack_DealsThree_AndNoPlayerGainsLifeThisTurn()
    {
        var alice = new Seat { Hand = ["Skullcrack", "Nature's Claim"], Lands = [CardSubtype.Mountain, CardSubtype.Mountain, CardSubtype.Forest] };
        var bob = new Seat { Battlefield = ["Mind Stone"] };
        var t = Build(alice, bob);
        await Play(t, alice, bob, 1, 0,
            new Step(true, "Skullcrack", () => true) { Targets = ["Bob"] },
            new Step(true, "Nature's Claim", () => t.Cast.Contains("Skullcrack") && t.Facade.LiveStack.Count == 0) { Targets = ["Mind Stone"] });

        t.Find(t.Bob, "Mind Stone", ZoneType.Graveyard).Should().NotBeNull();
        t.Bob.LifeTotal.Should().Be(17, "3 damage, and Nature's Claim's 4 life is not gained this turn");
    }

    [Fact]
    [Validates("Skullcrack", 1)]
    public async Task Skullcrack_DealsThreeToAPlaneswalker_NotACreature()
    {
        var alice = new Seat { Hand = ["Skullcrack"], Lands = Lands(CardSubtype.Mountain, 2) };
        var bob = new Seat { Battlefield = [Walker, "Grizzly Bears"] };
        var t = Build(alice, bob);
        var offered = RecordTargetPrompts(t);
        await Play(t, alice, bob, 1, 0, new Step(true, "Skullcrack", () => true) { Targets = [Walker] });

        t.Find(t.Bob, Walker, ZoneType.Graveyard).Should().NotBeNull();
        offered.Should().ContainSingle().Which.Should().NotContain("Grizzly Bears");
    }

    [Theory]
    [Validates("Skullcrack", 1)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Skullcrack_DamageCantBePreventedThisTurn_ProtectionDoesNotPreventIt(bool skullcrack)
    {
        var alice = new Seat
        {
            Hand = ["Skullcrack"], Battlefield = ["Gray Ogre"], Lands = Lands(CardSubtype.Mountain, 2), Attackers = ["Gray Ogre"],
        };
        var bob = new Seat { Battlefield = ["Kor Firewalker"], Blocks = [("Kor Firewalker", "Gray Ogre")], No = [""] };
        var t = Build(alice, bob);
        var steps = skullcrack
            ? new[] { new Step(true, "Skullcrack", () => t.Facade.CurrentPhase == Majik.Core.StateMachine.StepStateType.PreCombatMain) { Targets = ["Bob"] } }
            : Array.Empty<Step>();
        await Play(t, alice, bob, 1, 0, steps);

        // Kor Firewalker has protection from red (CR 702.16e): damage from
        // the red Gray Ogre is prevented, unless it can't be.
        (t.Find(t.Bob, "Kor Firewalker", ZoneType.Graveyard) is not null).Should().Be(skullcrack);
    }

    // ---------------------------------------------------------------- Smash to Smithereens

    [Fact]
    [Validates("Smash to Smithereens", 0)]
    public Task SmashToSmithereens_Characteristics_OneAndRed_AnInstant() =>
        ProveSpellCharacteristics("Smash to Smithereens", CardSubtype.Mountain, CardSubtype.Island, 2, instant: true, ["Mind Stone"]);

    [Fact]
    [Validates("Smash to Smithereens", 1)]
    public async Task SmashToSmithereens_DestroysAnArtifact_AndDealsThreeToItsController()
    {
        var alice = new Seat { Hand = ["Smash to Smithereens"], Lands = Lands(CardSubtype.Mountain, 2) };
        var bob = new Seat { Battlefield = ["Mind Stone", "Grizzly Bears"] };
        var t = Build(alice, bob);
        var offered = RecordTargetPrompts(t);
        await Play(t, alice, bob, 1, 0, new Step(true, "Smash to Smithereens", () => true) { Targets = ["Mind Stone"] });

        t.Find(t.Bob, "Mind Stone", ZoneType.Graveyard).Should().NotBeNull();
        t.Bob.LifeTotal.Should().Be(17, "3 damage to the artifact's controller");
        t.Alice.LifeTotal.Should().Be(20);
        offered.Should().ContainSingle().Which.Should().NotContain("Grizzly Bears");
    }
}
