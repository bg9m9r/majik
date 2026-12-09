using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests;

/// <summary>
/// Every guard class of this project is in <c>tools/test-slot.sh --guards</c>
/// (#5217). What counts as one is <see cref="GuardClasses"/>'s rule.
/// </summary>
[Trait("Category", "Guard")]
public sealed class GuardTraitTests
{
    [Fact]
    public void EveryGuardClass_CarriesTheGuardTrait()
    {
        var problems = GuardClasses.Problems(typeof(GuardTraitTests).Assembly);
        Assert.True(problems.Length == 0, problems);
    }

    [Fact]
    public void EveryTestProject_ChecksItsOwnGuardClasses()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root!.FullName, "Majik.sln"))) root = root.Parent;

        // The projects tools/test-slot.sh --guards runs. Not a search pattern:
        // on Windows "*.Tests*" ignores case and takes Majik.TestSupport too.
        var projects = root.GetDirectories()
            .Where(d => d.Name.Split('.').Contains("Tests") && d.GetFiles("*.csproj").Length > 0)
            .ToList();

        Assert.NotEmpty(projects);
        Assert.Empty(projects.Where(d => d.GetFiles("GuardTraitTests.cs").Length == 0).Select(d => d.Name));
    }
}
