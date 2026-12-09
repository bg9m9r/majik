using Majik.TestSupport;
using Xunit;

namespace Majik.Bot.Tests.Integration;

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
}
