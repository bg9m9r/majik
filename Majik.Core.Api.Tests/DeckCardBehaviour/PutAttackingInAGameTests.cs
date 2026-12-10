using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4431 — a creature put onto the battlefield attacking (CR 508.4) is in the
/// game's own combat: it can be blocked, deals combat damage, is an attacking
/// creature for other abilities, and never "attacked".
/// </summary>
public sealed class PutAttackingInAGameTests
{
    /// <summary>What combat looked like at the first priority prompt of the
    /// declare-blockers step, and what was on the battlefield afterwards.</summary>
    private sealed class Seen
    {
        public List<(string Name, bool Tapped)> Attacking { get; } = new();
        public List<string> AfterCombat { get; } = new();
        public List<string> StillAttacking { get; } = new();
        public int AttackEvents;
        private bool _blocks;
        private bool _after;

        public void Watch(LiveTable t)
        {
            t.Facade.EventBus.Subscribe<CreatureAttacksEvent>(_ => Interlocked.Increment(ref AttackEvents));
            t.Observe = p =>
            {
                if (!t.AliceTurn || !p.ExpectedKinds.Contains(nameof(PassPriorityCommand))) return;
                if (!_blocks && t.Facade.CurrentPhase == StepStateType.DeclareBlockers)
                {
                    _blocks = true;
                    Attacking.AddRange(CombatStatus.AttackingCreatures(t.Alice)
                        .Select(c => (c.Name, c.IsTapped)));
                }
                if (!_after && t.Facade.CurrentPhase == StepStateType.PostCombatMain && t.StackCount == 0)
                {
                    _after = true;
                    AfterCombat.AddRange(t.Alice.Zones.Battlefield.GetCards().Select(c => c.Name));
                    StillAttacking.AddRange(CombatStatus.AttackingCreatures(t.Alice).Select(c => c.Name));
                }
            };
        }
    }

    private static async Task<(LiveTable T, Seen Seen)> Attack(
        string[] battlefield, string attacker, string[]? bob = null, Action<LiveTable>? arrange = null)
    {
        var t = LiveTable.Create(new Seat(Battlefield: battlefield), new Seat(Battlefield: bob ?? []));
        t.Attack.Add(t.In(t.Alice, ZoneType.Battlefield, attacker).InstanceId);
        var seen = new Seen();
        seen.Watch(t);
        arrange?.Invoke(t);
        await t.RunAsync(_ => null, maxTurns: 1);
        t.Problems.Should().BeEmpty();
        return (t, seen);
    }

    private static IEnumerable<string> Names(LiveTable t, ZoneType zone) =>
        t.Alice.Zones.GetZone(zone).GetCards().Select(c => c.Name);

    // Hero of Bladehold (3/4) and two Soldiers. Its two triggers are ordered by
    // its controller (CR 603.3b): when battle cry resolves after the Soldiers
    // are attacking, each gets +1/+0 (CR 702.91a): 3 + 2 + 2. In the other
    // order they are not attacking yet: 3 + 1 + 1.
    [Theory]
    [InlineData(true, 13)]
    [InlineData(false, 15)]
    public async Task HeroOfBladehold_TokensAttackAndBattleCryPumpsThem(bool soldiersFirst, int bobLife)
    {
        var (t, seen) = await Attack(["Hero of Bladehold"], "Hero of Bladehold", arrange: t =>
            // Listed order is the order put on the stack: the last resolves first.
            t.OrderAnswer = p => new OrderTriggersCommand(p.TriggerOptions!
                .OrderBy(o => o.Text.Contains("Battle cry") == soldiersFirst ? 0 : 1)
                .Select(o => o.TriggerId).ToList()));

        seen.Attacking.Should().BeEquivalentTo(new[]
        {
            ("Hero of Bladehold", true), ("Soldier", true), ("Soldier", true),
        });
        t.Bob.LifeTotal.Should().Be(bobLife);
        seen.AttackEvents.Should().Be(1, "the Soldiers were never declared as attackers (CR 508.4)");
        seen.StillAttacking.Should().BeEmpty("combat is over (CR 511.3)");
        Names(t, ZoneType.Battlefield).Count(n => n == "Soldier").Should().Be(2);
    }

