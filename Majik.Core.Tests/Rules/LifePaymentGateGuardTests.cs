using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Players;
using Majik.Core.Rules;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Rules;

/// <summary>
/// #3925 — CR 119.4: a player can pay N life exactly when their life total is
/// N or more. Every life-payment gate asks <see cref="LifePayment.CanPay"/>.
/// The guard fails when engine code compares a life total itself, unless the
/// file is listed here as a comparison that is not a payment.
/// </summary>
[Trait("Category", "Guard")]
public sealed class LifePaymentGateGuardTests
{
    [Theory]
    [InlineData(20, 2, true)]
    [InlineData(2, 2, true)]   // equal to the life total: allowed (CR 119.4)
    [InlineData(1, 1, true)]
    [InlineData(1, 2, false)]
    [InlineData(0, 1, false)]
    [InlineData(0, 0, true)]   // paying 0 life is always possible
    [InlineData(-3, 0, true)]
    public void CanPay_IsLifeAtLeastTheAmount(int life, int amount, bool canPay)
    {
        var p = new TestGame(alice: new(Life: life)).Alice;
        LifePayment.CanPay(p, amount).Should().Be(canPay);
    }

    [Theory]
    [InlineData(2, 2, true)]
    [InlineData(3, 2, false)]
    [InlineData(1, 0, false)]
    public void IsLethal_WhenThePaymentLeavesZeroOrLess(int life, int amount, bool lethal)
    {
        var p = new TestGame(alice: new(Life: life)).Alice;
        LifePayment.IsLethal(p, amount).Should().Be(lethal);
    }

    /// <summary>Files that compare a life total for something other than
    /// paying life: thresholds, "more life than", P/T from life, the loss
    /// check and the bot's evaluation. Shrink-only.</summary>
    private static readonly HashSet<string> NotAPayment = new(StringComparer.Ordinal)
    {
        "CardData/Factories/BezaTheBoundingSpringFactory.cs",      // an opponent has more life
        "CardData/Factories/BloodghastFactory.cs",                 // an opponent has 10 or less life
        "CardData/Factories/GatherTheTownsfolkFactory.cs",         // fateful hour (5 or less)
        "CardData/Factories/PeculiarLighthouseFactory.cs",         // life threshold
        "CardData/Factories/PreacherOfTheSchismFactory.cs",        // most life
        "CardData/Factories/RazortrapGorgeFactory.cs",             // life threshold
        "CardData/Factories/ScourgeOfTheSkyclavesFactory.cs",      // P/T from life
        "CardData/Factories/SerraAscendantFactory.cs",             // 30 or more life
        "CardData/Factories/StrangledCemeteryFactory.cs",          // life threshold
        "CardData/Factories/TimelyReinforcementsFactory.cs",       // less life than an opponent
        "Costs/ManaPaymentCostedSources.cs",                       // #4023: auto-pay declines the last life; payable is CanActivate's
        "Definitions/PrintedFlipFaces.cs",                         // state trigger life threshold
        "Players/Agents/HeuristicBotAgent.cs",                     // bot evaluation
        "Players/Agents/OpponentThreat.cs",                        // bot evaluation: lethal damage
        "Players/Player.cs",                                       // life bookkeeping
        "Rules/LifePayment.cs",                                    // the rule itself
        "Rules/Sba/Checks/PlayerLifeCheck.cs",                     // CR 704.5a
        "ValueObjects/LifeTotal.cs",                               // the value type
    };

    private static readonly Regex Comparison = new(
        @"LifeTotal\s*(<=|>=|<|>)(?!>)|(?<!<)(<=|>=|<|>)\s*[\w.?()]*LifeTotal\b",
        RegexOptions.Compiled);

    [Fact]
    public void EveryLifeComparison_IsTheSharedRule_OrListedAsNotAPayment()
    {
        var root = CoreProjectRoot();
        var offenders = new List<string>();
        var listedSeen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (rel.StartsWith("obj/", StringComparison.Ordinal) || rel.StartsWith("bin/", StringComparison.Ordinal)) continue;
            var code = File.ReadAllLines(file).Select(l =>
            {
                var i = l.IndexOf("//", StringComparison.Ordinal);
                return i >= 0 ? l[..i] : l;
            });
            if (!code.Any(l => Comparison.IsMatch(l))) continue;
            if (NotAPayment.Contains(rel)) listedSeen.Add(rel);
            else offenders.Add(rel);
        }
        offenders.Should().BeEmpty(
            "a life-payment gate asks LifePayment.CanPay (CR 119.4: life equal to the amount is enough); " +
            "a comparison that is not a payment is listed in NotAPayment");
        NotAPayment.Except(listedSeen).Should().BeEmpty("the list is shrink-only: remove an entry that no longer compares a life total");
    }

    private static string CoreProjectRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.Core.Tests.csproj")))
            dir = dir.Parent;
        var testRoot = dir?.FullName
            ?? throw new InvalidOperationException("Could not locate Majik.Core.Tests project root.");
        return Path.Combine(Directory.GetParent(testRoot)!.FullName, "Majik.Core");
    }
}
