using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using Xunit.Sdk;

namespace Majik.Core.Api.Tests.LayerMatrix;

/// <summary>
/// #4587 — the shadow mode itself (structural step 6.5): it compares battlefield
/// and stack objects of a real game, a difference fails the matrix, its baseline
/// only falls, and the game is the same with it as without.
/// </summary>
[Trait("Category", "LayerMatrix")]
[Trait("Category", "Guard")]
public sealed class LayerShadowTests
{
    private static async Task<LiveTable> CastBears()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Grizzly Bears"], Battlefield: ["Forest", "Forest", "Wastes"]),
            new Seat(Battlefield: ["Island"]));
        await t.RunAsync(Look.InMain(t, () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Grizzly Bears"))));
        t.Problems.Should().BeEmpty();
        t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears").Should().NotBeNull();
        return t;
    }

    /// <summary>A planted difference, an answer of the view that the game does not
    /// give, fails the matrix's verdict, for an object on the battlefield and for
    /// a spell on the stack.</summary>
    [Fact]
    public async Task APlantedDifference_FailsTheMatrix()
    {
        var run = LayerShadows.Begin(row => row with { Name = row.Name + " (planted)" });
        try { await CastBears(); }
        finally { LayerShadows.End(); }

        var found = run.Finish();
        found.Should().ContainKey((LayerShadow.NoEffect, "name"));
        FluentActions.Invoking(() => LayerShadows.Verify(run)).Should().Throw<XunitException>()
            .WithMessage("*LayerShadow|(no effect)|name*(planted)*");
    }

    [Fact]
    public async Task ASpellOnTheStack_IsCompared()
    {
        var run = LayerShadows.Begin(row => row.Name == "Grizzly Bears" ? row with { Power = 7 } : row);
        LiveTable? t = null;
        var onStack = new List<LayerShadow.Difference>();
        try
        {
            t = LiveTable.Create(
                new Seat(Hand: ["Grizzly Bears"], Battlefield: ["Forest", "Forest"]),
                new Seat(Battlefield: ["Island"]));
            t.Observe = _ =>
            {
                if (t.StackCount > 0)
                    onStack.AddRange(LayerShadow.Compare(t.Facade.Game, run.Plant));
            };
            await t.RunAsync(Look.InMain(t, () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Grizzly Bears"))));
        }
        finally { LayerShadows.End(); }

        onStack.Should().Contain(d => d.Zone == ZoneType.Stack && d.Characteristic == "power and toughness"
                                      && d.View == "7/2" && d.Legacy == "2/2");
    }

    [Fact]
    public async Task EveryGameOfARun_IsShadowedAndCompared()
    {
        var run = LayerShadows.Begin();
        try { await CastBears(); }
        finally { LayerShadows.End(); }

        run.Shadows.Should().ContainSingle();
        run.Finish().Should().BeEmpty();
        run.Shadows[0].Comparisons.Should().BeGreaterThan(3, "it compares at the game's decisions and steps");
    }

    /// <summary>Comparing leaves the game as it was: the characteristics cache is
    /// not invalidated by it, so the next comparison has nothing to do.</summary>
    [Fact]
    public async Task Comparing_InvalidatesNothing()
    {
        var run = LayerShadows.Begin();
        try
        {
            var t = await CastBears();
            var shadow = run.Shadows[0];
            shadow.Check();
            var compared = shadow.Comparisons;
            var generation = t.Facade.Game.Services.Effects.Generation;
            LayerShadow.Compare(t.Facade.Game).Should().BeEmpty();
            shadow.Check();
            shadow.Comparisons.Should().Be(compared);
            t.Facade.Game.Services.Effects.Generation.Should().Be(generation);
        }
        finally { LayerShadows.End(); }
    }

    /// <summary>Each class of the matrix is shadowed.</summary>
    [Fact]
    public void EveryMatrixClassThatPlaysGames_IsShadowed()
    {
        var unshadowed = typeof(LayerShadowTests).Assembly.GetTypes()
            .Where(type => type.Namespace == typeof(LayerShadowTests).Namespace && type.IsClass && type.IsPublic)
            .Where(type => type.Name.EndsWith("InAGameTests", StringComparison.Ordinal))
            .Where(type => !type.IsDefined(typeof(LayerShadowedAttribute), inherit: false))
            .Select(type => type.Name);

        unshadowed.Should().BeEmpty("a layer matrix class carries [LayerShadowed]");
    }

    [Fact]
    public void TheBaseline_OnlyFalls()
    {
        var rows = LayerShadowBaseline.Rows;
        rows.Select(r => (r.EffectClass, r.Characteristic)).Should().OnlyHaveUniqueItems();
        // The change that adds the table has none on main to compare with.
        Ratchet.Rises("layer-shadow", tree => LayerShadowBaseline
                .Parse(tree.Read(LayerShadowBaseline.Table) ?? Ratchet.Working.Read(LayerShadowBaseline.Table))
                .ToDictionary(r => $"{r.EffectClass}|{r.Characteristic}", _ => 1))
            .Should().BeEmpty("a difference between the two layer systems is fixed, not listed");
    }

    /// <summary>A row names where it is seen, and is deleted once it is not: this
    /// plays each matrix cell a row names and looks for the difference.</summary>
    [Fact]
    public async Task EveryMatrixRowOfTheBaseline_StillOccurs()
    {
        var gone = new List<string>();
        var inTheMatrix = LayerShadowBaseline.Rows
            .Where(r => r.SeenBy is not (LayerShadowBaseline.Gate or LayerShadowBaseline.Soak));
        foreach (var cell in inTheMatrix.GroupBy(r => r.SeenBy))
        {
            var parts = cell.Key.Split('.');
            var type = typeof(LayerShadowTests).Assembly.GetType($"{typeof(LayerShadowTests).Namespace}.{parts[0]}", throwOnError: true)!;
            var method = type.GetMethod(parts[1]) ?? throw new InvalidOperationException($"no matrix cell {cell.Key}");
            var run = LayerShadows.Begin();
            try { await (Task)method.Invoke(Activator.CreateInstance(type), null)!; }
            finally { LayerShadows.End(); }
            var found = run.Finish();
            gone.AddRange(cell.Where(r => !found.ContainsKey((r.EffectClass, r.Characteristic)))
                .Select(r => $"{r.EffectClass}\t{r.Characteristic}\t{r.Issue}\t{r.SeenBy}"));
        }

        gone.Should().BeEmpty($"a difference that is gone has its row deleted from {LayerShadowBaseline.Table}");
    }
}
