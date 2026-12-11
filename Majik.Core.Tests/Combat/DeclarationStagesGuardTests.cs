using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Combat.Declarations;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;
using Majik.TestSupport;
using Xunit;
using AttackerDeclaration = Majik.Core.Players.Agents.AttackerDeclaration;
using BlockerDeclaration = Majik.Core.Players.Agents.BlockerDeclaration;

namespace Majik.Core.Tests.Combat;

/// <summary>
/// #4607 — no declaration commits without passing the check and pay stages
/// (CR 508.1, 509.1). The stages are the rule's steps in order, the commit
/// refuses a proposal that skipped them, and nothing else puts a declared
/// attacker or blocker into a combat.
/// </summary>
[Trait("Category", "Guard")]
public sealed class DeclarationStagesGuardTests
{
    [Fact]
    public void TheStages_AreTheStepsOfTheRules_InOrder()
    {
        AttackDeclaring.Stages.Select(s => s.Rule).Should().Equal("508.1a", "508.1c", "508.1f", "508.1g", "508.1h", "508.1j");
        BlockDeclaring.Stages.Select(s => s.Rule).Should().Equal("509.1a", "509.1b", "509.1d", "509.1f");
    }

    [Theory]
    [InlineData(false, false, false)] // never checked
    [InlineData(true, true, false)]   // checked, a cost, not paid
    public void AnAttack_IsNotCommitted_UnlessCheckedAndPaid(bool isChecked, bool costs, bool paid)
    {
        using var game = new TestGame();
        var bears = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        var request = new AttackRequest(game.Alice, [bears], game.Game.Players);
        var proposal = new AttackProposal(request)
        {
            Declared = new CombatPlan([new AttackerDeclaration(bears, game.Bob)]),
            Checked = isChecked,
            Cost = costs ? ManaCost.Zero.AddGenericCost(2) : null,
            Paid = paid,
        };

        var commit = () => AttackDeclaring.Commit(proposal, null!, null!);

        commit.Should().Throw<InvalidOperationException>().WithMessage("*CR 508.1*");
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    public void ABlock_IsNotCommitted_UnlessCheckedAndPaid(bool isChecked, bool costs, bool paid)
    {
        using var game = new TestGame();
        var bears = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        var wall = (Permanent)game.Place(game.Bob, "Grizzly Bears");
        var proposal = new BlockProposal(new BlockRequest(game.Bob, [bears], [wall]))
        {
            Declared = new BlockPlan([new BlockerDeclaration(wall, bears)]),
            Checked = isChecked,
            Cost = costs ? ManaCost.Zero.AddGenericCost(2) : null,
            Paid = paid,
        };

        var commit = () => BlockDeclaring.Commit([proposal], null!, null!);

        commit.Should().Throw<InvalidOperationException>().WithMessage("*CR 509.1*");
    }

    [Fact]
    public void OnlyTheCommitStages_PutADeclarationIntoACombat()
    {
        // A call on a value (combat.DeclareAttackers), not the decision record
        // of the same name (new DeclareAttackers).
        var call = new Regex(@"\b[a-z_]\w*[?!]?\.Declare(Attackers|Blockers)\(");
        var root = RepoRoot();
        var callers = new[] { "Majik.Core", "Majik.Core.Api", "Majik.Bot", "Majik.Server" }
            .SelectMany(p => Directory.EnumerateFiles(Path.Combine(root, p), "*.cs", SearchOption.AllDirectories))
            .Where(f => call.IsMatch(File.ReadAllText(f)))
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'));

        callers.Should().BeEquivalentTo(
            "Majik.Core/Combat/Declarations/AttackDeclaring.cs",
            "Majik.Core/Combat/Declarations/BlockDeclaring.cs");
    }

    [Fact]
    public void Factories_DoNotWireTheirOwnBandingOrFlankingMechanics()
    {
        var factories = Path.Combine(RepoRoot(), "Majik.Core", "CardData", "Factories");
        var ownKeywordMechanic = new Regex(
            """KeywordName\s*=\s*(?:"Flanking"|(?:\w+\.)*Flanking\.Keyword)|\bBanding\.(?:Legal|AssignsIncomingDamage)\(""");
        Directory.EnumerateFiles(factories, "*.cs", SearchOption.AllDirectories)
            .Where(file => ownKeywordMechanic.IsMatch(File.ReadAllText(file)))
            .Select(Path.GetFileName)
            .Should().BeEmpty("CR 702.22 and 702.25 are combat rules shared by printed and granted abilities");
    }

    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
