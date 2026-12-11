using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Decisions;
using Majik.Core.Players.Agents;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Combat;

/// <summary>
/// #4125 — CR 510.1, 702.19b: over random boards and random answers from
/// both players (legal and illegal), the damage dealt is always a legal
/// assignment. Every creature that deals combat damage assigns exactly its
/// power, none of it negative. A blocked attacker without trample assigns
/// nothing to the player. A trampler reaches the player only once every
/// blocker has lethal across the whole step. A blocker's damage goes only
/// to the attackers it blocks. An unconditional legal answer is used as
/// given. The players are asked only when they have a choice. The assignment reads the creatures
/// before any damage, so dealing it afterwards does not change it.
/// </summary>
public class CombatDamageAssignmentPropertyTests
{
    private readonly TestGame _game = new();
    private const int Boards = 500;

    private static Creature Make(TestGame game, Player p, string name, System.Random rng, bool attacker)
    {
        var c = new Creature(name, "{1}", rng.Next(0, 7), rng.Next(1, 7));
        c.SetOwner(p);
        c.SetController(p);
        if (attacker && rng.Next(100) < 30) c.AddAbility(new KeywordAbility("Trample", c, p));
        if (rng.Next(100) < 15) c.AddAbility(new KeywordAbility("Deathtouch", c, p));
        if (rng.Next(100) < 20) c.MarkDamage(rng.Next(0, c.Toughness));
        game.Place(p, c);
        return c;
    }

    /// <summary>A random answer: the default, a random division summing to
    /// the total (legal unless trample's lethal rule breaks it), or junk.</summary>
    private static IReadOnlyList<int> RandomAnswer(CombatDamageChoice choice, System.Random rng)
    {
        var n = choice.Recipients.Count;
        switch (rng.Next(4))
        {
            case 0: return CombatDamageAssignment.DefaultDivision(choice);
            case 1: return Enumerable.Range(0, n + 1).Select(_ => rng.Next(-2, 5)).ToList(); // wrong shape
            case 2: return Enumerable.Range(0, n).Select(_ => rng.Next(-1, 4)).ToList();     // wrong sum or negative
            default:
                var d = new int[n];
                for (var k = 0; k < choice.Total; k++) d[rng.Next(n)]++;
                return d;
        }
    }

    private sealed class Dividing(CombatDamageChooser answer) : StubAgent, IPlayerAgent
    {
        public Task<IReadOnlyList<int>> ChooseCombatDamageAssignmentAsync(
            Majik.Core.Game.GameContext? ctx, CombatDamageChoice choice, CancellationToken ct = default) => answer(choice, ct);
    }

