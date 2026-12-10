using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

[Trait("Category", "Guard")]
public sealed class SagaChapterGuardTests
{
    private static string Here([CallerFilePath] string file = "") => file;

    [Fact]
    public void NameKeyedChapterBodies_StayWithinTheShrinkOnlyBaseline()
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Here())!, "..", "..", "Majik.Core"));
        var binder = File.ReadAllText(Path.Combine(root, "CardData", "SagaBinder.cs"));
        var dispatch = Regex.Match(binder, @"var resolve = .*?switch\s*\{(?<arms>.*?)\};", RegexOptions.Singleline);
        dispatch.Success.Should().BeTrue();
        var names = Regex.Matches(dispatch.Groups["arms"].Value, "\"([^\"]+)\"")
            .Select(m => m.Groups[1].Value);
        names.Should().OnlyContain(name => new[]
        {
            "Urza's Saga", "Fable of the Mirror-Breaker", "The Legend of Roku",
            "The Restoration of Eiganjo", "The Huntsman's Redemption",
        }.Contains(name), "new Saga chapters use the shared printed-face builder");
    }

    [Fact]
    public void ChapterAbilitiesAreCreatedOnlyWithTheLoreCounterCondition()
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Here())!, "..", "..", "Majik.Core"));
        var creationSites = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(path => File.ReadLines(path).Any(line => line.Contains("new SagaChapter(", StringComparison.Ordinal)));
        creationSites.Select(Path.GetFileName).Should().Equal("SagaState.cs");
        var factory = File.ReadAllText(Path.Combine(root, "CardData", "Sagas", "SagaState.cs"));
        factory.Should().Contain("typeof(CounterAddedEvent)").And.NotContain("EnqueuePending").And.NotContain("Triggers.Never");
        var binder = File.ReadAllText(Path.Combine(root, "CardData", "SagaBinder.cs"));
        binder.Should().NotContain("EnqueuePending").And.NotContain("Triggers.Never");
    }
}
