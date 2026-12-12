using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.Families;

[Trait("Category", "Guard")]
public sealed class ConditionalDurationGuardTests
{
    [Fact]
    public void CardBuildersLeaveDurationTeardownToTheEffectsService()
    {
        var root = Path.Combine(Ratchet.RepoRoot(), "Majik.Core", "CardData");
        var copies = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(file =>
            {
                var text = File.ReadAllText(file);
                return text.Contains("PermanentUntappedEvent", StringComparison.Ordinal)
                    && (text.Contains("Unregister(", StringComparison.Ordinal) || text.Contains("OnExpired", StringComparison.Ordinal));
            })
            .Select(file => Path.GetRelativePath(root, file));
        Assert.Empty(copies);
    }
}