    [Fact]
    public async Task AnyAnswer_DealsALegalAssignment()
    {
        var rng = new System.Random(4125);
        var asked = 0;
        for (var board = 0; board < Boards; board++)
        {
            using var game = new TestGame();
            var alice = game.Alice;
            var bob = game.Bob;
            var attackers = new List<CombatDamageAssignment.AttackingCreature>();
            var shared = rng.Next(100) < 20 ? Make(game, bob, "Shared", rng, attacker: false) : null;
            for (var i = 0; i < rng.Next(1, 4); i++)
            {
                var a = Make(game, alice, $"A{i}", rng, attacker: true);
                var blockers = Enumerable.Range(0, rng.Next(0, 4)).Select(j => (Permanent)Make(game, bob, $"B{i}{j}", rng, attacker: false)).ToList();
                // A blocker blocking two or more attackers (CR 510.1d).
                if (shared is not null && rng.Next(2) == 0) blockers.Add(shared);
                attackers.Add(new CombatDamageAssignment.AttackingCreature(a, bob, blockers, blockers.Count > 0));
            }

            var answers = new List<(CombatDamageChoice Choice, IReadOnlyList<int> Answer)>();
            Task<IReadOnlyList<int>> Chooser(CombatDamageChoice choice, CancellationToken _)
            {
                (CombatDamageAssignment.HasChoice(choice) || choice.KeepsStepLegal is not null)
                    .Should().BeTrue($"board {board}: the offer is a choice or a final confirmation");
                var answer = RandomAnswer(choice, rng);
                answers.Add((choice, answer));
                return Task.FromResult(answer);
            }

            // As combat asks: through the channel, which judges the answer.
            var channelled = CombatDamageAssignment.Asking(
                AgentDecisions.Of(new Dividing(Chooser)), c => ((Permanent)c.Source).Controller!, view: null);

            var assigned = await CombatDamageAssignment.AssignAsync(attackers, _ => true, channelled, channelled);
            asked += answers.Count;

            foreach (var a in attackers)
            {
                var power = Math.Max(0, a.Attacker.GetEffectivePower());
                var mine = assigned.Where(d => ReferenceEquals(d.Source, a.Attacker)).ToList();
                mine.Should().OnlyContain(d => d.Amount > 0);
                var trample = CombatAbilities.HasTrample(a.Attacker);
                if (!a.WasBlocked || a.Blockers.Count > 0 || trample)
                    mine.Sum(d => d.Amount).Should().Be(power, $"board {board}: {a.Attacker.Name} assigns all its damage (CR 510.1)");
                if (a.WasBlocked)
                    mine.Should().OnlyContain(d => a.Blockers.Any(x => ReferenceEquals(x, d.Target)) || (trample && d.Target is Player),
                        $"board {board}: a blocked creature's damage goes to its blockers (CR 510.1c), past them only with trample");
                if (a.WasBlocked && trample && mine.Any(d => d.Target is Player))
                {
                    foreach (var b in a.Blockers)
                    {
                        var incoming = assigned.Where(d => ReferenceEquals(d.Target, b)).ToList();
                        var lethal = b.MarkedDamage + incoming.Sum(d => d.Amount) >= b.GetEffectiveToughness()
                            || incoming.Any(d => CombatAbilities.HasDeathtouch(d.Source));
                        lethal.Should().BeTrue($"board {board}: the whole step assigns lethal to each blocker (CR 702.19b)");
                    }
                }
            }

            foreach (var b in attackers.SelectMany(a => a.Blockers).Distinct())
            {
                var mine = assigned.Where(d => ReferenceEquals(d.Source, b)).ToList();
                mine.Sum(d => d.Amount).Should().Be(Math.Max(0, b.GetEffectivePower()),
                    $"board {board}: blocker {b.Name} assigns all its power (CR 510.1d)");
                mine.Should().OnlyContain(d => attackers.Any(a => ReferenceEquals(a.Attacker, d.Target) && a.Blockers.Contains(b)),
                    $"board {board}: blocker {b.Name} damages only what it blocks");
            }

            // An unconditional legal answer is used as given on boards
            // where no choice was reopened by the whole-step check.
            if (answers.All(x => x.Choice.PromptNote is null))
            {
                foreach (var (choice, answer) in answers.Where(x => CombatDamageAssignment.IsLegal(x.Choice, x.Answer)))
                {
                    for (var i = 0; i < choice.Recipients.Count; i++)
                    {
                        assigned.Where(d => ReferenceEquals(d.Source, choice.Source) && ReferenceEquals(d.Target, choice.Recipients[i].Target))
                            .Sum(d => d.Amount).Should().Be(answer[i], $"board {board}: the chosen division is dealt");
                    }
                }
            }

            // Dealing the damage afterwards does not change what was assigned.
            var before = assigned.Select(d => (d.Source, d.Target, d.Amount)).ToList();
            foreach (var d in assigned)
                if (d.Target is Permanent t) t.Counters.Add(Majik.Core.Counters.CounterType.MinusOneMinusOne, d.Amount);
            assigned.Select(d => (d.Source, d.Target, d.Amount)).Should().Equal(before);
        }
        asked.Should().BeGreaterThan(100, "the boards exercise real choices");
    }

