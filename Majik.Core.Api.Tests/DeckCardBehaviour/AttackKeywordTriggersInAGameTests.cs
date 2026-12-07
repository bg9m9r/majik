using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4218 — attack triggers that read the attacking creatures (exalted, CR
/// 702.83; battle cry, CR 702.91; mentor, CR 702.134) read the game's own
/// combat (CR 508.1), so their bonus lands in a real game.
/// </summary>
public sealed class AttackKeywordTriggersInAGameTests
{
    private static async Task<LiveTable> AttackWith(string[] battlefield, params string[] attackers)
    {
        var t = LiveTable.Create(new Seat(Battlefield: battlefield), new Seat());
        foreach (var name in attackers)
            t.Attack.Add(t.In(t.Alice, ZoneType.Battlefield, name).InstanceId);
        await t.RunAsync(_ => null, maxTurns: 1);
        t.Problems.Should().BeEmpty();
        return t;
    }

    // Burn (#3827) / Yawgmoth (#3825): Noble Hierarch's exalted. Goblin Guide
    // (2/2) attacks alone and gets +1/+1: Bob takes 3.
    [Fact]
    public async Task GoblinGuide_AttackingAlone_WithNobleHierarch_Deals3()
    {
        var t = await AttackWith(new[] { "Goblin Guide", "Noble Hierarch" }, "Goblin Guide");
        t.Bob.LifeTotal.Should().Be(17, "exalted gives the lone attacker +1/+1 (CR 702.83a)");
    }

    // Exalted does nothing when two creatures attack (CR 702.83a "alone").
    [Fact]
    public async Task TwoAttackers_WithNobleHierarch_GetNoExalted()
    {
        var t = await AttackWith(new[] { "Goblin Guide", "Memnite", "Noble Hierarch" }, "Goblin Guide", "Memnite");
        t.Bob.LifeTotal.Should().Be(17, "Goblin Guide 2 + Memnite 1, no exalted");
    }

    // Signal Pest (0/1) and Memnite (1/1) attack: battle cry gives Memnite
    // +1/+0, so Memnite deals 2 and Signal Pest none.
    [Fact]
    public async Task SignalPest_AndMemnite_Attacking_MemniteDeals2()
    {
        var t = await AttackWith(new[] { "Signal Pest", "Memnite" }, "Signal Pest", "Memnite");
        t.Bob.LifeTotal.Should().Be(18, "battle cry gives each other attacker +1/+0 (CR 702.91a)");
    }

    // #4369 review — CR 702.134a: Legion Warboss (2/2) attacks with Memnite
    // (1/1) and its own Goblin token (1/1, haste, must attack). Mentor's
    // target pool is the game's attackers with lesser power, so one 1-power
    // attacker gets a +1/+1 counter: Bob takes 2 + 1 + 1 + 1 = 5.
    [Fact]
    public async Task LegionWarboss_Mentor_PutsACounterOnALesserPowerAttacker()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Legion Warboss", "Memnite"]), new Seat());
        t.Attack.Add(t.In(t.Alice, ZoneType.Battlefield, "Legion Warboss").InstanceId);
        t.Attack.Add(t.In(t.Alice, ZoneType.Battlefield, "Memnite").InstanceId);
        // The beginning-of-combat Goblin token must attack (CR 508.1d): add it
        // once it exists.
        t.Observe = _ =>
        {
            foreach (var token in t.Alice.Zones.Battlefield.GetCards().Where(c => c.Name.Contains("Goblin") && !t.Attack.Contains(c.InstanceId)))
                t.Attack.Add(token.InstanceId);
        };
        await t.RunAsync(_ => null, maxTurns: 1);
        t.Problems.Should().BeEmpty();
        var creatures = t.Alice.Zones.Battlefield.GetCards().OfType<Majik.Core.Cards.Creature>().ToList();
        creatures.Sum(c => c.Counters.Count(Majik.Core.Counters.CounterType.PlusOnePlusOne))
            .Should().Be(1, "mentor puts one +1/+1 counter on an attacker with lesser power");
        creatures.Single(c => c.Name == "Legion Warboss").Counters.Count(Majik.Core.Counters.CounterType.PlusOnePlusOne)
            .Should().Be(0, "Warboss's power is not less than its own");
        t.Bob.LifeTotal.Should().Be(15);
    }

    /// <summary>The inventory: each card's attack trigger, with Memnite (1/1)
    /// beside it, and Bob's life after the attack. Exalted cards stay home
    /// and Memnite attacks alone; battle cry cards attack with Memnite.</summary>
    [Theory]
    [InlineData("Cathedral of War", false, 18)]   // exalted on a land: Memnite 2
    [InlineData("Ignoble Hierarch", false, 18)]   // exalted: Memnite 2
    [InlineData("Noble Hierarch", false, 18)]     // exalted: Memnite 2
    [InlineData("Goblin Wardriver", true, 16)]    // battle cry: Wardriver 2 + Memnite 2
    [InlineData("Sanguine Evangelist", true, 16)] // battle cry: Evangelist 2 + Memnite 2
    public async Task AttackKeyword_GivesItsBonus(string card, bool attacks, int bobLife)
    {
        var t = attacks
            ? await AttackWith(new[] { card, "Memnite" }, card, "Memnite")
            : await AttackWith(new[] { card, "Memnite" }, "Memnite");
        t.Bob.LifeTotal.Should().Be(bobLife);
    }

    /// <summary>The most objects on the stack at any priority prompt of
    /// Alice's declare-attackers step: the attack triggers, before any
    /// resolves.</summary>
    private static async Task<(LiveTable T, int Triggers)> CountAttackTriggers(string[] battlefield, params string[] attackers)
    {
        var t = LiveTable.Create(new Seat(Battlefield: battlefield), new Seat());
        foreach (var name in attackers)
            t.Attack.Add(t.In(t.Alice, ZoneType.Battlefield, name).InstanceId);
        var most = 0;
        GameCommand? Watch(PromptDto p)
        {
            if (t.AliceTurn && t.Facade.CurrentPhase == StepStateType.DeclareAttackers) most = Math.Max(most, t.StackCount);
            return null;
        }
        await t.RunAsync(Watch, Watch, maxTurns: 1);
        t.Problems.Should().BeEmpty();
        return (t, most);
    }

    // #4245 review — each instance of exalted triggers once for a lone
    // attacker (CR 702.83b): three sources, three triggers, Memnite deals 4.
    [Fact]
    public async Task LoneAttacker_WithThreeExaltedSources_PutsThreeTriggersOnTheStack()
    {
        var (t, triggers) = await CountAttackTriggers(
            new[] { "Noble Hierarch", "Ignoble Hierarch", "Cathedral of War", "Memnite" }, "Memnite");
        triggers.Should().Be(3);
        t.Bob.LifeTotal.Should().Be(16, "Memnite 1/1 gets +1/+1 three times");
    }

    // #4245 review — with two creatures declared, exalted does not trigger at
    // all (CR 702.83a, 506.5).
    [Fact]
    public async Task TwoAttackers_WithExaltedSources_PutNoTriggerOnTheStack()
    {
        var (t, triggers) = await CountAttackTriggers(
            new[] { "Noble Hierarch", "Ignoble Hierarch", "Grizzly Bears", "Memnite" }, "Grizzly Bears", "Memnite");
        triggers.Should().Be(0);
        t.Bob.LifeTotal.Should().Be(17);
    }

    // #4245 review — "attacks alone" is decided at declaration (CR 506.5):
    // Goblin Guide and Memnite attack, Bob bolts Memnite at his first
    // priority in the declare-attackers step, and Goblin Guide, now the only
    // attacker, still gets no exalted bonus. Bob takes 2.
    [Fact]
    public async Task TwoDeclared_OneKilledInTheStep_TheOtherGetsNoExalted()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: new[] { "Noble Hierarch", "Goblin Guide", "Memnite" }),
            new Seat(Hand: new[] { "Lightning Bolt" }, Battlefield: new[] { "Mountain" }));
        var memnite = t.In(t.Alice, ZoneType.Battlefield, "Memnite");
        t.Attack.Add(t.In(t.Alice, ZoneType.Battlefield, "Goblin Guide").InstanceId);
        t.Attack.Add(memnite.InstanceId);
        var bolted = false;
        GameCommand? Bob(PromptDto p)
        {
            if (bolted || !t.AliceTurn || t.Facade.CurrentPhase != StepStateType.DeclareAttackers
                || !p.ExpectedKinds.Contains(nameof(PassPriorityCommand))) return null;
            bolted = true;
            t.PreferTargets.Clear();
            t.PreferTargets.Add(memnite.InstanceId);
            return LiveTable.Cast(t.In(t.Bob, ZoneType.Hand, "Lightning Bolt"));
        }
        await t.RunAsync(_ => null, Bob, maxTurns: 1);
        t.Problems.Should().BeEmpty();
        bolted.Should().BeTrue();
        t.Alice.Zones.Graveyard.GetCards().Select(c => c.Name).Should().Contain("Memnite");
        t.Bob.LifeTotal.Should().Be(18, "Goblin Guide did not attack alone, so exalted never triggered");
    }
}
