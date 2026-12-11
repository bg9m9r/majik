using FluentAssertions;
using Majik.Core.Analyzers;
using Xunit;

namespace Majik.Core.Tests.Analyzers;

public sealed partial class BannedApiAnalyzerTests
{
    private const string DepartureProbe = """
        using Z = Majik.Core.Zones.ZoneType;
        using Service = Majik.Core.Services.ZoneService;
        using Majik.Core.Costs;
        using Majik.Core.Primitives;
        namespace Majik.Core.Services
        {
            class ZoneService { public void MoveCard(object card, Z fromZone, Z toZone) { } public void Sacrifice(object card) { } }
        }
        namespace Majik.Core.Primitives
        {
            static class Fx
            {
                public static void Sacrifice(object card) { }
                public static void SacrificeAsync(object card) => Sacrifice(card);
            }
        }
        namespace Majik.Core.Costs { interface IAdditionalCost { } }
        namespace Majik.Core.Zones
        {
            interface IZone { bool RemoveCard(object card); }
            class ZoneManager { public IZone Battlefield => null!; public IZone Hand => null!; }
        }

        """;

    [Theory]
    [InlineData("s.MoveCard(c, Z.Battlefield, Z.Graveyard);", 1)]
    [InlineData("s.MoveCard(c, toZone: Z.Exile, fromZone: from);", 1)]
    [InlineData("s.MoveCard(c, Z.Graveyard, Z.Exile);", 0)]
    [InlineData("s.MoveCard(c, from, Z.Stack);", 0)]
    [InlineData("s.MoveCard(c, from, Z.Battlefield);", 0)]
    [InlineData("s.Sacrifice(c);", 1)]
    [InlineData("Fx.Sacrifice(c);", 1)]
    [InlineData("System.Action<object> leave = Fx.Sacrifice;", 1)]
    [InlineData("System.Action leave = () => Fx.Sacrifice(c);", 1)]
    [InlineData("Fx.SacrificeAsync(c);", 0)]
    [InlineData("z.Battlefield.RemoveCard(c);", 1)]
    [InlineData("var held = z.Battlefield; held.RemoveCard(c);", 1)]
    [InlineData("z.Hand.RemoveCard(c);", 0)]
    public async Task ASynchronousDeparture_IsRefused(string call, int count)
    {
        var source = DepartureProbe + $"class D {{ void Test(Service s, object c, Z from, Majik.Core.Zones.ZoneManager z) {{ {call} }} }}";
        (await Run(source)).Count(d => d.Id == AwaitedDepartureAnalyzer.Id).Should().Be(count);
    }

    [Fact]
    public async Task ASynchronousDeparture_IsAllowedInACost_WhichThePaymentSettles()
    {
        var source = DepartureProbe + "class D : IAdditionalCost { void Pay(object c) { System.Action pay = () => Fx.Sacrifice(c); } }";
        (await Run(source)).Should().NotContain(d => d.Id == AwaitedDepartureAnalyzer.Id);
    }
}