    /// <summary>CR 510.1d — a blocker blocking two attackers divides its
    /// damage as the defending player chooses. No card in the pool lets a
    /// creature block two attackers yet, so this is a unit test: a 3/3
    /// blocking two 2/2s, Bob assigns 1 and 2.</summary>
    [Fact]
    public async Task ABlocker_BlockingTwoAttackers_DividesAsTheDefendingPlayerChooses()
    {
        var alice = _game.Alice;
        var bob = _game.Bob;
        Creature Vanilla(Player p, string name, int power, int toughness)
        {
            var c = new Creature(name, "{1}", power, toughness);
            c.SetOwner(p);
            c.SetController(p);
            _game.Place(p, c);
            return c;
        }
        var a1 = Vanilla(alice, "A1", 2, 2);
        var a2 = Vanilla(alice, "A2", 2, 2);
        var wall = Vanilla(bob, "Wall", 3, 3);
        var attackers = new[]
        {
            new CombatDamageAssignment.AttackingCreature(a1, bob, new[] { (Permanent)wall }, true),
            new CombatDamageAssignment.AttackingCreature(a2, bob, new[] { (Permanent)wall }, true),
        };
        CombatDamageChoice? asked = null;

        var assigned = await CombatDamageAssignment.AssignAsync(attackers, _ => true,
            attackingPlayerChooses: null,
            defendingPlayerChooses: (choice, _) => { asked = choice; return Task.FromResult<IReadOnlyList<int>>(new[] { 1, 2 }); });

        asked.Should().NotBeNull();
        asked!.Source.Should().BeSameAs(wall);
        asked.Recipients.Select(r => r.Target).Should().Equal(a1, a2);
        asked.Recipients.Select(r => r.Lethal).Should().Equal(2, 2);
        assigned.Where(d => ReferenceEquals(d.Source, wall)).Select(d => (d.Target, d.Amount)).Should().Equal(((object)a1, 1), ((object)a2, 2));
        assigned.Where(d => ReferenceEquals(d.Target, wall)).Sum(d => d.Amount).Should().Be(4, "each attacker deals 2 to its lone blocker");
    }

    private Creature Vanilla(Player p, string name, int power, int toughness, params string[] keywords)
    {
        var c = new Creature(name, "{1}", power, toughness);
        c.SetOwner(p);
        c.SetController(p);
        foreach (var k in keywords) c.AddAbility(new KeywordAbility(k, c, p));
        _game.Place(p, c);
        return c;
    }

    private static Task<IReadOnlyList<AssignedCombatDamage>> Default(params CombatDamageAssignment.AttackingCreature[] attackers) =>
        CombatDamageAssignment.AssignAsync(attackers, _ => true);

    /// <summary>CR 702.19d — a trampler whose blockers are all gone assigns
    /// all its damage to the player it attacks.</summary>
    [Fact]
    public async Task Trample_AllBlockersGone_AllToThePlayer()
    {
        var alice = _game.Alice;
        var bob = _game.Bob;
        var a = Vanilla(alice, "Trampler", 4, 4, "Trample");
        var gone = Vanilla(bob, "Gone", 1, 1);
        _game.Place(bob, gone, ZoneType.Graveyard);

        var assigned = await Default(new CombatDamageAssignment.AttackingCreature(a, bob, new[] { (Permanent)gone }, true));

        assigned.Should().ContainSingle().Which.Should().Be(new AssignedCombatDamage(a, bob, 4));
    }

    /// <summary>CR 509.1h, 510.1c — blocked without trample, no blocker
    /// left: no combat damage.</summary>
    [Fact]
    public async Task NoTrample_AllBlockersGone_NoDamage()
    {
        var alice = _game.Alice;
        var bob = _game.Bob;
        var a = Vanilla(alice, "Bear", 2, 2);
        var gone = Vanilla(bob, "Gone", 1, 1);
        _game.Place(bob, gone, ZoneType.Graveyard);

        var assigned = await Default(new CombatDamageAssignment.AttackingCreature(a, bob, new[] { (Permanent)gone }, true));

        assigned.Should().BeEmpty();
    }

    /// <summary>CR 702.19b — damage already marked counts toward lethal: a
    /// 4/4 trampler blocked by a 3/3 with 2 damage marked assigns 1 to it
    /// by default, 3 to the player.</summary>
    [Fact]
    public async Task Trample_MarkedDamage_CountsTowardLethal()
    {
        var alice = _game.Alice;
        var bob = _game.Bob;
        var a = Vanilla(alice, "Trampler", 4, 4, "Trample");
        var giant = Vanilla(bob, "Giant", 3, 3);
        giant.MarkDamage(2);

        CombatDamageAssignment.Lethal(a, giant).Should().Be(1);
        var assigned = await Default(new CombatDamageAssignment.AttackingCreature(a, bob, new[] { (Permanent)giant }, true));

        assigned.Where(d => ReferenceEquals(d.Source, a)).Should().Equal(new AssignedCombatDamage(a, giant, 1), new AssignedCombatDamage(a, bob, 3));
    }

