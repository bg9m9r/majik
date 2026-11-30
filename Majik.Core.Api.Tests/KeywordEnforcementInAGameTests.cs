using FluentAssertions;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Zones;
using Xunit;
using Majik.Core.Api.Dtos;
using KE = Majik.Core.Abilities.KeywordEnforcement;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #3963 — real-game proofs for the keywords in
/// <see cref="Majik.Core.Abilities.KeywordEnforcement.Rows"/>: one test per
/// keyword (the guard requires it). Each plays a card whose keyword the
/// snapshot lists as proven and checks that the keyword's effect happens.
/// Proofs that live with their card's other tests: Prowess (Monastery
/// Swiftspear), Cycling (Street Wraith), Equip (Bonesplitter), Kicker
/// (Orim's Chant) and Spectacle (Skewer the Critics).
/// </summary>
public partial class FactorySpellsInAGameTests
{
    /// <summary>What the declare-blockers prompts offered Bob, and the
    /// attackers the declare-attackers prompt offered Alice.</summary>
    private sealed class CombatWatch(Table t)
    {
        public List<string> EligibleAttackers { get; } = new();
        /// <summary>"blocker>attacker" pairs Bob was offered.</summary>
        public List<string> BlocksOffered { get; } = new();
        /// <summary>attacker → fewest blockers.</summary>
        public Dictionary<string, int> MinBlockers { get; } = new();
        public bool BlockPromptSeen { get; private set; }

        private string NameOf(Guid id) =>
            t.Alice.Zones.Battlefield.GetCards().Concat(t.Bob.Zones.Battlefield.GetCards())
                .FirstOrDefault(c => c.InstanceId == id)?.Name ?? "?";

        public void Observe(PromptDto p)
        {
            lock (this)
            {
                if (p.PlayerId == t.Alice.Id && p.EligibleAttackerIds is { } attackers)
                    EligibleAttackers.AddRange(attackers.Select(NameOf));
                if (p.PlayerId == t.Bob.Id && p.BlockOptions is { } options)
                {
                    BlockPromptSeen = true;
                    BlocksOffered.AddRange(options.SelectMany(o => o.AttackerIds.Select(a => $"{NameOf(o.BlockerId)}>{NameOf(a)}")));
                    foreach (var rule in p.AttackerBlockRules ?? []) MinBlockers[NameOf(rule.AttackerId)] = rule.MinBlockers;
                }
            }
        }
    }

    private async Task<(Table T, CombatWatch Watch)> Attack(string attacker, string[] defenders, (string, string)[] blocks, string[]? aliceAlso = null)
    {
        var alice = new Seat { Battlefield = [attacker, .. aliceAlso ?? []], Attackers = [attacker] };
        var bob = new Seat { Battlefield = defenders, Blocks = blocks };
        var t = Build(alice, bob);
        var watch = new CombatWatch(t);
        t.Observe = watch.Observe;
        await Play(t, alice, bob, 1, 0);
        return (t, watch);
    }

    // ---- combat ----

    [Fact]
    [ProvesKeywordMechanism(KE.Combat, "Goblin Guide", "Haste")]
    public async Task GoblinGuide_CastThisTurn_AttacksAtOnce()
    {
        var alice = new Seat { Hand = ["Goblin Guide"], Lands = [CardSubtype.Mountain], Attackers = ["Goblin Guide"] };
        var bob = new Seat();
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0, new Step(true, "Goblin Guide", () => true));

