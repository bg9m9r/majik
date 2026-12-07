using FluentAssertions;
using Majik.Core.Analyzers;
using Xunit;

namespace Majik.Core.Tests.Analyzers;

/// <summary>
/// #4624 — MJKB08: in card code, a lambda that an ability, effect or definition
/// keeps is <c>static</c>.
/// </summary>
public sealed partial class BannedApiAnalyzerTests
{
    private const string Behaviour = """
        namespace Majik.Core.Abilities
        {
            using System;
            using System.Collections.Generic;
            using System.Threading.Tasks;
            public interface IAbility { }
            public interface IEffect { }
            public class Effect : IEffect
            {
                public Effect() { }
                public Effect(Action run) { }
                public Effect(Action[] runs) { }
                public Effect(Func<int, bool> test) { }
                public Effect(Func<Task> run) { }
                public Func<bool>? Gate { get; init; }
                public static Effect Inline(Action run) => new(run);
                public static Action Cost(Action pay) => pay;
                public static IReadOnlyList<IEffect> Many(Action run) => new IEffect[0];
                public static (string, Effect) Pair(Action run) => ("", new(run));
            }
            public record Spec(Func<int, bool> Test);
            public static class ReflexiveTrigger { public static Task WhenYouDoAsync(Action run) => Task.CompletedTask; }
            public static class Choice
            {
                public static Task ChooseAsync(Func<int, bool> test) => Task.CompletedTask;
                public static bool Has(Func<int, bool> test) => true;
                public static IReadOnlyList<int> Eligible(Func<int, bool> test) => new int[0];
                public static void Subscribe(Action<int> handler) { }
            }
        }

        """;

    private static string CardCode(string members, string ns = "Majik.Core.CardData.Factories") => Behaviour + $$"""
        namespace {{ns}}
        {
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using System.Threading.Tasks;
            using Majik.Core.Abilities;
            class Zz { {{members}} }
        }
        """;

    [Theory]
    // The three captures: a parameter, a local and this.
    [InlineData("object M(int card) => new Effect(() => Console.Write(card));")]
    [InlineData("object M() { var seen = 1; return new Effect(() => Console.Write(seen)); }")]
    [InlineData("int _card; object M() => new Effect(() => Console.Write(_card));")]
    // Static is the requirement, whatever it captures today.
    [InlineData("object M() => new Effect(() => { });")]
    [InlineData("object M() => new Effect(delegate { });")]
    [InlineData("object M(int x) => new Effect(i => i == x);")]
    [InlineData("object M() => new Effect(async () => await Task.Yield());")]
    // Builders, factories, registrations and definitions keep it too.
    [InlineData("object M(int x) => Effect.Inline(() => Console.Write(x));")]
    [InlineData("object M(int x) => Effect.Cost(() => Console.Write(x));")]
    [InlineData("object M(int x) => Effect.Many(() => Console.Write(x));")]
    [InlineData("object M(int x) => Effect.Pair(() => Console.Write(x));")]
    [InlineData("object M(int x) => new Spec(i => i == x);")]
    [InlineData("object M(Spec s, int x) => s with { Test = i => i == x };")]
    [InlineData("object M(int x) => new Effect { Gate = () => x > 0 };")]
    [InlineData("void M(int x) => Choice.Subscribe(i => Console.Write(x));")]
    [InlineData("Task M(int x) => ReflexiveTrigger.WhenYouDoAsync(() => Console.Write(x));")]
    [InlineData("object M(int x) => new Effect(new Action[] { () => Console.Write(x) });")]
    [InlineData("object M(int x, Action? other) => new Effect(other ?? (() => Console.Write(x)));")]
    [InlineData("object M(bool b, int x) => new Effect(b ? () => Console.Write(x) : (Action)null!);")]
    // Held first, kept later.
    [InlineData("object M(int x) { Action run = () => Console.Write(x); return new Effect(run); }")]
    [InlineData("object M(int x) { Action a = () => Console.Write(x); var b = a; return new Effect(b); }")]
    [InlineData("object M(int x, Action? run = null) { run ??= () => Console.Write(x); return new Effect(run); }")]
    [InlineData("void M(List<Action> all, int x) => all.Add(() => Console.Write(x));")]
    [InlineData("Action? _run; void M(int x) => _run = () => Console.Write(x);")]
    [InlineData("event Action? Done; void M(int x) => Done += () => Console.Write(x);")]
    [InlineData("Action M(int x) => () => Console.Write(x);")]
    // A method group that carries a receiver or a frame is the same capture.
    [InlineData("object M(int x) { void Run() => Console.Write(x); return new Effect(Run); }")]
    [InlineData("void Run() { } object M() => new Effect(Run);")]
    [InlineData("void Run() { } object M() => new Effect(this.Run);")]
    [InlineData("object M(List<int> seen) => new Effect(seen.Clear);")]
    // Inside a static lambda, a new effect still may not capture.
    [InlineData("object M() => new Effect(static i => { var y = i; var e = new Effect(() => Console.Write(y)); return true; });")]
    // Carried on inside a collection, a pair or a copy of one.
    [InlineData("object M(int x) => new Effect(new Action[] { () => Console.Write(x) }.ToArray());")]
    [InlineData("object M(int x) { var held = new Action[] { () => Console.Write(x) }; var copy = held.ToArray(); return new Effect(copy); }")]
    [InlineData("object M(int x) => new Effect(Enumerable.Repeat((Action)(() => Console.Write(x)), 1).ToArray());")]
    [InlineData("object M(int x) => new List<Action>(new Action[] { () => Console.Write(x) });")]
    [InlineData("object M(int x) => new KeyValuePair<string, Action>(null!, () => Console.Write(x));")]
    [InlineData("void M(List<Action> all, int x) => all.AddRange(new Action[] { () => Console.Write(x) });")]
    // Handed to a delegate that returns nothing, combined, forgiven or yielded.
    [InlineData("void M(Action<Action> register, int x) => register(() => Console.Write(x));")]
    [InlineData("object M(int x, Action first) => new Effect(first + (() => Console.Write(x)));")]
    [InlineData("void Run() { } object M() => new Effect(Run!);")]
    [InlineData("void Run() { } IEnumerable<Action> M() { yield return Run; }")]
    public async Task CardLambda_Kept(string member)
    {
        var diagnostics = await Run(CardCode(member));

        diagnostics.Should().ContainSingle()
            .Which.Id.Should().Be(CardLambdaAnalyzer.DiagnosticId);
        diagnostics.Single().GetMessage(null).Should().Contain($"'{CardLambdaAnalyzer.Symbol}'");
    }

