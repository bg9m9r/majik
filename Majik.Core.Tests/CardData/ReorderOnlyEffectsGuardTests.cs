using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.CardData;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// #5212: "look at the top cards of a library, then put them back in any
/// order" is an order (CR 401.4), not a scry (CR 701.22). Every such effect
/// asks the one shared question, <c>EffectQuestions.ReorderTopAsync</c>
/// (<c>ChooseOrder</c>, reason <c>ReorderLibrary</c>); none asks a scry and
/// folds a bottom pile back on top.
/// </summary>
[Trait("Category", "Guard")]
public sealed class ReorderOnlyEffectsGuardTests
{
    private static readonly Regex Reorder = new("then put them back in any order|put them back in any order, then", RegexOptions.IgnoreCase);

    /// <summary>The implemented cards that put looked-at cards back in any
    /// order. A card added to the pool and implemented joins this list when its
    /// effect asks <c>ReorderTopAsync</c>.</summary>
    private static readonly string[] Inventory =
        ["Architects of Will", "Halimar Depths", "Ponder", "Sensei's Divining Top"];

    [Fact]
    public void EveryImplementedReorderOnlyCard_IsInTheInventory()
    {
        // Registered, whether or not a card is refused in play for another line (#4795).
        var implemented = EmbeddedCardRepository.Shared.Search(null, implementedOnly: false, limit: int.MaxValue)
            .Where(c => ImplementedCardNames.Contains(c.Name))
            .Where(c => c.OracleText is { } text && Reorder.IsMatch(text))
            .Select(c => c.Name)
            .Order(StringComparer.Ordinal)
            .ToList();

        implemented.Should().Equal(Inventory,
            "a card that puts looked-at cards back in any order asks Decisions.ReorderTopAsync and is listed here (#5212)");
    }

    [Fact]
    public void ACodeSiteThatAsksTheReorder_AsksNoScry()
    {
        var core = Path.Combine(RepoRoot(), "Majik.Core");
        var asksScry = new Regex(@"ScryAsync\(|ScryDecision|ChooseScryDecision|ScryAction\.Apply\(|DecisionReason\.Scry");
        var sep = Path.DirectorySeparatorChar;

        // The effect around each call: the 25 lines before it.
        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(core, "*.cs", SearchOption.AllDirectories)
                     .Where(f => !f.Contains($"{sep}obj{sep}") && !f.Contains($"{sep}bin{sep}"))
                     .Where(f => !f.EndsWith("EffectQuestions.cs", StringComparison.Ordinal)))
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                if (!lines[i].Contains("ReorderTopAsync")) continue;
                var window = string.Join(Environment.NewLine, lines.Skip(Math.Max(0, i - 25)).Take(26));
                if (asksScry.IsMatch(window))
                    offenders.Add($"{Path.GetRelativePath(core, file).Replace(sep, '/')}:{i + 1}");
            }
        }

        offenders.Should().BeEmpty("a reorder-only effect is no scry (CR 701.22): it asks an order and bottoms nothing");
    }

    [Fact]
    public void TheReorderQuestion_IsAnOrder_NotAScry()
    {
        var decision = typeof(Majik.Core.Decisions.DecisionReason);
        Enum.GetNames(decision).Should().Contain("ReorderLibrary");
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "Majik.Core", "Decisions", "EffectQuestions.cs"));
        var body = source[source.IndexOf("ReorderTopAsync(", StringComparison.Ordinal)..];
        body = body[..body.IndexOf("return order;", StringComparison.Ordinal)];
        body.Should().Contain("ChooseOrder<ICard>").And.NotContain("Separate(").And.NotContain("DecisionReason.Scry");
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found");
    }
}
