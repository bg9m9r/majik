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
    public async Task BorosCharm_SecondMode_EveryPermanentAliceControlsIsIndestructible_UntilEndOfTurn()
    {
        var alice = new Seat
        {
            Hand = ["Boros Charm", "Lightning Bolt", "Lightning Bolt", "Lightning Bolt", "Smash to Smithereens"],
            Battlefield = ["Centaur Courser", "Mind Stone"],
            Lands = [CardSubtype.Mountain, CardSubtype.Plains, .. Lands(CardSubtype.Mountain, 5)],
            AutoPay = true,
        };
        var bob = new Seat { Battlefield = ["Grizzly Bears"] };
        var t = Build(alice, bob);
        int Bolts() => t.Cast.Count(c => c == "Lightning Bolt");
        bool Settled() => t.Facade.LiveStack.Count == 0;
        bool? survivedHerTurn = null;
        t.Facade.EventBus.Subscribe<Majik.Core.Events.TurnStartedEvent>(e =>
        {
            if (e.TurnNumber == 2) survivedHerTurn = t.Find(t.Alice, "Centaur Courser", ZoneType.Battlefield) is not null;
        });
        await Play(t, alice, bob, 2, 0,
            new Step(true, "Boros Charm", () => true) { Mode = 1 },
            new Step(true, "Lightning Bolt", () => t.Cast.Contains("Boros Charm") && Settled() && Bolts() == 0) { Targets = ["Centaur Courser"] },
            new Step(true, "Lightning Bolt", () => Bolts() == 1 && Settled() && t.Facade.ActivePlayerId == t.Alice.Id) { Targets = ["Grizzly Bears"] },
            new Step(true, "Smash to Smithereens", () => Bolts() == 2 && Settled() && t.Facade.ActivePlayerId == t.Alice.Id) { Targets = ["Mind Stone"] },
            // Next turn (Bob's): the indestructibility has ended (CR 514.2).
            new Step(true, "Lightning Bolt", () => t.Facade.ActivePlayerId == t.Bob.Id && Settled()) { Targets = ["Centaur Courser"] });

        t.Alice.Zones.Graveyard.GetCards().Count(c => c.Name == "Lightning Bolt").Should().Be(3);
        survivedHerTurn.Should().BeTrue("a creature she controls is indestructible: lethal damage does not destroy it");
        t.Find(t.Alice, "Mind Stone", ZoneType.Battlefield).Should().NotBeNull("a noncreature permanent she controls is indestructible: \"Destroy target artifact\" does not destroy it");
        t.Alice.LifeTotal.Should().Be(17, "Smash to Smithereens still deals its 3 damage");
        t.Find(t.Bob, "Grizzly Bears", ZoneType.Graveyard).Should().NotBeNull("only permanents she controls: the opponent's creature is destroyed by lethal damage");
        t.Find(t.Alice, "Centaur Courser", ZoneType.Graveyard).Should().NotBeNull(
            "her creature survived lethal damage this turn, and a Bolt on the next turn destroys it: it lasts until end of turn");
    }

    [Fact]
    [Validates("Boros Charm", 1)]
    [Validates("Boros Charm", 4)]
    public async Task BorosCharm_ThirdMode_OnlyTheTargetCreatureGainsDoubleStrike_UntilEndOfTurn()
    {
        var alice = new Seat
        {
            Hand = ["Boros Charm"], Battlefield = ["Grizzly Bears", "Centaur Courser"], Lands = [CardSubtype.Mountain, CardSubtype.Plains],
            Attackers = ["Grizzly Bears", "Centaur Courser"],
        };
        var bob = new Seat();
        var t = Build(alice, bob);
        var lifeAfterTurn = new Dictionary<int, int>();
        t.Facade.EventBus.Subscribe<Majik.Core.Events.TurnStartedEvent>(e => { lock (lifeAfterTurn) lifeAfterTurn[e.TurnNumber - 1] = t.Bob.LifeTotal; });
        await Play(t, alice, bob, 3, 0,
            new Step(true, "Boros Charm", () => t.Facade.CurrentPhase == Majik.Core.StateMachine.StepStateType.PreCombatMain) { Mode = 2, Targets = ["Grizzly Bears"] });

        lifeAfterTurn[1].Should().Be(13, "the 2/2 target deals combat damage twice (CR 702.4b), the other attacker (3/3) once");
        t.Bob.LifeTotal.Should().Be(8, "on her next turn the double strike has ended: 2 + 3");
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
        var alice = new Seat { Hand = ["Brotherhood's End"], Battlefield = ["Hill Giant"], Lands = Lands(CardSubtype.Mountain, 3) };
        var bob = new Seat { Battlefield = ["Grizzly Bears", Walker, "Craw Wurm"] };
        var t = Build(alice, bob);
        await Play(t, alice, bob, 1, 0, new Step(true, "Brotherhood's End", () => true));

        t.Find(t.Bob, "Grizzly Bears", ZoneType.Graveyard).Should().NotBeNull();
        t.Find(t.Bob, Walker, ZoneType.Graveyard).Should().NotBeNull("3 damage removes its 3 loyalty");
        t.Find(t.Alice, "Hill Giant", ZoneType.Graveyard).Should().NotBeNull("3 damage destroys a 3/3: her own creature was dealt it too");
        t.Find(t.Bob, "Craw Wurm", ZoneType.Battlefield).Should().NotBeNull("a 6/4 survives: exactly 3");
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
        var bob = new Seat { Battlefield = [creature, "Mind Stone"] };
        var t = Build(alice, bob);
        var offered = RecordTargetPrompts(t);
        await Play(t, alice, bob, 1, 0, new Step(true, "Fatal Push", () => true) { Targets = [creature] });

        t.Find(t.Bob, creature, destroyed ? ZoneType.Graveyard : ZoneType.Battlefield).Should().NotBeNull();
        offered.Should().ContainSingle().Which.Should().Contain(creature).And.NotContain("Mind Stone", "it targets a creature");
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

    [Theory]
    [Validates("Fatal Push", 2)]
    [InlineData("opponent's permanent")]
    [InlineData("last turn")]
    public async Task FatalPush_Revolt_CountsOnlyHerPermanents_ThisTurn(string left)
    {
        // A mana value 4 creature survives unless revolt holds: the permanent
        // that left must be hers ("under your control") and have left this turn.
        var theirs = left == "opponent's permanent";
        var alice = new Seat { Hand = ["Fatal Push"], Battlefield = theirs ? [] : ["Arid Mesa"], Library = theirs ? [] : ["Mountain"], Lands = [CardSubtype.Swamp] };
        var bob = new Seat { Battlefield = theirs ? ["Hill Giant", "Arid Mesa"] : ["Hill Giant"], Library = theirs ? ["Mountain"] : [] };
        var t = Build(alice, bob);
        var mesaOwner = theirs ? t.Bob : t.Alice;
        bool Cracked() => t.Find(mesaOwner, "Arid Mesa", ZoneType.Graveyard) is not null && t.Facade.LiveStack.Count == 0;
        await Play(t, alice, bob, 2, 0,
            new Step(!theirs, "Arid Mesa", () => t.Facade.ActivePlayerId == t.Alice.Id) { From = ZoneType.Battlefield, Activate = true },
            new Step(true, "Fatal Push", () => Cracked() && (theirs ? t.Facade.ActivePlayerId == t.Alice.Id : t.Facade.ActivePlayerId == t.Bob.Id)) { Targets = ["Hill Giant"] });

        t.Find(mesaOwner, "Arid Mesa", ZoneType.Graveyard).Should().NotBeNull();
        t.Find(t.Bob, "Hill Giant", ZoneType.Battlefield).Should().NotBeNull(
            theirs ? "the permanent that left was the opponent's" : "her permanent left on an earlier turn");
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
        // Nature's Claim: green, mana value 1, not a creature. Ornithopter: a
        // creature, mana value 0, not green. Craw Wurm: green creature, 6.
        var alice = new Seat { Hand = ["Green Sun's Zenith"], LibraryTop = ["Grizzly Bears", "Craw Wurm", "Ornithopter", "Nature's Claim"], Lands = Lands(CardSubtype.Forest, x + 1) };
        var bob = new Seat();
        var t = Build(alice, bob);
        var offered = new List<string>();
        t.Observe = p =>
        {
            if (p.ExpectedKinds.Contains(nameof(ChooseLibraryPickCommand)))
                lock (offered) offered.AddRange((p.Candidates ?? []).Select(c => c.Name));
        };
        var shuffles = 0;
        t.Facade.EventBus.Subscribe<Majik.Core.Events.LibraryShuffledEvent>(e =>
        {
            if (ReferenceEquals(e.Player, t.Alice) && t.Cast.Contains("Green Sun's Zenith")) Interlocked.Increment(ref shuffles);
        });
        await Play(t, alice, bob, 1, 0, new Step(true, "Green Sun's Zenith", () => true) { Xs = [x] });

        offered.Distinct().Should().BeEquivalentTo(found ? ["Grizzly Bears"] : Array.Empty<string>(),
            "only a green creature card with mana value X or less is found");
        shuffles.Should().BeGreaterThanOrEqualTo(2, "the search ends with a shuffle, then the spell is shuffled into the library");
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
    [InlineData(true, "Plains")]
    [InlineData(true, "Snow-Covered Island")]
    [InlineData(false, "Plains")]
    public async Task PathToExile_ExilesACreature_ItsControllerMaySearchForABasicLandTapped(bool search, string basic)
    {
        var alice = new Seat { Hand = ["Path to Exile"], Lands = [CardSubtype.Plains] };
        var bob = new Seat { Battlefield = ["Grizzly Bears", "Mind Stone"], LibraryTop = [basic, "Arid Mesa", "Ornithopter"], Picks = [basic], No = search ? [] : [""], DeclineSearch = !search };
        var t = Build(alice, bob);
        var targets = RecordTargetPrompts(t);
        var offered = new List<string>();
        var asked = new List<bool>();
        var t0 = t.Observe;
        t.Observe = p =>
        {
            t0?.Invoke(p);
            if (!p.ExpectedKinds.Contains(nameof(ChooseLibraryPickCommand))) return;
            lock (offered)
            {
                asked.Add(p.PlayerId == t.Bob.Id);
                offered.AddRange((p.Candidates ?? []).Select(c => c.Name));
            }
        };
        var shuffled = 0;
        t.Facade.EventBus.Subscribe<Majik.Core.Events.LibraryShuffledEvent>(e =>
        {
            if (ReferenceEquals(e.Player, t.Bob) && t.Cast.Contains("Path to Exile")) Interlocked.Increment(ref shuffled);
        });
        await Play(t, alice, bob, 1, 0, new Step(true, "Path to Exile", () => true) { Targets = ["Grizzly Bears"] });

        targets.Should().ContainSingle().Which.Should().Contain("Grizzly Bears").And.NotContain("Mind Stone", "it targets a creature");
        t.Find(t.Bob, "Grizzly Bears", ZoneType.Exile).Should().NotBeNull();
        var plains = t.Find(t.Bob, basic, ZoneType.Battlefield);
        if (search)
        {
            asked.Should().Equal([true], "its controller searches, not the caster");
            offered.Should().Contain(basic).And.NotContain("Arid Mesa", "a nonbasic land is not a basic land card")
                .And.NotContain("Ornithopter", "not a land card")
                .And.OnlyContain(n => n == basic || n == "Wastes", "every card offered is a basic land (CR 205.4c)");
            plains.Should().NotBeNull("its controller searched for a basic land card (by supertype, CR 205.4c)");
            ((Permanent)plains!).IsTapped.Should().BeTrue("it is put onto the battlefield tapped");
            shuffled.Should().BeGreaterThanOrEqualTo(1, "then its controller shuffles");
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
        var dealt = new List<int>();
        t.Facade.EventBus.Subscribe<Majik.Core.Domain.DomainEvents.DamageDealtEvent>(e => { if (e.TargetCard?.Name == "Hill Giant") lock (dealt) dealt.Add(e.Amount); });
        var steps = new List<Step>();
        if (landfall) steps.Add(new Step(true, "Mountain", () => true) { PlayLand = true });
        steps.Add(new Step(true, "Searing Blaze", () => !landfall || t.Alice.Zones.Battlefield.GetCards().Count(c => c.Name == "Mountain") == 3) { Targets = ["Bob", "Hill Giant"] });
        await Play(t, alice, bob, 1, 0, steps.ToArray());

        t.Bob.LifeTotal.Should().Be(20 - damage);
        dealt.Should().Equal([damage], "the creature is dealt the same amount");
        (t.Find(t.Bob, "Hill Giant", ZoneType.Graveyard) is not null).Should().Be(damage >= 3);
        offered.Should().HaveCount(2);
        offered[1].Should().Contain("Hill Giant").And.NotContain("Centaur Courser",
            "the creature must be controlled by the player (or planeswalker's controller) chosen first");
    }

    [Theory]
    [Validates("Searing Blaze", 1)]
    [Validates("Searing Blaze", 2)]
    [InlineData(false, 1)]
    [InlineData(true, 3)]
    public async Task SearingBlaze_DamagesAPlaneswalkerAndACreatureItsControllerControls(bool landfall, int damage)
    {
        var alice = new Seat { Hand = landfall ? ["Searing Blaze", "Mountain"] : ["Searing Blaze"], Battlefield = ["Centaur Courser"], Lands = Lands(CardSubtype.Mountain, 2) };
        var bob = new Seat { Battlefield = ["Hill Giant", Walker] };
        var t = Build(alice, bob);
        var offered = RecordTargetPrompts(t);
        var dealt = new List<(string, int)>();
        t.Facade.EventBus.Subscribe<Majik.Core.Domain.DomainEvents.DamageDealtEvent>(e =>
        {
            if (e.TargetCard is { } c) lock (dealt) dealt.Add((c.Name, e.Amount));
        });
        var steps = new List<Step>();
        if (landfall) steps.Add(new Step(true, "Mountain", () => true) { PlayLand = true });
        steps.Add(new Step(true, "Searing Blaze", () => !landfall || t.Alice.Zones.Battlefield.GetCards().Count(c => c.Name == "Mountain") == 3) { Targets = [Walker, "Hill Giant"] });
        await Play(t, alice, bob, 1, 0, steps.ToArray());

        dealt.Should().BeEquivalentTo([(Walker, damage), ("Hill Giant", damage)], "the planeswalker and the creature are each dealt the amount");
        t.Bob.LifeTotal.Should().Be(20, "the planeswalker was the target, not its controller");
        (t.Find(t.Bob, Walker, ZoneType.Graveyard) is not null).Should().Be(damage >= 3, "loyalty 3");
        offered.Should().HaveCount(2);
        offered[0].Should().Contain(Walker).And.NotContain("Hill Giant", "the first target is a player or planeswalker");
        offered[1].Should().Contain("Hill Giant").And.NotContain("Centaur Courser",
            "the creature must be controlled by that planeswalker's controller");
    }

    [Fact]
    [Validates("Searing Blaze", 2)]
    public async Task SearingBlaze_Landfall_CountsOnlyALandThatEnteredUnderHerControl()
    {
        // Bob plays a land on his turn; Alice casts Searing Blaze in it, with
        // no land of hers entering that turn: 1 damage each, not 3.
        var alice = new Seat { Hand = ["Searing Blaze"], Lands = Lands(CardSubtype.Mountain, 2) };
        var bob = new Seat { Hand = ["Mountain"], Battlefield = ["Hill Giant"] };
        var t = Build(alice, bob);
        await Play(t, alice, bob, 2, 0,
            new Step(false, "Mountain", () => t.Facade.ActivePlayerId == t.Bob.Id) { PlayLand = true },
            new Step(true, "Searing Blaze", () => t.Facade.ActivePlayerId == t.Bob.Id && t.Find(t.Bob, "Mountain", ZoneType.Battlefield) is not null) { Targets = ["Bob", "Hill Giant"] });

        t.Bob.LifeTotal.Should().Be(19, "a land entered under the opponent's control: no landfall");
        t.Find(t.Bob, "Hill Giant", ZoneType.Battlefield).Should().NotBeNull("1 damage to a 3/3");
    }

    // ---------------------------------------------------------------- "... and you gain N life" (#4002)

    [Fact]
    public Task LightningHelix_Characteristics_RedAndWhite_AnInstant() =>
        ProveCost("Lightning Helix", [CardSubtype.Mountain, CardSubtype.Plains],
            [[CardSubtype.Mountain, CardSubtype.Mountain], [CardSubtype.Plains, CardSubtype.Plains], [CardSubtype.Mountain]],
            instant: true, []);

    [Theory]
    [InlineData("Bob")]
    [InlineData("Hill Giant")]
    [InlineData(Walker)]
    public async Task LightningHelix_DealsThreeToAnyTarget_AndYouGainThreeLife(string target)
    {
        var alice = new Seat { Hand = ["Lightning Helix"], Lands = [CardSubtype.Mountain, CardSubtype.Plains] };
        var bob = new Seat { Battlefield = ["Hill Giant", Walker] };
        var t = Build(alice, bob);
        await Play(t, alice, bob, 1, 0, new Step(true, "Lightning Helix", () => true) { Targets = [target] });

        t.Alice.LifeTotal.Should().Be(23, "you gain 3 life (CR 119.3)");
        t.Bob.LifeTotal.Should().Be(target == "Bob" ? 17 : 20);
        if (target != "Bob")
            t.Find(t.Bob, target, ZoneType.Graveyard).Should().NotBeNull("3 damage destroys a 3/3 and removes 3 loyalty (CR 120.3)");
    }

    [Fact]
    public async Task LightningHelix_UnderSkullcrack_GainsNothing_AndStillDealsThree()
    {
        // A spare Plains: the payment for Skullcrack's {1} may use either colour.
        var alice = new Seat { Hand = ["Skullcrack", "Lightning Helix"], Lands = [CardSubtype.Mountain, CardSubtype.Mountain, CardSubtype.Mountain, CardSubtype.Plains, CardSubtype.Plains] };
        var bob = new Seat();
        var t = Build(alice, bob);
        await Play(t, alice, bob, 1, 0,
            new Step(true, "Skullcrack", () => true) { Targets = ["Bob"] },
            new Step(true, "Lightning Helix", () => t.Cast.Contains("Skullcrack") && t.Facade.LiveStack.Count == 0) { Targets = ["Bob"] });

        t.Bob.LifeTotal.Should().Be(14, "3 + 3 damage");
        t.Alice.LifeTotal.Should().Be(20, "players can't gain life this turn: the gain is stopped, not the damage (CR 119.7)");
    }

    [Fact]
    public async Task PharikasCure_ASibling_DealsTwoToACreature_AndYouGainTwoLife()
    {
        var alice = new Seat { Hand = ["Pharika's Cure"], Lands = [CardSubtype.Swamp, CardSubtype.Swamp] };
        var bob = new Seat { Battlefield = ["Grizzly Bears"] };
        var t = Build(alice, bob);
        await Play(t, alice, bob, 1, 0, new Step(true, "Pharika's Cure", () => true) { Targets = ["Grizzly Bears"] });

        t.Find(t.Bob, "Grizzly Bears", ZoneType.Graveyard).Should().NotBeNull();
        t.Alice.LifeTotal.Should().Be(22);
    }

    // ---------------------------------------------------------------- damage through the bus

    [Fact]
    public async Task LavaSpike_ItsDamageIsPrevented_ByAPreventionShield()
    {
        // Bandage: "Prevent the next 1 damage that would be dealt to any target this turn."
        var alice = new Seat { Hand = ["Bandage", "Lava Spike"], Lands = [CardSubtype.Plains, CardSubtype.Mountain] };
        var bob = new Seat();
        var t = Build(alice, bob);
        await Play(t, alice, bob, 1, 0,
            new Step(true, "Bandage", () => true) { Targets = ["Bob"] },
            new Step(true, "Lava Spike", () => t.Cast.Contains("Bandage") && t.Facade.LiveStack.Count == 0) { Targets = ["Bob"] });

        t.Bob.LifeTotal.Should().Be(18, "the shield prevents 1 of Lava Spike's 3 (CR 615)");
    }

    [Fact]
    public async Task LavaSpike_ItsDamage_GoesThroughTheBusOnce_WithItsCardAsTheSource()
    {
        var alice = new Seat { Hand = ["Lava Spike"], Lands = [CardSubtype.Mountain] };
        var bob = new Seat();
        var t = Build(alice, bob);
        var seen = new List<object>();
        t.Facade.Replacements.Register(new Majik.Core.Effects.LambdaReplacement<Majik.Core.Effects.DamageIntent>(
            applies: (intent, _) => { lock (seen) seen.Add(intent.Source); return false; },
            replace: (intent, _) => intent));
        await Play(t, alice, bob, 1, 0, new Step(true, "Lava Spike", () => true) { Targets = ["Bob"] });

        t.Bob.LifeTotal.Should().Be(17);
        seen.Should().ContainSingle("the damage is offered to the replacement effects once (#3991 must not add a second pass)")
            .Which.Should().BeAssignableTo<ICard>().Which.Name.Should().Be("Lava Spike", "the source of the damage is the spell (CR 120.2)");
    }

    [Fact(Skip = "#3892: protection prevents noncombat damage only once its standing prevention is on the bus")]
    public async Task BrotherhoodsEnd_ProtectionFromRed_PreventsItsDamage()
    {
        // Kor Firewalker: protection from red (CR 702.16e).
        var alice = new Seat { Hand = ["Brotherhood's End"], Lands = Lands(CardSubtype.Mountain, 3) };
        var bob = new Seat { Battlefield = ["Kor Firewalker", "Grizzly Bears"] };
        var t = Build(alice, bob);
        await Play(t, alice, bob, 1, 0, new Step(true, "Brotherhood's End", () => true));

        t.Find(t.Bob, "Grizzly Bears", ZoneType.Graveyard).Should().NotBeNull();
        t.Find(t.Bob, "Kor Firewalker", ZoneType.Battlefield).Should().NotBeNull("damage from a red source is prevented");
    }

    // ---------------------------------------------------------------- Skullcrack

    [Fact]
    [Validates("Skullcrack", 0)]
    public Task Skullcrack_Characteristics_OneAndRed_AnInstant() =>
        ProveSpellCharacteristics("Skullcrack", CardSubtype.Mountain, CardSubtype.Island, 2, instant: true, []);

    [Fact]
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
