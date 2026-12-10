using FluentAssertions;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.RulesMap;

/// <summary>
/// #5370 — rules-map.tsv equals what the code and rule-owners.tsv give
/// (<see cref="RulesMap.Build"/>), and the owners file names only rules of the list. Write the table
/// with <c>MAJIK_UPDATE_RULES_MAP=1</c>, or run <c>tools/rules-map.sh</c>. The guard needs no rules text,
/// only rule-numbers.txt.
/// </summary>
[Trait("Category", "Guard")]
public sealed class RulesMapGuardTests
{
    private static string Read(string name) => File.ReadAllText(Path.Combine(RulesMap.Folder(), name)).ReplaceLineEndings("\n");

    [Fact]
    public void TheMap_IsCurrent()
    {
        var list = RulesMap.ParseRuleNumbers(Read("rule-numbers.txt"));
        var owners = RulesMap.ParseOwners(Read("rule-owners.tsv"));
        var inventory = RulesMap.Scan();
        var table = RulesMap.Format(RulesMap.Build(list, owners, inventory));

        var inventoryFile = Environment.GetEnvironmentVariable(RulesMap.InventoryVariable);
        if (!string.IsNullOrEmpty(inventoryFile)) File.WriteAllText(inventoryFile, RulesMap.Describe(list, inventory));

        var path = Path.Combine(RulesMap.Folder(), "rules-map.tsv");
        if (Environment.GetEnvironmentVariable(RulesMap.UpdateVariable) == "1")
        {
            File.WriteAllText(path, table);
            return;
        }

        var current = File.Exists(path) ? File.ReadAllText(path).ReplaceLineEndings("\n") : "";
        Differences(current, table).Should().BeEmpty(
            $"Majik.Core.Api.Tests/RulesMap/rules-map.tsv is generated from the code's rule citations; {GeneratedTables.HowToRegenerate("rulesmap")}");
    }

    /// <summary>The rows that differ, for the failure message: not the two files.</summary>
    private static IReadOnlyList<string> Differences(string current, string generated)
    {
        var have = current.Split('\n').Where(l => l.Length > 0).ToHashSet(StringComparer.Ordinal);
        var want = generated.Split('\n').Where(l => l.Length > 0).ToHashSet(StringComparer.Ordinal);
        return [.. have.Except(want).Take(15).Select(l => "file has   " + l).Concat(want.Except(have).Take(15).Select(l => "code gives " + l))];
    }

    [Fact]
    public void TheOwnersFile_NamesOnlyRulesOfTheList()
    {
        var list = RulesMap.ParseRuleNumbers(Read("rule-numbers.txt"));
        var owners = RulesMap.ParseOwners(Read("rule-owners.tsv"));
        owners.Should().NotBeEmpty();
        RulesMap.OwnerProblems(owners, list).Should().BeEmpty();
    }

    [Fact]
    public void TheRuleList_HasEveryRuleOnceInOrder()
    {
        var list = RulesMap.ParseRuleNumbers(Read("rule-numbers.txt"));
        list.Should().OnlyHaveUniqueItems().And.OnlyContain(n => System.Text.RegularExpressions.Regex.IsMatch(n, @"^[1-9]\d\d\.\d+[a-z]{0,2}$"));
        list.Should().Contain(["704.5j", "613.8", "702.9a"]);
    }

    [Fact]
    public void TheTable_HasOneRowForEachRule_AndNamesAnOwnerOnlyForAGap()
    {
        var list = RulesMap.ParseRuleNumbers(Read("rule-numbers.txt"));
        var rows = Read("rules-map.tsv").Split('\n').Where(l => l.Length > 0).Skip(1).Select(l => l.Split('\t')).ToList();
        rows.Select(r => r[0]).Should().Equal(list);
        rows.Should().OnlyContain(r => r.Length == 4);
        rows.Where(r => r[1] == RulesMap.Proved).Should().OnlyContain(r => r[3] == "");
    }
}