    [Theory]
    [InlineData("object M() => new Effect(static () => { });")]
    [InlineData("object M() => Effect.Inline(static () => { });")]
    [InlineData("object M() => new Effect(static async () => await Task.Yield());")]
    [InlineData("static void Run() { } object M() => new Effect(Run);")]
    [InlineData("object M() { static void Run() { } return new Effect(Run); }")]
    // Run and forgotten: LINQ, queries, awaited choices.
    [InlineData("object M(int[] all, int x) => all.Where(i => i == x).ToList();")]
    [InlineData("bool M(int x) => Choice.Has(i => i == x);")]
    [InlineData("object M(int x) => Choice.Eligible(i => i == x);")]
    [InlineData("Task M(int x) => Choice.ChooseAsync(i => i == x);")]
    [InlineData("void M(int x) { Action run = () => Console.Write(x); run(); }")]
    [InlineData("bool M(int[] all, int x) { Func<int, bool> test = i => i == x; return all.Any(test); }")]
    [InlineData("void M(int x) { void Run() => Console.Write(x); Run(); }")]
    [InlineData("object M(int[] all, int x) { bool Same(int i) => i == x; return all.Where(Same).ToList(); }")]
    [InlineData("void Run() { } string M() => nameof(Run);")]
    // So a static body may use them on what it read from its argument.
    [InlineData("object M(int[] all) => new Spec(static i => { var y = i; return new[] { i }.Any(j => j == y); });")]
    // What Select returns holds what the lambda made, not the lambda.
    [InlineData("static bool T() => true; object M(int[] all) => all.Select(i => (Func<bool>)T).ToArray();")]
    [InlineData("bool M(Func<Func<int, bool>, bool> ask, int x) => ask(i => i == x);")]
    public async Task CardLambda_StaticOrNotKept(string member)
    {
        var diagnostics = await Run(CardCode(member));

        diagnostics.Should().BeEmpty();
    }

    /// <summary>It returns a bool, as a query would, and keeps the lambda.</summary>
    [Fact]
    public async Task CardLambda_GivenToAKeeperThatReturnsAValue_Kept()
    {
        var diagnostics = await Run(CardCode("bool M(int x) => Majik.Core.CardData.SagaBinder.Bind(() => x);") + """

            namespace Majik.Core.CardData
            {
                public static class SagaBinder { public static bool Bind(System.Func<int> choice) => true; }
            }
            """);

        diagnostics.Should().ContainSingle()
            .Which.Id.Should().Be(CardLambdaAnalyzer.DiagnosticId);
    }

    [Theory]
    [InlineData("Majik.Core.CardData", GuardLists.Engine, 1)]
    [InlineData("Majik.Core.CardData.SpellTemplates.Templates", GuardLists.Engine, 1)]
    [InlineData("Majik.Core.Effects", GuardLists.Engine, 0)]
    [InlineData("Majik.Core.CardDataTools", GuardLists.Engine, 0)]
    [InlineData("Majik.Core.CardData", GuardLists.Tests, 0)]
    public async Task CardLambda_IsTheRuleOfEngineCardCode(string ns, string list, int expected)
    {
        var diagnostics = await Run(CardCode("object M(int x) => new Effect(() => Console.Write(x));", ns), list: list);

        diagnostics.Should().HaveCount(expected);
    }

    private static readonly string TwoCardLambdas = CardCode(
        "object A(int x) => new Effect(() => Console.Write(x)); object B() => new Effect(() => { });");

    [Fact]
    public async Task CardLambda_ReportsNothingWithinTheCount()
    {
        var diagnostics = await Run(TwoCardLambdas, baseline: "non-static card lambda\tZz/Probe.cs\t2");

        diagnostics.Should().BeEmpty();
    }

    [Theory]
    [InlineData("non-static card lambda\tZz/Probe.cs\t1")]
    [InlineData("non-static card lambda\tOther.cs\t9")]
    public async Task CardLambda_ReportsEveryOne_OverTheCount(string row)
    {
        var diagnostics = await Run(TwoCardLambdas, baseline: row);

        diagnostics.Should().HaveCount(2).And.OnlyContain(d => !d.IsSuppressed);
    }

    [Theory]
    [InlineData("non-static card lambda\tZz/Probe.cs\t2", true)]
    [InlineData("non-static card lambda\tZz/Probe.cs\t1", false)]
    public async Task CardLambda_InAReportBuild_ReportsEveryOne_ForTheSuppressor(string row, bool suppressed)
    {
        var diagnostics = await Run(TwoCardLambdas, baseline: row, report: true);

        diagnostics.Should().HaveCount(2).And.OnlyContain(d => d.IsSuppressed == suppressed);
    }
}
