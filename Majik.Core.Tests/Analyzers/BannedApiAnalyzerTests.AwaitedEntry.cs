using FluentAssertions;
using Majik.Core.Analyzers;
using Xunit;

namespace Majik.Core.Tests.Analyzers;

public sealed partial class BannedApiAnalyzerTests
{
    private const string EntryProbe = """
        using Z = Majik.Core.Zones.ZoneType;
        using Service = Majik.Core.Services.ZoneService;
        namespace Majik.Core.Services
        {
            class ZoneService { public void MoveCard(object card, Z fromZone, Z toZone) { } }
        }
        """;

    [Theory]
    [InlineData("s.MoveCard(c, toZone: Z.Graveyard, fromZone: Z.Battlefield);", 0)]
    [InlineData("s.MoveCard(c, toZone: Z.Battlefield, fromZone: Z.Graveyard);", 1)]
    [InlineData("s.MoveCard(c, Z.Hand, dest);", 1)]
    [InlineData("System.Action<object, Z, Z> move = s.MoveCard;", 1)]
    [InlineData("MoveCard(c, Z.Hand, Z.Battlefield);", 0)]
    public async Task AwaitedEntryAnalyzesTheResolvedDestination(string call, int count)
    {
        var source = EntryProbe + "class D { void MoveCard(object c, Z a, Z b) { } "
            + $"void Test(Service s, object c, Z dest) {{ {call} }} }}";
        (await Run(source, entry: "")).Count(d => d.Id == AwaitedEntryAnalyzer.Id).Should().Be(count);
    }

    [Fact]
    public async Task AwaitedEntryDoesNotHideANewSiteInABaselinedMethod()
    {
        const string Start = EntryProbe + "class D { void M(Service s) { ";
        const string Move = "s.MoveCard(this, Z.Hand, Z.Battlefield); ";
        var first = (await Run(Start + Move + "} }", entry: "")).Single(d => d.Id == AwaitedEntryAnalyzer.Id);
        var message = first.GetMessage();
        var site = message[(message.LastIndexOf('[') + 1)..^1];
        var result = await Run(Start + Move + Move + "} }", entry: $"{site}\t#5518\tExisting move");
        result.Count(d => d.Id == AwaitedEntryAnalyzer.Id).Should().Be(1);
    }
}
