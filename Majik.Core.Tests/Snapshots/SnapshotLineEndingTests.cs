using System.Text.Json.Nodes;
using FluentAssertions;
using Xunit;

namespace Majik.Core.Tests.Snapshots;

/// <summary>
/// The snapshot and digest comparisons do not depend on line endings (#3550):
/// a Windows checkout with CRLF files compares as a Linux one does.
/// </summary>
public class SnapshotLineEndingTests
{
    private static string Digest() => SnapshotSummary.Serialize(new JsonObject
    {
        ["name"] = "Lightning Bolt",
        ["cardTypes"] = new JsonArray("Instant"),
    });

    [Fact]
    public void Serialize_WritesLfOnEveryPlatform()
    {
        // The option is what makes this hold on Windows; asking for it too
        // lets the Linux run fail when it is taken away.
        SnapshotSummary.Options.NewLine.Should().Be("\n");
        Digest().Should().NotContain("\r").And.EndWith("}\n");
    }

    [Fact]
    public void ReadCommitted_ACrlfFile_EqualsTheDigest()
    {
        var digest = Digest();
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, digest.ReplaceLineEndings("\r\n"));

            SnapshotSummary.ReadCommitted(path).Should().Be(digest);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
