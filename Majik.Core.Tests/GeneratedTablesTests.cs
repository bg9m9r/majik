using FluentAssertions;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests;

/// <summary>#5085 — what a guard of a generated table tells its reader, and the
/// stale entries a regeneration takes out of a hand-kept listing.</summary>
[Trait("Category", "Guard")]
public class GeneratedTablesTests
{
    [Fact]
    public void TheFailureMessage_NamesTheExactCommand() =>
        GeneratedTables.HowToRegenerate("zones").Should().Contain(
            "MAJIK_UPDATE_ZONE_FUNNEL_SITES=1 tools/test-slot.sh -- dotnet test Majik.Core.Tests " +
            "--filter \"FullyQualifiedName~ZoneFunnelScanTests.NoNewSiteGoesAroundTheZoneFunnel\"")
            .And.Contain("tools/pr-refresh.sh --regenerate");

    [Fact]
    public void TwoWritingTests_AreBothInTheFilter() =>
        GeneratedTables.HowToRegenerate("overloads").Should().Contain(
            "FullyQualifiedName~UncalledOverloadGuardTests.NoCardGetsLess|FullyQualifiedName~UncalledOverloadGuardTests.NoFactoryGains");

    [Fact]
    public void AStaleEntry_LeavesTheNamedDictionaryOnly()
    {
        const string source =
            "    public static readonly IReadOnlyDictionary<string, int> EachOpponent = new Dictionary<string, int>\r\n" +
            "    {\r\n" +
            "        [\"A|1\"] = 4,\r\n" +
            "        [\"A|10\"] = 4,\r\n" +
            "        [\"Say \\\"No\\\"|1\"] = 4,\r\n" +
            "    };\r\n" +
            "    public static readonly IReadOnlyDictionary<string, int> AnOpponent = new Dictionary<string, int>\r\n" +
            "    {\r\n" +
            "        [\"A|1\"] = 4,\r\n" +
            "    };\r\n";

        var left = GeneratedTables.WithoutEntries(source, "EachOpponent", ["A|1", "Say \"No\"|1"]);

        left.Should().Be(source
            .Replace("    {\r\n        [\"A|1\"] = 4,\r\n        [\"A|10\"]", "    {\r\n        [\"A|10\"]")
            .Replace("        [\"Say \\\"No\\\"|1\"] = 4,\r\n", ""));
    }
}