    /// <summary>CR 702.19b, 702.2c — deathtouch and trample: 1 is lethal, so
    /// a 4-power deathtouch trampler blocked by a 2/2 assigns 1 to it by
    /// default and 3 to the player; 1 and 3 is a legal answer, 0 and 4 is
    /// not.</summary>
    [Fact]
    public async Task DeathtouchTrample_OneIsLethal()
    {
        var alice = _game.Alice;
        var bob = _game.Bob;
        var a = Vanilla(alice, "Viper", 4, 2, "Deathtouch", "Trample");
        var bear = Vanilla(bob, "Bear", 2, 2);
        CombatDamageChoice? asked = null;

        var assigned = await CombatDamageAssignment.AssignAsync(
            new[] { new CombatDamageAssignment.AttackingCreature(a, bob, new[] { (Permanent)bear }, true) }, _ => true,
            attackingPlayerChooses: (choice, _) => { asked = choice; return Task.FromResult<IReadOnlyList<int>>(new[] { 1, 3 }); });

        asked!.Recipients.Select(r => r.Lethal).Should().Equal(1, null);
        CombatDamageAssignment.IsLegal(asked, new[] { 0, 4 }).Should().BeFalse();
        assigned.Where(d => ReferenceEquals(d.Source, a)).Should().Equal(new AssignedCombatDamage(a, bear, 1), new AssignedCombatDamage(a, bob, 3));
    }

    /// <summary>CR 702.2c — deathtouch makes 1 lethal; 0 when the creature
    /// already has lethal damage marked.</summary>
    [Fact]
    public void Lethal_Deathtouch_IsOne()
    {
        var alice = _game.Alice;
        var bob = _game.Bob;
        var dt = Vanilla(alice, "Deathtoucher", 2, 2, "Deathtouch");
        var big = Vanilla(bob, "Big", 5, 5);

        CombatDamageAssignment.Lethal(dt, big).Should().Be(1);
        big.MarkDamage(5);
        CombatDamageAssignment.Lethal(dt, big).Should().Be(0);
    }

    /// <summary>CR 702.19e — the attacked planeswalker has left: a trampler
    /// does not reach its controller. With no blocker left it deals nothing;
    /// with a blocker, all of it goes to the blocker.</summary>
    [Fact]
    public async Task Trample_AttackedPlaneswalkerGone_NothingReachesThePlayer()
    {
        var alice = _game.Alice;
        var bob = _game.Bob;
        var a = Vanilla(alice, "Trampler", 4, 4, "Trample");
        var pw = new Planeswalker("Jace", "2UU", startingLoyalty: 4) { Owner = bob, Controller = bob };
        _game.Place(bob, pw, ZoneType.Graveyard);
        var gone = Vanilla(bob, "Gone", 1, 1);
        _game.Place(bob, gone, ZoneType.Graveyard);
        var memnite = Vanilla(bob, "Memnite", 1, 1);

        (await Default(new CombatDamageAssignment.AttackingCreature(a, pw, new[] { (Permanent)gone }, true)))
            .Should().BeEmpty("no blocker and no planeswalker left");
        (await Default(new CombatDamageAssignment.AttackingCreature(a, pw, new[] { (Permanent)memnite }, true)))
            .Where(d => ReferenceEquals(d.Source, a)).Should().Equal(new AssignedCombatDamage(a, memnite, 4));
    }

    [Fact]
    public void DefaultDivision_IsAlwaysLegal()
    {
        var rng = new System.Random(41251);
        var p = _game.Alice;
        for (var i = 0; i < 2000; i++)
        {
            var n = rng.Next(1, 5);
            var trample = rng.Next(2) == 0;
            var recipients = Enumerable.Range(0, n).Select(_ => new CombatDamageRecipient(new object(), rng.Next(0, 6))).ToList();
            if (trample) recipients.Add(new CombatDamageRecipient(p, null));
            var choice = new CombatDamageChoice(null!, rng.Next(0, 12), recipients, trample);
            CombatDamageAssignment.IsLegal(choice, CombatDamageAssignment.DefaultDivision(choice)).Should().BeTrue();
        }
    }
}
