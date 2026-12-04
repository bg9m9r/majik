using FluentAssertions;
using Majik.Bot.Combat;
using Majik.Bot.Evaluation;
using Majik.Bot.Tests.Helpers;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Players.Agents;
using Xunit;
using BlockerDeclaration = Majik.Core.Players.Agents.BlockerDeclaration;

namespace Majik.Bot.Tests;

/// <summary>
/// #4320 (from #4003): every block declaration the bot makes is one the engine
/// accepts (CR 509.1), for each kind of blocking restriction or requirement.
/// The bot's own pick, every candidate its block evaluator enumerates and a
/// deliberately illegal declaration (every blocker piled on the attacker) must
/// all come out of <see cref="LegalBlocks"/> passing the engine's
/// <see cref="CombatDeclarationRules.ValidateBlocks"/>.
/// </summary>
public class BotBlocksAreLegalTests
{
    private sealed record Board(Creature[] Attackers, Creature[] Blockers);

    private static Creature Make(BotTestScenario s, Majik.Core.Players.Player owner, string name, int p, int t, params string[] keywords)
    {
        var c = s.AddCreatureToBattlefield(owner, name, p, t);
        foreach (var k in keywords) c.AddAbility(new KeywordAbility(k));
        return c;
    }

    private static Board Build(BotTestScenario s, string[] attackerKeywords, params (int P, int T, string[] Kw)[] blockers) =>
        new([Make(s, s.Opponent, "Attacker", 2, 2, attackerKeywords)],
            blockers.Select((b, i) => Make(s, s.Self, $"Blocker{i}", b.P, b.T, b.Kw)).ToArray());

    private static readonly string[] None = [];

    // Boards where the bot's natural single-blocker pick (a creature that
    // survives the attacker) breaks a restriction or requirement.
    public static IEnumerable<object[]> Cases()
    {
        yield return ["menace", "Menace", new[] { (4, 4, None) }];
        yield return ["menace, two blockers", "Menace", new[] { (4, 4, None), (3, 3, None) }];
        yield return ["can't be blocked except by three", "CantBeBlockedExceptByMinBlockers", new[] { (4, 4, None), (3, 3, None), (3, 3, None) }];
        yield return ["flying", "Flying", new[] { (4, 4, None) }];
        yield return ["flying vs reach", "Flying", new[] { (4, 4, None), (4, 4, new[] { "Reach" }) }];
        yield return ["shadow", "Shadow", new[] { (4, 4, None) }];
        yield return ["blocker with shadow", "", new[] { (4, 4, new[] { "Shadow" }) }];
        yield return ["horsemanship", "Horsemanship", new[] { (4, 4, None) }];
        yield return ["fear", "Fear", new[] { (4, 4, None) }];
        yield return ["intimidate", "Intimidate", new[] { (4, 4, None) }];
        yield return ["skulk", "Skulk", new[] { (4, 4, None) }];
        yield return ["can block only flying", "", new[] { (4, 4, new[] { "CanBlockOnlyFlying" }) }];
        yield return ["can't block", "", new[] { (4, 4, new[] { "CantBlock" }) }];
        yield return ["can't block alone", "", new[] { (4, 4, new[] { "CantBlockAlone" }) }];
        yield return ["must be blocked by all able", "MustBeBlockedByAllAble", new[] { (1, 1, None), (1, 1, None) }];
        yield return ["lure, lone creature that can't block alone", "MustBeBlockedByAllAble", new[] { (4, 4, new[] { "CantBlockAlone" }) }];
        yield return ["menace and lure", "Menace,MustBeBlockedByAllAble", new[] { (1, 1, None), (1, 1, None), (1, 1, None) }];
    }

    [Theory, MemberData(nameof(Cases))]
    public void TheBotsBlocksAreLegal(string label, string attackerKeywords, (int P, int T, string[] Kw)[] blockers)
    {
        var s = new BotTestScenario();
        var kws = attackerKeywords.Split(',', StringSplitOptions.RemoveEmptyEntries);
        var board = Build(s, kws, blockers);
        var attackers = board.Attackers.Cast<Permanent>().ToList();
        var eligible = board.Blockers.Cast<Permanent>().ToList();

        void Legal(BlockPlan plan, string what) =>
            CombatDeclarationRules.ValidateBlocks(plan, attackers, eligible, null)
                .Should().BeNull($"{label}: {what} must be a legal declaration");

        var policy = new CombatPolicy(ArchetypeWeights.Default);
        Legal(policy.PickBlockers(s.Context, s.Self, board.Attackers, board.Blockers), "the policy's pick");

        foreach (var candidate in BlockCombatEval.EnumeratePlans(board.Attackers, board.Blockers))
            Legal(LegalBlocks.Ensure(candidate, attackers, eligible), "an enumerated candidate once settled");

        var pileOn = new BlockPlan(board.Blockers.Select(b => new BlockerDeclaration(b, board.Attackers[0])).ToList());
        Legal(LegalBlocks.Ensure(pileOn, attackers, eligible), "a pile-on once settled");
        foreach (var b in board.Blockers)
            Legal(LegalBlocks.Ensure(new BlockPlan([new BlockerDeclaration(b, board.Attackers[0])]), attackers, eligible),
                $"{b.Name} blocking alone once settled");
    }

    [Fact]
    public void AMenaceAttacker_IsNotBlockedByOneCreature_ButIsByTwo()
    {
        var s = new BotTestScenario();
        var board = Build(s, ["Menace"], (4, 4, None), (3, 3, None));
        var attackers = board.Attackers.Cast<Permanent>().ToList();
        var eligible = board.Blockers.Cast<Permanent>().ToList();
        var one = new BlockPlan([new BlockerDeclaration(board.Blockers[0], board.Attackers[0])]);
        LegalBlocks.Ensure(one, attackers, eligible).Blockers.Should().BeEmpty("one creature may not block menace (CR 702.110b)");
        var two = new BlockPlan(board.Blockers.Select(b => new BlockerDeclaration(b, board.Attackers[0])).ToList());
        LegalBlocks.Ensure(two, attackers, eligible).Blockers.Should().HaveCount(2, "a legal double block is kept");
    }
}
