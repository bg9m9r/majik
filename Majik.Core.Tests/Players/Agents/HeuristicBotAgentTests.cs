using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Xunit;
using Creature = Majik.Core.Cards.Creature;

public class HeuristicBotAgentTests
{
    private readonly Player _alice = new("Alice", 20);
    private readonly Player _bob = new("Bob", 20);

    [Fact]
    public async Task Priority_WithLandInHand_OwnMainPhase_PlaysLand()
    {
        var land = NamedCardFactory.Create("Mountain", _alice);
        land.SetZone(ZoneType.Hand);
        _alice.Zones.Hand.AddCard(land);

        var bot = new HeuristicBotAgent();
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice,
            1, StepStateType.PreCombatMain, new Majik.Core.Stack.Stack());

        var action = await bot.ChoosePriorityActionAsync(ctx);

        action.Should().BeOfType<PriorityAction.PlayLand>()
            .Which.Land.Should().BeSameAs(land);
    }

    [Fact]
    public async Task Priority_NoLand_Passes()
    {
        var bot = new HeuristicBotAgent();
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice,
            1, StepStateType.PreCombatMain, new Majik.Core.Stack.Stack());

        (await bot.ChoosePriorityActionAsync(ctx)).Should().Be(PriorityAction.Pass);
    }

    [Fact]
    public async Task Priority_LandDropSpent_Passes_EvenWithLandsInHand()
    {
        // Regression: the bot used to cycle through every land in hand each
        // turn even after its drop was spent, proposing each one to the loop,
        // which rejected each — flooding "rejected PlayLand" lines over a long
        // game (and timing out the fuzz harness). With LandPlayAvailable=false
        // (the engine's live land-drop truth) it offers no land at all.
        var l1 = NamedCardFactory.Create("Mountain", _alice);
        var l2 = NamedCardFactory.Create("Forest", _alice);
        foreach (var l in new[] { l1, l2 }) { l.SetZone(ZoneType.Hand); _alice.Zones.Hand.AddCard(l); }

        var bot = new HeuristicBotAgent();
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice,
            1, StepStateType.PreCombatMain, new Majik.Core.Stack.Stack(), landPlayAvailable: false);

        (await bot.ChoosePriorityActionAsync(ctx)).Should().Be(PriorityAction.Pass);
    }

    [Fact]
    public async Task Priority_OpponentTurn_Passes_EvenWithLand()
    {
        var land = NamedCardFactory.Create("Mountain", _alice);
        land.SetZone(ZoneType.Hand);
        _alice.Zones.Hand.AddCard(land);

        var bot = new HeuristicBotAgent();
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _bob,
            1, StepStateType.PreCombatMain, new Majik.Core.Stack.Stack());

        (await bot.ChoosePriorityActionAsync(ctx)).Should().Be(PriorityAction.Pass);
    }

    [Fact]
    public async Task DeclareAttackers_SwingsWithEveryEligibleCreature()
    {
        var b1 = new Creature("B1", "1G", 2, 2) { Owner = _alice, Controller = _alice };
        var b2 = new Creature("B2", "1G", 2, 2) { Owner = _alice, Controller = _alice };
        var bot = new HeuristicBotAgent();
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice,
            1, StepStateType.DeclareAttackers, new Majik.Core.Stack.Stack());

        var plan = await bot.DeclareAttackersAsync(ctx, new[] { b1, b2 });

        plan.Attackers.Should().HaveCount(2);
        plan.Attackers.Select(a => a.DefendingPlayerOrPlaneswalker).Should().AllBeEquivalentTo(_bob);
    }

    [Fact]
    public async Task DeclareBlockers_PrefersSafeAndKillsAttacker()
    {
        // Attacker 2/2. Blockers: 1/1 (suicide), 1/3 (safe but doesn't kill),
        // 4/4 (safe AND kills attacker). Smart heuristic prefers the
        // one-sided kill — 4/4.
        var attacker = new Creature("Atk", "1G", 2, 2) { Owner = _bob, Controller = _bob };
        var small = new Creature("Small", "G", 1, 1) { Owner = _alice, Controller = _alice };
        var safeNoKill = new Creature("SafeNoKill", "1G", 1, 3) { Owner = _alice, Controller = _alice };
        var bigger = new Creature("Big", "2G", 4, 4) { Owner = _alice, Controller = _alice };
        var bot = new HeuristicBotAgent();
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _bob,
            1, StepStateType.DeclareBlockers, new Majik.Core.Stack.Stack());

        var plan = await bot.DeclareBlockersAsync(ctx, new[] { attacker }, new[] { small, safeNoKill, bigger });

        plan.Blockers.Should().HaveCount(1);
        plan.Blockers[0].Blocker.Should().BeSameAs(bigger);
    }

    [Fact]
    public async Task DeclareBlockers_NoSafeKill_FallsBackToSafeBlock()
    {
        // Attacker 2/2. Only safe blocker is 1/3 (survives, doesn't kill).
        var attacker = new Creature("Atk", "1G", 2, 2) { Owner = _bob, Controller = _bob };
        var safeNoKill = new Creature("SafeNoKill", "1G", 1, 3) { Owner = _alice, Controller = _alice };
        var bot = new HeuristicBotAgent();
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _bob,
            1, StepStateType.DeclareBlockers, new Majik.Core.Stack.Stack());

        var plan = await bot.DeclareBlockersAsync(ctx, new[] { attacker }, new[] { safeNoKill });

        plan.Blockers.Should().HaveCount(1);
        plan.Blockers[0].Blocker.Should().BeSameAs(safeNoKill);
    }

    [Fact]
    public async Task DeclareBlockers_ChumpsWhenLethal()
    {
        // 20 incoming damage vs Alice at 5 life — must chump even though
        // bear dies for nothing.
        var huge = new Creature("Huge", "5G", 20, 20) { Owner = _bob, Controller = _bob };
        var bear = new Creature("Bear", "1G", 2, 2) { Owner = _alice, Controller = _alice };
        _alice.LifeTotal = 5;
        var bot = new HeuristicBotAgent();
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _bob,
            1, StepStateType.DeclareBlockers, new Majik.Core.Stack.Stack());

        var plan = await bot.DeclareBlockersAsync(ctx, new[] { huge }, new[] { bear });

        plan.Blockers.Should().HaveCount(1);
        plan.Blockers[0].Blocker.Should().BeSameAs(bear);
    }

    [Fact]
    public async Task DeclareBlockers_NoSafeBlocker_DoesNotBlock()
    {
        var huge = new Creature("Huge", "5G", 10, 10) { Owner = _bob, Controller = _bob };
        var bear = new Creature("Bear", "1G", 2, 2) { Owner = _alice, Controller = _alice };
        var bot = new HeuristicBotAgent();
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _bob,
            1, StepStateType.DeclareBlockers, new Majik.Core.Stack.Stack());

        var plan = await bot.DeclareBlockersAsync(ctx, new[] { huge }, new[] { bear });

        plan.Blockers.Should().BeEmpty();
    }

    private static Creature WithKeyword(Creature c, string keyword)
    {
        c.AddAbility(new Majik.Core.Abilities.KeywordAbility(keyword, c, c.Controller!));
        return c;
    }

    [Fact]
    public async Task DeclareBlockers_DeathtoucherKillsBigAttacker()
    {
        // 1/1 deathtouch can profitably block a 5/5 — sacrifice 1 CMC to
        // kill a 4 CMC creature. Bot prefers it over a 4/4 safe-kill.
        var atk = new Creature("Big", "3GG", 5, 5) { Owner = _bob, Controller = _bob };
        var dt = WithKeyword(new Creature("DT", "B", 1, 1) { Owner = _alice, Controller = _alice }, "Deathtouch");
        var safe = new Creature("Wall", "3", 4, 5) { Owner = _alice, Controller = _alice };
        var bot = new HeuristicBotAgent();
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _bob,
            1, StepStateType.DeclareBlockers, new Majik.Core.Stack.Stack());

        var plan = await bot.DeclareBlockersAsync(ctx, new[] { atk }, new[] { dt, safe });

        plan.Blockers.Should().HaveCount(1);
        plan.Blockers[0].Blocker.Should().BeSameAs(dt);
    }

    [Fact]
    public async Task DeclareBlockers_FirstStrikeAttacker_BlockerDoesNotTrade()
    {
        // Attacker first strike 2/2; blocker no FS 2/2. Attacker kills
        // blocker BEFORE blocker damages — not a trade. Bot should NOT
        // block (no benefit) unless lethal.
        var atk = WithKeyword(new Creature("FS", "1W", 2, 2) { Owner = _bob, Controller = _bob }, "First strike");
        var bear = new Creature("Bear", "1G", 2, 2) { Owner = _alice, Controller = _alice };
        var bot = new HeuristicBotAgent();
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _bob,
            1, StepStateType.DeclareBlockers, new Majik.Core.Stack.Stack());

        var plan = await bot.DeclareBlockersAsync(ctx, new[] { atk }, new[] { bear });

        plan.Blockers.Should().BeEmpty("first strike means bear dies before dealing damage — no trade");
    }

    [Fact]
    public async Task DeclareBlockers_Menace_GangBlocksWithTwo()
    {
        // Menace 3/3 — requires 2+ blockers. Two 2/2s gang up.
        var atk = WithKeyword(new Creature("MenaceCreature", "2R", 3, 3) { Owner = _bob, Controller = _bob }, "Menace");
        var b1 = new Creature("B1", "1W", 2, 2) { Owner = _alice, Controller = _alice };
        var b2 = new Creature("B2", "1W", 2, 2) { Owner = _alice, Controller = _alice };
        var bot = new HeuristicBotAgent();
        _alice.LifeTotal = 5; // make lethal so the gang is justified
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _bob,
            1, StepStateType.DeclareBlockers, new Majik.Core.Stack.Stack());

        var plan = await bot.DeclareBlockersAsync(ctx, new[] { atk }, new[] { b1, b2 });

        plan.Blockers.Should().HaveCount(2);
        plan.Blockers.Select(b => b.Attacker).Should().AllBeEquivalentTo(atk);
    }

    [Fact]
    public async Task DeclareBlockers_SortsByThreatScore_BigGetsBestBlocker()
    {
        // Two attackers: 5/5 tramplelifelink vs 2/2 vanilla. Best blocker
        // is a 5/5 safe-kill — should go on the 5/5, NOT the 2/2.
        var bigAtk = WithKeyword(WithKeyword(
            new Creature("Big", "3GG", 5, 5) { Owner = _bob, Controller = _bob },
            "Trample"), "Lifelink");
        var smallAtk = new Creature("Small", "1G", 2, 2) { Owner = _bob, Controller = _bob };
        var bigBlocker = new Creature("BigBlocker", "3WW", 5, 5) { Owner = _alice, Controller = _alice };
        var smallBlocker = new Creature("SmallBlocker", "1W", 2, 2) { Owner = _alice, Controller = _alice };
        var bot = new HeuristicBotAgent();
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _bob,
            1, StepStateType.DeclareBlockers, new Majik.Core.Stack.Stack());

        var plan = await bot.DeclareBlockersAsync(ctx, new[] { bigAtk, smallAtk }, new[] { bigBlocker, smallBlocker });

        plan.Blockers.Should().Contain(b => b.Blocker == bigBlocker && b.Attacker == bigAtk);
    }

    [Fact]
    public async Task ChooseTargets_PrefersBiggestThreat_ForCreatureRemoval()
    {
        // Opponent has 1/1 and 4/4 on battlefield. "target creature"
        // request lists both — bot should pick the 4/4.
        var small = new Creature("Small", "1", 1, 1) { Owner = _bob, Controller = _bob };
        var big = new Creature("Big", "3", 4, 4) { Owner = _bob, Controller = _bob };
        var bot = new HeuristicBotAgent();
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice,
            1, StepStateType.PreCombatMain, new Majik.Core.Stack.Stack());

        var req = new Majik.Core.Players.Agents.TargetRequest(
            "target creature", 1, 1, new object[] { small, big });

        var picked = await bot.ChooseTargetsAsync(ctx, req);

        picked.Should().HaveCount(1);
        picked[0].Should().BeSameAs(big);
    }

    [Fact]
    public async Task ChooseTargets_PrefersOpponent_WhenAnyTargetIncludesPlayers()
    {
        // "any target" with both players + a creature in candidates →
        // pick opponent at low life (lethal-face heuristic).
        _bob.LifeTotal = 3;
        var ourBear = new Creature("OurBear", "1G", 2, 2) { Owner = _alice, Controller = _alice };
        var bot = new HeuristicBotAgent();
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice,
            1, StepStateType.PreCombatMain, new Majik.Core.Stack.Stack());

        var req = new Majik.Core.Players.Agents.TargetRequest(
            "any target", 1, 1, new object[] { _alice, _bob, ourBear });

        var picked = await bot.ChooseTargetsAsync(ctx, req);

        picked.Should().HaveCount(1);
        picked[0].Should().BeSameAs(_bob);
    }

    [Fact]
    public async Task Priority_OpponentTurn_DeclareAttackers_CastsInstant()
    {
        // Bot has an Instant + Mountain. Opponent declaring attackers —
        // instant window. Bot should cast, not pass.
        var mountain = NamedCardFactory.Create("Mountain", _alice);
        mountain.SetZone(ZoneType.Battlefield);
        _alice.Zones.Battlefield.AddCard(mountain);
        var bolt = new Instant("Lightning Bolt", "R");
        bolt.SetOwner(_alice);
        bolt.SetZone(ZoneType.Hand);
        _alice.Zones.Hand.AddCard(bolt);

        var bot = new HeuristicBotAgent();
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _bob,
            1, StepStateType.DeclareAttackers, new Majik.Core.Stack.Stack());

        var action = await bot.ChoosePriorityActionAsync(ctx);

        action.Should().BeOfType<PriorityAction.CastSpell>()
            .Which.Card.Should().BeSameAs(bolt);
    }

    [Fact]
    public async Task Priority_OpponentTurn_UntapStep_PassesEvenWithInstant()
    {
        // Untap step has no reactive opportunity. Bot should pass.
        var mountain = NamedCardFactory.Create("Mountain", _alice);
        mountain.SetZone(ZoneType.Battlefield);
        _alice.Zones.Battlefield.AddCard(mountain);
        var bolt = new Instant("Lightning Bolt", "R");
        bolt.SetOwner(_alice);
        bolt.SetZone(ZoneType.Hand);
        _alice.Zones.Hand.AddCard(bolt);

        var bot = new HeuristicBotAgent();
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _bob,
            1, StepStateType.Untap, new Majik.Core.Stack.Stack());

        (await bot.ChoosePriorityActionAsync(ctx)).Should().Be(PriorityAction.Pass);
    }

    [Fact]
    public async Task Priority_OpponentTurn_SorceryInHand_DoesNotCast()
    {
        // Sorcery is sorcery-speed — even during opp's combat phase the
        // bot can't legally cast it. Should pass.
        var mountain = NamedCardFactory.Create("Mountain", _alice);
        mountain.SetZone(ZoneType.Battlefield);
        _alice.Zones.Battlefield.AddCard(mountain);
        var lavaSpike = new Sorcery("Lava Spike", "R");
        lavaSpike.SetOwner(_alice);
        lavaSpike.SetZone(ZoneType.Hand);
        _alice.Zones.Hand.AddCard(lavaSpike);

        var bot = new HeuristicBotAgent();
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _bob,
            1, StepStateType.DeclareAttackers, new Majik.Core.Stack.Stack());

        (await bot.ChoosePriorityActionAsync(ctx)).Should().Be(PriorityAction.Pass);
    }

    [Fact]
    public async Task DeclareAttackers_LethalReach_SwingsWithEverythingDespiteSuicidal()
    {
        // Alice attack power exceeds opp's life: race won. Swing with
        // everything even though each creature would die in combat — the
        // damage gets through before SBAs kill our attackers (and we win).
        _bob.LifeTotal = 3;
        var bear = new Creature("Bear", "1G", 2, 2) { Owner = _alice, Controller = _alice };
        var spirit = new Creature("Spirit", "U", 1, 1) { Owner = _alice, Controller = _alice };
        var wall = new Creature("Wall", "3", 4, 4) { Owner = _bob, Controller = _bob };
        _bob.Zones.Battlefield.AddCard(wall);
        wall.SetZone(ZoneType.Battlefield);

        var bot = new HeuristicBotAgent();
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice,
            1, StepStateType.DeclareAttackers, new Majik.Core.Stack.Stack());

        var plan = await bot.DeclareAttackersAsync(ctx, new[] { bear, spirit });

        plan.Attackers.Should().HaveCount(2, "reach lethal — race win overrides suicidal-attack guard");
    }

    [Fact]
    public async Task DeclareAttackers_SuicidalAttack_Skipped()
    {
        // Our 1/1 vs their 4/4 untapped. The 4/4 safely kills the 1/1.
        // Bot should not attack unless lethal-this-turn.
        var our1_1 = new Creature("Bear", "G", 1, 1) { Owner = _alice, Controller = _alice };
        var their4_4 = new Creature("Wall", "3", 4, 4) { Owner = _bob, Controller = _bob };
        _bob.Zones.Battlefield.AddCard(their4_4);
        their4_4.SetZone(ZoneType.Battlefield);

        var bot = new HeuristicBotAgent();
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice,
            1, StepStateType.DeclareAttackers, new Majik.Core.Stack.Stack());

        var plan = await bot.DeclareAttackersAsync(ctx, new[] { our1_1 });

        plan.Attackers.Should().BeEmpty("opp's 4/4 safely kills our 1/1 — no reason to attack");
    }

    [Fact]
    public async Task DeclareAttackers_FlyingUnblockable_AlwaysAttacks()
    {
        // Our 2/2 flier vs opp's 4/4 ground. Flier is unblockable —
        // attack even though it'd die to the 4/4 in a fight.
        var ourFlier = new Creature("Flier", "1U", 2, 2) { Owner = _alice, Controller = _alice };
        ourFlier.AddAbility(new Majik.Core.Abilities.KeywordAbility("Flying", ourFlier, _alice));
        var theirWall = new Creature("Wall", "3", 4, 4) { Owner = _bob, Controller = _bob };
        _bob.Zones.Battlefield.AddCard(theirWall);
        theirWall.SetZone(ZoneType.Battlefield);

        var bot = new HeuristicBotAgent();
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice,
            1, StepStateType.DeclareAttackers, new Majik.Core.Stack.Stack());

        var plan = await bot.DeclareAttackersAsync(ctx, new[] { ourFlier });

        plan.Attackers.Should().HaveCount(1);
    }

    [Fact]
    public async Task ChooseX_LethalFace_PicksOpponentLifeTotal()
    {
        // Opp at 5 life. Bot has 8 untapped lands (after printed {2}{R}{R}
        // = 4 generic accounted for elsewhere). Bot should pick X = opp
        // life (5) for exact lethal.
        for (var i = 0; i < 10; i++)
        {
            var mtn = NamedCardFactory.Create("Mountain", _alice);
            mtn.SetZone(ZoneType.Battlefield);
            _alice.Zones.Battlefield.AddCard(mtn);
        }
        _bob.LifeTotal = 5;
        var devilsPlay = new Instant("Devil's Play", "RR");
        devilsPlay.SetOwner(_alice);

        var bot = new HeuristicBotAgent();
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice,
            1, StepStateType.PreCombatMain, new Majik.Core.Stack.Stack());

        var x = await bot.ChooseXAsync(ctx, devilsPlay);
        x.Should().Be(5);
    }

    [Fact]
    public async Task ChooseX_NotLethalFace_PicksMaxAffordable()
    {
        // Opp at 20 life. Bot has 5 untapped lands. Pick X=5 (max
        // affordable above no-X-printed-cost).
        for (var i = 0; i < 5; i++)
        {
            var mtn = NamedCardFactory.Create("Mountain", _alice);
            mtn.SetZone(ZoneType.Battlefield);
            _alice.Zones.Battlefield.AddCard(mtn);
        }
        var fireball = new Instant("Fireball", "R");
        fireball.SetOwner(_alice);

        var bot = new HeuristicBotAgent();
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice,
            1, StepStateType.PreCombatMain, new Majik.Core.Stack.Stack());

        var x = await bot.ChooseXAsync(ctx, fireball);
        x.Should().Be(4); // 5 untapped - 1 generic printed
    }

    [Fact]
    public async Task ChooseX_UnderCostReducer_SubtractsEffectiveCost_PicksLargerX()
    {
        // CR 117.7 / 601.2f — a cost-reduction static (Goblin Electromancer:
        // "Instant and sorcery spells you cast cost {1} less") lowers the
        // GENERIC portion of the spell's non-X cost, so MORE mana is left for
        // {X}. The affordable-X math must subtract the EFFECTIVE (reduced) cost
        // — not the raw printed cost — or the bot under-spends on X.
        //
        // 6 untapped Mountains; X-spell printed {X}{2}{R} (non-X TotalValue 3).
        // Under Electromancer it pays {X}{1}{R} (non-X TotalValue 2), so X = 4.
        // Pre-fix (raw printed) the bot would pick X = 3.
        for (var i = 0; i < 6; i++)
        {
            var mtn = NamedCardFactory.Create("Mountain", _alice);
            mtn.SetZone(ZoneType.Battlefield);
            _alice.Zones.Battlefield.AddCard(mtn);
        }
        var electromancer = NamedCardFactory.Create("Goblin Electromancer", _alice);
        electromancer.SetZone(ZoneType.Battlefield);
        _alice.Zones.Battlefield.AddCard(electromancer);

        var xSpell = new Instant("Comet Storm Proxy", "2R"); // printed {X}{2}{R}
        xSpell.SetOwner(_alice);
        xSpell.SetController(_alice);

        var bot = new HeuristicBotAgent();
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice,
            1, StepStateType.PreCombatMain, new Majik.Core.Stack.Stack());

        var x = await bot.ChooseXAsync(ctx, xSpell);
        x.Should().Be(4); // 6 untapped - effective non-X cost {1}{R} (=2)
    }

    [Fact]
    public async Task ChooseMode_OppHasCreature_PrefersRemoval()
    {
        // Opp has a creature; modes include "Destroy target creature" vs
        // "Draw a card". Bot should pick destroy (removal).
        var bear = new Creature("Bear", "G", 2, 2) { Owner = _bob, Controller = _bob };
        _bob.Zones.Battlefield.AddCard(bear);
        bear.SetZone(ZoneType.Battlefield);

        var modes = new[] { "Draw a card.", "Destroy target creature." };
        var bot = new HeuristicBotAgent();
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice,
            1, StepStateType.PreCombatMain, new Majik.Core.Stack.Stack());

        var idx = await bot.ChooseModeAsync(ctx, modes);
        idx.Should().Be(1);
    }

    [Fact]
    public async Task ChooseMode_BoardLight_PrefersTokenCreation()
    {
        // Our battlefield empty; modes include "Create a creature token"
        // vs "Counter target spell". With empty board + no opp threats,
        // board-build wins.
        var modes = new[] { "Counter target spell.", "Create a 2/2 creature token." };
        var bot = new HeuristicBotAgent();
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice,
            1, StepStateType.PreCombatMain, new Majik.Core.Stack.Stack());

        var idx = await bot.ChooseModeAsync(ctx, modes);
        idx.Should().Be(1);
    }

    [Fact]
    public async Task ChooseTargets_BuffLabel_FlipsToCasterSide()
    {
        // "target creature you control" label flags as buff — bot should
        // pick ITS OWN biggest creature, not opponent's.
        var ourBig = new Creature("OurBig", "3G", 4, 4) { Owner = _alice, Controller = _alice };
        var theirBig = new Creature("TheirBig", "3G", 4, 4) { Owner = _bob, Controller = _bob };
        var bot = new HeuristicBotAgent();
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice,
            1, StepStateType.PreCombatMain, new Majik.Core.Stack.Stack());

        var req = new Majik.Core.Players.Agents.TargetRequest(
            "target creature you control", 1, 1, new object[] { ourBig, theirBig });

        var picked = await bot.ChooseTargetsAsync(ctx, req);

        picked.Should().HaveCount(1);
        picked[0].Should().BeSameAs(ourBig);
    }

    /// <summary>
    /// CR 601.2c — a spell whose required target doesn't exist can't be cast;
    /// the bot must not propose it (the engine would only rewind it — the
    /// full-game gate saw thousands of such rewinds: Ephemerate with no
    /// creature, Counterspell on an empty stack).
    /// </summary>
    [Fact]
    public async Task Priority_DoesNotCastASpellWithNoLegalTarget()
    {
        var mountain = NamedCardFactory.Create("Mountain", _alice);
        mountain.SetZone(ZoneType.Battlefield);
        _alice.Zones.Battlefield.AddCard(mountain);
        var pierce = new Instant("Lava Dart", "{R}") { Owner = _alice, Controller = _alice };
        pierce.SetZone(ZoneType.Hand);
        _alice.Zones.Hand.AddCard(pierce);

        var pool = new List<object>();
        var def = new SpellDefinition(
            Array.Empty<string>(), false,
            new[] { new TargetRequest("target spell", 1, 1, Array.Empty<object>(), CandidateGatherer: _ => pool) },
            _ => Array.Empty<Majik.Core.Abilities.IEffect>());
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice,
            1, StepStateType.PreCombatMain, new Majik.Core.Stack.Stack())
        {
            SpellDefinitions = (_, _) => def,
        };

        (await new HeuristicBotAgent().ChoosePriorityActionAsync(ctx))
            .Should().NotBeOfType<PriorityAction.CastSpell>("the stack is empty: nothing to target");

        pool.Add(new object());
        (await new HeuristicBotAgent().ChoosePriorityActionAsync(ctx))
            .Should().BeOfType<PriorityAction.CastSpell>().Which.Card.Should().BeSameAs(pierce);
    }

    /// <summary>
    /// CR 608.2 — an instant the cast dispatcher has no definition for would
    /// do nothing if cast; the bot does not start that cast. With a
    /// definition it does.
    /// </summary>
    [Fact]
    public async Task Priority_DoesNotCastAnInstantTheDispatcherCannotResolve()
    {
        var mountain = NamedCardFactory.Create("Mountain", _alice);
        mountain.SetZone(ZoneType.Battlefield);
        _alice.Zones.Battlefield.AddCard(mountain);
        var spell = new Instant("Unbound Instant", "{R}") { Owner = _alice, Controller = _alice };
        spell.SetZone(ZoneType.Hand);
        _alice.Zones.Hand.AddCard(spell);

        SpellDefinition? def = null;
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice,
            1, StepStateType.PreCombatMain, new Majik.Core.Stack.Stack())
        {
            SpellDefinitions = (_, _) => def,
        };

        (await new HeuristicBotAgent().ChoosePriorityActionAsync(ctx))
            .Should().NotBeOfType<PriorityAction.CastSpell>("the dispatcher has no definition for it");

        def = SpellDefinition.Vanilla(_ => Array.Empty<Majik.Core.Abilities.IEffect>());
        (await new HeuristicBotAgent().ChoosePriorityActionAsync(ctx))
            .Should().BeOfType<PriorityAction.CastSpell>().Which.Card.Should().BeSameAs(spell);
    }

    /// <summary>
    /// CR 106.1b / 601.2g — a {C} pip is paid only with colorless mana. With
    /// only Mountains the bot can't cast a {C} spell (the engine would rewind
    /// it at payment: Kozilek's Command, Glaring Fleshraker in the gate); with
    /// a colorless source it can.
    /// </summary>
    [Fact]
    public async Task Priority_DoesNotCastAColorlessPipSpell_WithoutAColorlessSource()
    {
        foreach (var _ in Enumerable.Range(0, 2))
        {
            var m = NamedCardFactory.Create("Mountain", _alice);
            m.SetZone(ZoneType.Battlefield); _alice.Zones.Battlefield.AddCard(m);
        }
        var spell = new Instant("Eldrazi Spark", "{1}{C}") { Owner = _alice, Controller = _alice };
        spell.SetZone(ZoneType.Hand); _alice.Zones.Hand.AddCard(spell);
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice,
            1, StepStateType.PreCombatMain, new Majik.Core.Stack.Stack());

        (await new HeuristicBotAgent().ChoosePriorityActionAsync(ctx))
            .Should().NotBeOfType<PriorityAction.CastSpell>("Mountains make red mana, not colorless");

        var wastes = NamedCardFactory.Create("Wastes", _alice);
        wastes.SetZone(ZoneType.Battlefield); _alice.Zones.Battlefield.AddCard(wastes);
        (await new HeuristicBotAgent().ChoosePriorityActionAsync(ctx))
            .Should().BeOfType<PriorityAction.CastSpell>().Which.Card.Should().BeSameAs(spell);
    }
}