    // Voice of Victory (1/3), Mobilize 2 (CR 702.181): two tapped and attacking
    // Warriors, sacrificed at the next end step.
    [Fact]
    public async Task VoiceOfVictory_MobilizeTokensAttackAndAreSacrificedAtTheEndStep()
    {
        var (t, seen) = await Attack(["Voice of Victory"], "Voice of Victory");

        seen.Attacking.Should().BeEquivalentTo(new[]
        {
            ("Voice of Victory", true), ("Warrior", true), ("Warrior", true),
        });
        t.Bob.LifeTotal.Should().Be(17);
        seen.AfterCombat.Count(n => n == "Warrior").Should().Be(2, "they last until the end step");
        Names(t, ZoneType.Battlefield).Should().NotContain("Warrior");
    }

    // The Warrior that attacks can be blocked (CR 509.1): Grizzly Bears block
    // one, so Bob takes 1 (Voice) + 1 (the other Warrior).
    [Fact]
    public async Task ATokenPutAttackingCanBeBlocked()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Voice of Victory"]), new Seat(Battlefield: ["Grizzly Bears"]));
        t.Attack.Add(t.In(t.Alice, ZoneType.Battlefield, "Voice of Victory").InstanceId);
        var bears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        var blocked = false;
        t.Observe = _ =>
        {
            var warrior = t.Alice.Zones.Battlefield.GetCards().FirstOrDefault(c => c.Name == "Warrior");
            if (!blocked && warrior != null)
            {
                blocked = true;
                t.Blocks.Add((bears.InstanceId, warrior.InstanceId));
            }
        };
        await t.RunAsync(_ => null, maxTurns: 1);
        t.Problems.Should().BeEmpty();
        blocked.Should().BeTrue();
        t.Bob.LifeTotal.Should().Be(18);
        Names(t, ZoneType.Battlefield).Should().NotContain("Warrior");
    }

    // "Whenever you attack" (CR 508.1m, #3953): the declaration is announced
    // in a game, so these three put their tokens attacking.

    // Adeline (vigilance, power = creatures you control): one Human for the
    // one opponent, tapped and attacking. 2 (Adeline, with two creatures) + 1.
    [Fact]
    public async Task Adeline_WhenYouAttack_AHumanAttacksTheOpponent()
    {
        var (t, seen) = await Attack(["Adeline, Resplendent Cathar"], "Adeline, Resplendent Cathar");

        seen.Attacking.Should().BeEquivalentTo(new[]
        {
            ("Adeline, Resplendent Cathar", false), ("Human", true),
        });
        t.Bob.LifeTotal.Should().Be(17);
        seen.AttackEvents.Should().Be(1, "the Human was never declared as an attacker (CR 508.4)");
        Names(t, ZoneType.Battlefield).Count(n => n == "Human").Should().Be(1);
    }

    // Anim Pakal (1/2): a +1/+1 counter, then X Gnomes tapped and attacking,
    // X being its counters: one. 2 (Anim Pakal) + 1.
    [Fact]
    public async Task AnimPakal_WhenYouAttack_GetsACounterAndAGnomeAttacks()
    {
        var (t, seen) = await Attack(["Anim Pakal, Thousandth Moon"], "Anim Pakal, Thousandth Moon");

        seen.Attacking.Should().BeEquivalentTo(new[]
        {
            ("Anim Pakal, Thousandth Moon", true), ("Gnome", true),
        });
        t.Bob.LifeTotal.Should().Be(17);
        seen.AttackEvents.Should().Be(1, "the Gnome was never declared as an attacker (CR 508.4)");
    }

    // Warren Warleader (4/4), "choose one": a Rabbit tapped and attacking
    // (4 + 1), or attacking creatures get +1/+1 (5 and no Rabbit).
    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public async Task WarrenWarleader_WhenYouAttack_TheChosenModeHappens(int mode, bool rabbit)
    {
        var (t, seen) = await Attack(["Warren Warleader"], "Warren Warleader", arrange: t => t.ModeAnswer = mode);

        seen.Attacking.Select(a => a.Name).Should().BeEquivalentTo(
            rabbit ? new[] { "Warren Warleader", "Rabbit" } : new[] { "Warren Warleader" });
        if (rabbit) seen.Attacking.Should().Contain(("Rabbit", true));
        t.Bob.LifeTotal.Should().Be(15);
        seen.AttackEvents.Should().Be(1);
    }

    // Brimaz: "attacking", not "tapped and attacking": the Cat is untapped.
    [Fact]
    public async Task Brimaz_CatAttacksUntapped()
    {
        var (t, seen) = await Attack(["Brimaz, King of Oreskos"], "Brimaz, King of Oreskos");
        seen.Attacking.Should().Contain(("Cat Soldier", false));
        t.Bob.LifeTotal.Should().Be(16);
    }

    // Brimaz blocking creates a Cat that is blocking that creature (CR 509.4):
    // Brimaz 3 + Cat 1 damage kill the attacking Craw Wurm.
    [Fact]
    public async Task Brimaz_Blocking_CatBlocksTheSameAttacker()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Craw Wurm"]),
            new Seat(Battlefield: ["Brimaz, King of Oreskos"]));
        var wurm = t.In(t.Alice, ZoneType.Battlefield, "Craw Wurm");
        t.Attack.Add(wurm.InstanceId);
        t.Blocks.Add((t.In(t.Bob, ZoneType.Battlefield, "Brimaz, King of Oreskos").InstanceId, wurm.InstanceId));
        await t.RunAsync(_ => null, maxTurns: 1);
        t.Problems.Should().BeEmpty();
        // Craw Wurm 6/4: 3 from Brimaz and 1 from the Cat are lethal.
        Names(t, ZoneType.Graveyard).Should().Contain("Craw Wurm");
        t.Bob.LifeTotal.Should().Be(20);
    }

    /// <summary>One attack each: the card, the defender's life afterwards, and
    /// the token that must not be left after combat (null: it stays).</summary>
    [Theory]
    [InlineData("Hanweir Garrison", 16, null)]            // 2 + 1 + 1
    [InlineData("Geist of Saint Traft", 14, "Angel")]     // 2 + 4, exiled at end of combat
    [InlineData("Kari Zev, Skyship Raider", 17, "Ragavan")] // 1 + 2, exiled at end of combat
    [InlineData("Squee, Dubious Monarch", 17, null)]      // 2 + 1
    [InlineData("Dragonback Lancer", 16, null)]           // 3 + 1
    [InlineData("Dalkovan Packbeasts", 17, null)]         // 0 + 1 + 1 + 1
    [InlineData("Shock Brigade", 18, null)]               // 1 + 1
    [InlineData("Nightblade Brigade", 18, null)]          // 1 + 1
    public async Task Attacking_PutsItsTokensIntoCombat(string card, int bobLife, string? goneAfterCombat)
    {
        var (t, seen) = await Attack([card], card);
        seen.Attacking.Should().HaveCountGreaterThan(1, "the tokens attack beside it");
        t.Bob.LifeTotal.Should().Be(bobLife);
        if (goneAfterCombat != null) seen.AfterCombat.Should().NotContain(goneAfterCombat);
    }

    // Den of the Bugbear is built from its text: animated, it attacks and its
    // Goblin joins: 3 + 1.
    [Fact]
    public async Task DenOfTheBugbear_Animated_GoblinAttacks()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Mountain", "Mountain", "Mountain", "Mountain", "Den of the Bugbear"]), new Seat());
        var den = t.In(t.Alice, ZoneType.Battlefield, "Den of the Bugbear");
        t.Attack.Add(den.InstanceId);
        var seen = new Seen();
        seen.Watch(t);
        var animate = den.Abilities.OfType<Majik.Core.Abilities.ActivatedAbility>().Single();
        await t.RunAsync(t.InMain(() => new ActivateAbilityCommand(den.InstanceId, animate.Id)), maxTurns: 1);
        t.Problems.Should().BeEmpty();
        seen.Attacking.Should().Contain(("Goblin", true));
        t.Bob.LifeTotal.Should().Be(16);
    }

    // Dalkovan Encampment, built from its text: "Whenever you attack this turn"
    // — Memnite (1/1) attacks with two Warriors: 3. They are sacrificed.
    [Fact]
    public async Task DalkovanEncampment_WarriorsAttackAndAreSacrificed()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Dalkovan Encampment", "Plains", "Plains", "Plains", "Memnite"]), new Seat());
        var camp = t.In(t.Alice, ZoneType.Battlefield, "Dalkovan Encampment");
        t.Attack.Add(t.In(t.Alice, ZoneType.Battlefield, "Memnite").InstanceId);
        var seen = new Seen();
        seen.Watch(t);
        var grant = camp.Abilities.OfType<Majik.Core.Abilities.ActivatedAbility>().Single();
        await t.RunAsync(t.InMain(() => new ActivateAbilityCommand(camp.InstanceId, grant.Id)), maxTurns: 1);
        t.Problems.Should().BeEmpty();
        seen.Attacking.Count(a => a == ("Warrior", true)).Should().Be(2);
        t.Bob.LifeTotal.Should().Be(17);
        Names(t, ZoneType.Battlefield).Should().NotContain("Warrior");
    }

    // CR 508.4 — the controller chooses what each creature attacks: both Human
    // tokens attack Bob's planeswalker, the Garrison attacks Bob.
    [Fact]
    public async Task TheControllerChoosesWhatEachTokenAttacks()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Hanweir Garrison"]),
            new Seat(Battlefield: ["Karn, the Great Creator"]));
        t.Attack.Add(t.In(t.Alice, ZoneType.Battlefield, "Hanweir Garrison").InstanceId);
        var karn = (Permanent)t.In(t.Bob, ZoneType.Battlefield, "Karn, the Great Creator");
        var asked = new List<Guid>();
        t.ChoiceAnswer = p =>
        {
            if (p.ChoiceOptions?.Any(o => o.Id == karn.InstanceId) != true) return null;
            asked.Add(p.PlayerId);
            p.ChoiceOptions.Should().Contain(o => o.Id == t.Bob.Id);
            return new ChoiceCommand(p.ChoiceView!.Kind, new[] { karn.InstanceId });
        };
        var walker = (Planeswalker)karn;
        var loyalty = walker.Loyalty;
        await t.RunAsync(_ => null, maxTurns: 1);
        t.Problems.Should().BeEmpty();
        asked.Should().Equal(t.Alice.Id, t.Alice.Id);
        t.Bob.LifeTotal.Should().Be(18);
        walker.Loyalty.Should().Be(loyalty - 2);
    }

    // CR 511 — each combat phase has its own end of combat step: with an
    // additional combat, the Angel of the first one is exiled before the second.
    [Fact]
    public async Task ExileAtEndOfCombat_HappensInTheCombatThatMadeTheToken()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Geist of Saint Traft"]), new Seat());
        t.Attack.Add(t.In(t.Alice, ZoneType.Battlefield, "Geist of Saint Traft").InstanceId);
        var steps = new List<StepStateType>();
        var angelsAtSecondCombat = -1;
        var granted = false;
        t.Facade.EventBus.Subscribe<Majik.Core.Events.StepStartedEvent>(e =>
        {
            if (!t.AliceTurn) return;
            steps.Add(e.StepType);
            if (e.StepType == StepStateType.BeginningOfCombat && steps.Count(s => s == e.StepType) == 2)
                angelsAtSecondCombat = t.Alice.Zones.Battlefield.GetCards().Count(c => c.Name == "Angel");
        });
        t.Observe = _ =>
        {
            if (granted || !t.AliceTurn || t.Facade.CurrentPhase != StepStateType.DeclareBlockers) return;
            granted = true;
            Majik.Core.Game.AdditionalCombatRegistryProvider.Current.EnqueueAdditional();
        };
        await t.RunAsync(_ => null, maxTurns: 1);
        t.Problems.Should().BeEmpty();
        angelsAtSecondCombat.Should().Be(0);
        steps.Count(s => s == StepStateType.EndOfCombat).Should().Be(2, "one for each of the two combats");
    }

    // CR 511.3 — creatures stay in combat through the end of combat step and
    // leave it as the step ends: during Kari Zev's "exile at end of combat"
    // window Kari Zev is still attacking; in the main phase after, nothing is.
    [Fact]
    public async Task CreaturesStayInCombatUntilTheEndOfCombatStepEnds()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Kari Zev, Skyship Raider"]), new Seat());
        t.Attack.Add(t.In(t.Alice, ZoneType.Battlefield, "Kari Zev, Skyship Raider").InstanceId);
        List<string>? atEndOfCombat = null;
        List<string>? afterCombat = null;
        t.Observe = p =>
        {
            if (!t.AliceTurn || !p.ExpectedKinds.Contains(nameof(PassPriorityCommand))) return;
            var attacking = CombatStatus.AttackingCreatures(t.Alice).Select(c => c.Name).ToList();
            if (atEndOfCombat is null && t.Facade.CurrentPhase == StepStateType.EndOfCombat) atEndOfCombat = attacking;
            if (afterCombat is null && t.Facade.CurrentPhase == StepStateType.PostCombatMain) afterCombat = attacking;
        };
        await t.RunAsync(_ => null, maxTurns: 1);
        t.Problems.Should().BeEmpty();
        atEndOfCombat.Should().NotBeNull("the exile trigger gives priority in the end of combat step")
            .And.Contain("Kari Zev, Skyship Raider");
        afterCombat.Should().NotBeNull().And.BeEmpty();
    }
}