        t.Bob.LifeTotal.Should().Be(18, "haste lets the Guide attack the turn it came under Alice's control (CR 702.10)");
    }

    [Fact]
    [ProvesKeywordMechanism(KE.Combat, "Spectral Sailor", "Flying")]
    public async Task SpectralSailor_CannotBeBlockedByGrizzlyBears()
    {
        var (t, watch) = await Attack("Spectral Sailor", ["Grizzly Bears"], [("Grizzly Bears", "Spectral Sailor")]);

        watch.BlockPromptSeen.Should().BeTrue();
        watch.BlocksOffered.Should().NotContain("Grizzly Bears>Spectral Sailor", "a creature without flying or reach cannot block it (CR 702.9b)");
        t.Bob.LifeTotal.Should().Be(19);
        t.Find(t.Bob, "Grizzly Bears", ZoneType.Battlefield).Should().NotBeNull();
    }

    [Fact]
    [ProvesKeywordMechanism(KE.Combat, "Giant Spider", "Reach")]
    public async Task GiantSpider_BlocksAFlyer()
    {
        var (t, watch) = await Attack("Spectral Sailor", ["Giant Spider"], [("Giant Spider", "Spectral Sailor")]);

        watch.BlocksOffered.Should().Contain("Giant Spider>Spectral Sailor", "reach blocks flying (CR 702.17b)");
        t.Find(t.Alice, "Spectral Sailor", ZoneType.Graveyard).Should().NotBeNull("the 2/4 Spider blocked and killed the 1/1 Sailor");
        t.Bob.LifeTotal.Should().Be(20);
    }

    [Fact]
    [ProvesKeywordMechanism(KE.Combat, "Thalia, Guardian of Thraben", "First strike")]
    public async Task Thalia_KillsABlockingBears_BeforeItStrikesBack()
    {
        var (t, _) = await Attack("Thalia, Guardian of Thraben", ["Grizzly Bears"], [("Grizzly Bears", "Thalia, Guardian of Thraben")]);

        t.Find(t.Bob, "Grizzly Bears", ZoneType.Graveyard).Should().NotBeNull();
        t.Find(t.Alice, "Thalia, Guardian of Thraben", ZoneType.Battlefield).Should().NotBeNull(
            "the 2/1 deals its damage first; the Bears die before they deal theirs (CR 702.7b, 510.4)");
    }

    [Fact]
    [ProvesKeywordMechanism(KE.Combat, "Mirran Crusader", "Double strike")]
    public async Task MirranCrusader_Unblocked_DealsDamageTwice()
    {
        var (t, _) = await Attack("Mirran Crusader", [], []);

        t.Bob.LifeTotal.Should().Be(16, "a 2/2 with double strike deals combat damage in both steps (CR 702.4b)");
    }

    [Fact]
    [ProvesKeywordMechanism(KE.Combat, "Questing Beast", "Deathtouch")]
    [ProvesKeywordMechanism(KE.Combat, "Questing Beast", "Vigilance")]
    public async Task QuestingBeast_KillsATougherBlocker_AndStaysUntapped()
    {
        var (t, _) = await Attack("Questing Beast", ["Giant Spider"], [("Giant Spider", "Questing Beast")]);

        t.Find(t.Bob, "Giant Spider", ZoneType.Graveyard).Should().NotBeNull("any damage from deathtouch is lethal (CR 702.2b, 704.5h)");
        var beast = (Permanent)t.Find(t.Alice, "Questing Beast", ZoneType.Battlefield)!;
        beast.IsTapped.Should().BeFalse("vigilance: attacking does not tap it (CR 702.20b)");
    }

    [Fact]
    [ProvesKeywordMechanism(KE.Combat, "Vault Skirge", "Lifelink")]
    public async Task VaultSkirge_Unblocked_GainsAliceLife()
    {
        var (t, _) = await Attack("Vault Skirge", [], []);

        t.Bob.LifeTotal.Should().Be(19);
        t.Alice.LifeTotal.Should().Be(21, "lifelink: its damage also gains its controller that much life (CR 702.15b)");
    }

    [Fact]
    [ProvesKeywordMechanism(KE.Combat, "Boggart Brute", "Menace")]
    public async Task BoggartBrute_IsBlockedOnlyByTwo()
    {
        var (t, watch) = await Attack("Boggart Brute", ["Grizzly Bears", "Memnite"],
            [("Grizzly Bears", "Boggart Brute"), ("Memnite", "Boggart Brute")]);

        watch.MinBlockers.Should().Contain("Boggart Brute", 2, "menace: it can't be blocked except by two or more creatures (CR 702.111b)");
        t.Bob.LifeTotal.Should().Be(20, "two creatures blocked it");
        t.Find(t.Bob, "Grizzly Bears", ZoneType.Graveyard).Should().NotBeNull("the 3/2 assigned lethal damage to the Bears");
    }

    [Fact]
    [ProvesKeywordMechanism(KE.Combat, "Wall of Omens", "Defender")]
    public async Task WallOfOmens_CannotAttack()
    {
        var (t, watch) = await Attack("Grizzly Bears", [], [], aliceAlso: ["Wall of Omens"]);

        watch.EligibleAttackers.Should().Contain("Grizzly Bears").And.NotContain("Wall of Omens", "defender: it can't attack (CR 702.3b)");
        t.Bob.LifeTotal.Should().Be(18);
    }

    [Fact]
    [ProvesKeywordMechanism(KE.Combat, "Glistener Elf", "Infect")]
    public async Task GlistenerElf_DealsPoison_NotLifeLoss()
    {
        var (t, _) = await Attack("Glistener Elf", [], []);

        t.Bob.PoisonCounters.Should().Be(1, "infect: damage to a player gives poison counters (CR 702.90b)");
        t.Bob.LifeTotal.Should().Be(20);
    }

    [Fact]
    [ProvesKeywordMechanism(KE.Combat, "Primeval Titan", "Trample")]
    public async Task PrimevalTitan_BlockedByBears_TramplesOver()
    {
        var (t, _) = await Attack("Primeval Titan", ["Grizzly Bears"], [("Grizzly Bears", "Primeval Titan")]);

        t.Find(t.Bob, "Grizzly Bears", ZoneType.Graveyard).Should().NotBeNull();
        t.Bob.LifeTotal.Should().Be(16, "trample: damage beyond lethal to the blocker goes to Bob (CR 702.19b)");
    }

    [Fact]
    [ProvesKeywordMechanism(KE.Combat, "Boggart Ram-Gang", "Wither")]
    public async Task BoggartRamGang_BlockedBySpider_GivesMinusCounters()
    {
        var (t, _) = await Attack("Boggart Ram-Gang", ["Giant Spider"], [("Giant Spider", "Boggart Ram-Gang")]);

        var spider = (Permanent)t.Find(t.Bob, "Giant Spider", ZoneType.Battlefield)!;
        spider.Counters.Count(Majik.Core.Counters.CounterType.MinusOneMinusOne).Should().Be(3,
            "wither: its damage to a creature is dealt as -1/-1 counters (CR 702.80b)");
    }

    [Fact]
    [ProvesKeywordMechanism(KE.Combat, "Severed Legion", "Fear")]
    public async Task SeveredLegion_CannotBeBlockedByGreenBears()
    {
        var (t, watch) = await Attack("Severed Legion", ["Grizzly Bears"], [("Grizzly Bears", "Severed Legion")]);

        watch.BlockPromptSeen.Should().BeTrue();
        watch.BlocksOffered.Should().NotContain("Grizzly Bears>Severed Legion", "fear: only artifact or black creatures block it (CR 702.36b)");
        t.Bob.LifeTotal.Should().Be(18);
    }

    [Fact]
    [ProvesKeywordMechanism(KE.Combat, "River Boa", "Islandwalk")]
    public async Task RiverBoa_IsUnblockable_WhileBobControlsAnIsland()
    {
        var (t, watch) = await Attack("River Boa", ["Grizzly Bears", "Island"], [("Grizzly Bears", "River Boa")]);

        watch.BlockPromptSeen.Should().BeTrue();
        watch.BlocksOffered.Should().NotContain("Grizzly Bears>River Boa", "islandwalk: unblockable while Bob controls an Island (CR 702.14c)");
        t.Bob.LifeTotal.Should().Be(18);
    }

    [Fact]
    [ProvesKeywordMechanism(KE.Combat, "Street Wraith", "Swampwalk")]
    public async Task StreetWraith_IsUnblockable_WhileBobControlsASwamp()
    {
        var (t, watch) = await Attack("Street Wraith", ["Grizzly Bears", "Swamp"], [("Grizzly Bears", "Street Wraith")]);

        watch.BlockPromptSeen.Should().BeTrue();
        watch.BlocksOffered.Should().NotContain("Grizzly Bears>Street Wraith", "swampwalk: unblockable while Bob controls a Swamp (CR 702.14c)");
        t.Bob.LifeTotal.Should().Be(17);
    }

    [Fact]
    public async Task RiverBoa_IsBlocked_WhenBobControlsNoIsland()
    {
        var (t, watch) = await Attack("River Boa", ["Grizzly Bears"], [("Grizzly Bears", "River Boa")]);

        watch.BlocksOffered.Should().Contain("Grizzly Bears>River Boa");
        t.Bob.LifeTotal.Should().Be(20);
    }

    [Fact]
    [ProvesKeywordMechanism(KE.Combat, "Dauthi Voidwalker", "Shadow")]
    public async Task DauthiVoidwalker_CannotBeBlockedByACreatureWithoutShadow()
    {
        var (t, watch) = await Attack("Dauthi Voidwalker", ["Grizzly Bears"], [("Grizzly Bears", "Dauthi Voidwalker")]);

        watch.BlockPromptSeen.Should().BeTrue();
        watch.BlocksOffered.Should().NotContain("Grizzly Bears>Dauthi Voidwalker", "shadow: only creatures with shadow block it (CR 702.28b)");
        t.Bob.LifeTotal.Should().Be(17);
    }

    [Fact]
    [ProvesKeywordMechanism(KE.Combat, "Darksteel Citadel", "Indestructible")]
    public async Task DarksteelCitadel_SurvivesSmashToSmithereens()
    {
        var alice = new Seat { Hand = ["Smash to Smithereens"], Lands = Lands(CardSubtype.Mountain, 2) };
        var bob = new Seat { Battlefield = ["Darksteel Citadel"] };
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0, new Step(true, "Smash to Smithereens", () => true) { Targets = ["Darksteel Citadel"] });

        t.Find(t.Alice, "Smash to Smithereens", ZoneType.Graveyard).Should().NotBeNull("it resolved");
        t.Find(t.Bob, "Darksteel Citadel", ZoneType.Battlefield).Should().NotBeNull("indestructible: destroy does not move it (CR 702.12b)");
    }

    // ---- keyword triggers ----

    [Fact]
    [ProvesKeywordMechanism(KE.BinderTrigger, "Strangleroot Geist", "Undying")]
    public async Task StranglerootGeist_Bolted_ReturnsWithACounter()
    {
        var t = await BoltOwn("Strangleroot Geist");

        var geist = (Permanent)t.Find(t.Alice, "Strangleroot Geist", ZoneType.Battlefield)!;
        geist.Should().NotBeNull();
        geist.Counters.Count(Majik.Core.Counters.CounterType.PlusOnePlusOne).Should().Be(1, "undying returns it with a +1/+1 counter (CR 702.93a)");
    }

    [Fact]
    [ProvesKeywordMechanism(KE.BinderTrigger, "Kitchen Finks", "Persist")]
    public async Task KitchenFinks_Bolted_ReturnsWithAMinusCounter()
    {
        var t = await BoltOwn("Kitchen Finks");

        var finks = (Permanent)t.Find(t.Alice, "Kitchen Finks", ZoneType.Battlefield)!;
        finks.Should().NotBeNull();
        finks.Counters.Count(Majik.Core.Counters.CounterType.MinusOneMinusOne).Should().Be(1, "persist returns it with a -1/-1 counter (CR 702.79a)");
        t.Alice.LifeTotal.Should().Be(22, "it entered again: its enters trigger gained Alice 2");
    }

    private async Task<Table> BoltOwn(string creature)
    {
        var alice = new Seat { Hand = ["Lightning Bolt"], Battlefield = [creature], Lands = [CardSubtype.Mountain] };
        var bob = new Seat();
        var t = Build(alice, bob);
        await Play(t, alice, bob, 1, 0, new Step(true, "Lightning Bolt", () => true) { Targets = [creature] });
        t.Find(t.Alice, "Lightning Bolt", ZoneType.Graveyard).Should().NotBeNull();
        return t;
    }

    [Fact]
    [ProvesKeywordMechanism(KE.BinderTrigger, "Mulldrifter", "Evoke")]
    public async Task Mulldrifter_Evoked_DrawsTwo_AndIsSacrificed()
    {
        var alice = new Seat { Hand = ["Mulldrifter"], Lands = Lands(CardSubtype.Island, 3) };
        var bob = new Seat();
        var t = Build(alice, bob);
        int? library = null;
        t.Observe = _ => library ??= t.Alice.Zones.Library.GetCards().Count();

        await Play(t, alice, bob, 1, 0, new Step(true, "Mulldrifter", () => true) { OptionKind = "Evoke" });

        t.Find(t.Alice, "Mulldrifter", ZoneType.Graveyard).Should().NotBeNull("evoke: it is sacrificed as it enters (CR 702.74a)");
        t.Alice.Zones.Library.GetCards().Count().Should().Be(library - 2, "its enters trigger still drew two (Alice was on the play: no draw step)");
    }

    [Fact]
    [ProvesKeywordMechanism(KE.BinderTrigger, "Arcbound Ravager", "Modular")]
    public async Task ArcboundRavager_EntersWithACounter_AndMovesItWhenItDies()
    {
        var alice = new Seat { Hand = ["Arcbound Ravager", "Lightning Bolt"], Battlefield = ["Memnite"], Lands = [CardSubtype.Plains, CardSubtype.Plains, CardSubtype.Mountain] };
        var bob = new Seat();
        var t = Build(alice, bob);
        var countersOnEntry = -1;
        t.Observe = p =>
        {
            if (countersOnEntry < 0 && t.Find(t.Alice, "Arcbound Ravager", ZoneType.Battlefield) is Permanent r)
                countersOnEntry = r.Counters.Count(Majik.Core.Counters.CounterType.PlusOnePlusOne);
        };

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Arcbound Ravager", () => true),
            new Step(true, "Lightning Bolt", () => t.Find(t.Alice, "Arcbound Ravager", ZoneType.Battlefield) is not null)
                { Targets = ["Arcbound Ravager", "Memnite"] });

        countersOnEntry.Should().Be(1, "Modular 1: it enters with a +1/+1 counter (CR 702.43a)");
        t.Find(t.Alice, "Arcbound Ravager", ZoneType.Graveyard).Should().NotBeNull();
        ((Permanent)t.Find(t.Alice, "Memnite", ZoneType.Battlefield)!).Counters.Count(Majik.Core.Counters.CounterType.PlusOnePlusOne)
            .Should().Be(1, "when it dies, its counters move to target artifact creature (CR 702.43a)");
    }

    [Fact]
    [ProvesKeywordMechanism(KE.BinderTrigger, "Ulamog's Crusher", "Annihilator")]
    public async Task UlamogsCrusher_Attacks_BobSacrificesTwo()
    {
        var (t, _) = await Attack("Ulamog's Crusher", ["Memnite", "Ornithopter", "Grizzly Bears"], []);

        t.Bob.Zones.Battlefield.GetCards().Count(c => !c.HasType(Majik.Core.Cards.Types.CardType.Land)).Should().Be(1,
            "Annihilator 2: Bob sacrificed two of his three permanents (CR 702.86a)");
        t.Bob.Zones.Graveyard.GetCards().Should().HaveCount(2);
    }

    [Fact]
    [ProvesKeywordMechanism(KE.BinderTrigger, "Bloodbraid Elf", "Cascade")]
    public async Task BloodbraidElf_CascadesIntoLightningBolt()
    {
        var alice = new Seat
        {
            Hand = ["Bloodbraid Elf"], LibraryTop = ["Lightning Bolt"],
            Lands = [CardSubtype.Mountain, CardSubtype.Mountain, CardSubtype.Forest, CardSubtype.Forest],
        };
        var bob = new Seat();
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0, new Step(true, "Bloodbraid Elf", () => true) { Targets = ["Bob"] });

        t.Bob.LifeTotal.Should().Be(17, "cascade cast the Bolt from the library without paying its cost (CR 702.85a)");
        t.Find(t.Alice, "Lightning Bolt", ZoneType.Graveyard).Should().NotBeNull();
        t.Find(t.Alice, "Bloodbraid Elf", ZoneType.Battlefield).Should().NotBeNull();
    }

    // ---- cost reduction ----

    [Fact]
    [ProvesKeywordMechanism(KE.CostReduction, "Frogmite", "Affinity")]
    public async Task Frogmite_WithFourArtifacts_CostsNothing()
    {
        var alice = new Seat { Hand = ["Frogmite"], Battlefield = ["Memnite", "Memnite", "Ornithopter", "Ornithopter"] };
        var bob = new Seat();
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0, new Step(true, "Frogmite", () => true));

        t.Find(t.Alice, "Frogmite", ZoneType.Battlefield).Should().NotBeNull(
            "affinity for artifacts: {4} less one per artifact, with no land (CR 702.41a)");
    }

    [Fact]
    [ProvesKeywordMechanism(KE.CostReduction, "Thought Monitor", "Affinity")]
    public async Task ThoughtMonitor_WithFourArtifacts_CostsThree()
    {
        var alice = new Seat { Hand = ["Thought Monitor"], Battlefield = ["Memnite", "Memnite", "Ornithopter", "Ornithopter"], Lands = Lands(CardSubtype.Island, 4), AutoPay = true };
        var bob = new Seat();
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0, new Step(true, "Thought Monitor", () => true));

        t.Find(t.Alice, "Thought Monitor", ZoneType.Battlefield).Should().NotBeNull();
        t.Alice.Zones.Battlefield.GetCards().OfType<Land>().Count(l => l.IsTapped).Should().Be(3,
            "{6}{U} less four for four artifacts is {2}{U} (CR 702.41a), reduced once");
    }

    // ---- cast options ----

    [Fact]
    [ProvesKeywordMechanism(KE.CastOption, "Faithless Looting", "Flashback")]
    public async Task FaithlessLooting_IsCastFromTheGraveyard_ThenExiled()
    {
        var alice = new Seat { Graveyard = ["Faithless Looting"], Lands = Lands(CardSubtype.Mountain, 3) };
        var bob = new Seat();
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Faithless Looting", () => true) { From = ZoneType.Graveyard, OptionKind = "Flashback" });

        t.Cast.Should().Contain("Faithless Looting");
        t.Find(t.Alice, "Faithless Looting", ZoneType.Exile).Should().NotBeNull("flashback exiles it as it leaves the stack (CR 702.34a)");
    }

    [Fact]
    [ProvesKeywordMechanism(KE.CastOption, "Crashing Footfalls", "Suspend")]
    public async Task CrashingFootfalls_IsSuspended_AndCastWhenTheLastTimeCounterIsRemoved()
    {
        var alice = new Seat { Hand = ["Crashing Footfalls"], Lands = [CardSubtype.Forest] };
        var bob = new Seat();
        var t = Build(alice, bob);
        var footfalls = (Card)t.Find(t.Alice, "Crashing Footfalls", ZoneType.Hand)!;
        int? countersWhenExiled = null;
        t.Observe = _ => { if (countersWhenExiled is null && footfalls.Zone == ZoneType.Exile) countersWhenExiled = footfalls.SuspendTimeCounters; };

        // Suspend 4—{G}: exiled on turn 1 with 4 time counters; one is removed
        // at each of Alice's upkeeps (turns 3, 5, 7, 9) and the last removal
        // casts it (CR 702.62a).
        await Play(t, alice, bob, 9, 0, new Step(true, "Crashing Footfalls", () => true) { OptionKind = "Suspend" });

        countersWhenExiled.Should().Be(4);
        t.Alice.Zones.Battlefield.GetCards().Count(c => c.Name == "Rhino").Should().Be(2, "it was cast and made two Rhinos");
    }

    // ---- targeting, timing, protection ----

    [Fact]
    [ProvesKeywordMechanism(KE.Targeting, "Slippery Bogle", "Hexproof")]
    public async Task SlipperyBogle_IsNotOfferedToAnOpponentsBolt()
    {
        var alice = new Seat { Hand = ["Lightning Bolt"], Lands = [CardSubtype.Mountain] };
        var bob = new Seat { Battlefield = ["Slippery Bogle", "Grizzly Bears"] };
        var t = Build(alice, bob);
        var offered = new List<string>();
        t.Observe = p => { if (p.Candidates is { } c && p.PlayerId == t.Alice.Id) lock (offered) offered.AddRange(c.Select(x => x.Name)); };

        await Play(t, alice, bob, 1, 0, new Step(true, "Lightning Bolt", () => true) { Targets = ["Grizzly Bears"] });

        offered.Should().Contain("Grizzly Bears").And.NotContain("Slippery Bogle", "hexproof: an opponent's spell cannot target it (CR 702.11b)");
        t.Find(t.Bob, "Slippery Bogle", ZoneType.Battlefield).Should().NotBeNull();
    }

    [Fact]
    [ProvesKeywordMechanism(KE.Timing, "Orcish Bowmasters", "Flash")]
    [Validates("Orcish Bowmasters", 1)]
    public async Task OrcishBowmasters_IsCastOnTheOpponentsTurn()
    {
        var alice = new Seat { Hand = ["Orcish Bowmasters"], Lands = Lands(CardSubtype.Swamp, 2) };
        var bob = new Seat();
        var t = Build(alice, bob);

        // Slot 0: Alice takes turn 1, Bob turn 2.
        await Play(t, alice, bob, 2, 0,
            new Step(true, "Orcish Bowmasters", () => t.Facade.CurrentTurn == 2) { Targets = ["Bob"] });

        t.Cast.Should().Contain("Orcish Bowmasters", "flash lets a creature be cast on an opponent's turn (CR 702.8a)");
        t.Find(t.Alice, "Orcish Bowmasters", ZoneType.Battlefield).Should().NotBeNull();
    }

    [Fact]
    [ProvesKeywordMechanism(KE.ProtectionRule, "Kor Firewalker", "Protection from red")]
    [Validates("Kor Firewalker", 1)]
    public async Task KorFirewalker_IsNotOfferedToARedBolt()
    {
        var alice = new Seat { Hand = ["Lightning Bolt"], Lands = [CardSubtype.Mountain] };
        var bob = new Seat { Battlefield = ["Kor Firewalker", "Grizzly Bears"] };
        var t = Build(alice, bob);
        var offered = new List<string>();
        t.Observe = p => { if (p.Candidates is { } c && p.PlayerId == t.Alice.Id) lock (offered) offered.AddRange(c.Select(x => x.Name)); };

        await Play(t, alice, bob, 1, 0, new Step(true, "Lightning Bolt", () => true) { Targets = ["Grizzly Bears"] });

        offered.Should().Contain("Grizzly Bears").And.NotContain("Kor Firewalker",
            "protection from red: a red spell cannot target it (CR 702.16b)");
        t.Find(t.Bob, "Kor Firewalker", ZoneType.Battlefield).Should().NotBeNull();
    }
}
