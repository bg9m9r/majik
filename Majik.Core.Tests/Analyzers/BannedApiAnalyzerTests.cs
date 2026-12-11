using System.Collections.Immutable;
using FluentAssertions;
using Majik.Core.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Xunit;

namespace Majik.Core.Tests.Analyzers;

/// <summary>
/// #4467 / #4512 / #4614 / #4458 / #4624 / #4619 — MJKB01 to MJKB10 and the baseline suppressor on a small
/// compilation with stand-in engine types.
/// </summary>
public sealed partial class BannedApiAnalyzerTests
{
    private const string Engine = """
        namespace Majik.Core.Game
        {
            public static class EngineDiagnostics { public static event System.Action? Reported; }
        }
        namespace Majik.Core.Cards
        {
            public interface ICard { }
            public class Card : ICard { public Majik.Core.Zones.ZoneType Zone { get; set; } }
            public static class CardInternalExtensions { public static void SetZone(this ICard c, Majik.Core.Zones.ZoneType z) { } }
            public class Permanent : Card { }
            public class Creature : Permanent { }
        }
        namespace Majik.Core.Zones
        {
            public enum ZoneType { Hand, Battlefield, Graveyard, Exile, Stack }
        }
        namespace Majik.Core.Events
        {
            public class EventBus { public EventBus() { } public EventBus(int capacity) { } }
            public class CardMovedEvent
            {
                public Majik.Core.Cards.ICard Card { get; } = null!;
                public Majik.Core.Cards.ICard ArrivedCard => Card;
                public Majik.Core.Cards.ICard DepartedCard => Card;
                public Majik.Core.Zones.ZoneType FromZone { get; }
                public Majik.Core.Zones.ZoneType ToZone { get; }
            }
        }
        namespace Majik.Core.Players
        {
            public class Player
            {
                public int LifeTotal { get; set; }
                public int PoisonCounters { get; set; }
                public int Id { get; }
                public bool HasLost { get; }
                public System.Collections.Generic.List<Majik.Core.Cards.Card> Hand { get; } = new();
            }
        }
        """;

    // The stand-in cards: a file that declares the factories' namespace is card code.
    private const string Cards = """
        namespace Majik.Core.CardData.Factories
        {
            public static class ZzFactory
            {
                public const string CardName = "Zz";
                public static object Create() => new ZzEffect();
                public sealed class Nested { }
            }
            public sealed class ZzEffect { }
            public sealed class ZzOf<T> { }
        }
        """;

    private const string File = "C:/zz/Project/Zz/Probe.cs";

    private const string TwoClassTests = """
        using Majik.Core.Cards;
        class Zz { bool A(Card c) => c is Creature; bool B(Card c) => c is Creature; }
        """;

    [Theory]
    [InlineData("bool M(Card c) => c is Creature;", 1)]
    [InlineData("object? M(Card c) => c as Creature;", 1)]
    [InlineData("bool M(Card c) => c is Creature x && x != null;", 1)]
    [InlineData("bool M(Card c) => c is Creature { };", 1)]
    [InlineData("bool M(object c) => c switch { Creature => true, _ => false };", 1)]
    [InlineData("object M(Card[] c) => c.OfType<Creature>();", 1)]
    // Not a question about the type: the value is already a Creature, or the
    // cast asserts it.
    [InlineData("bool M(Creature c) => c is { } x && x != null;", 0)]
    [InlineData("bool M(Creature? c) => c is Creature;", 0)]
    [InlineData("object M(Card c) => (Creature)c;", 0)]
    [InlineData("bool M(Card c) => c is Permanent;", 0)]
    public async Task ClassTypeTest(string member, int expected)
    {
        var diagnostics = await Run($"using System.Linq; using Majik.Core.Cards; class Zz {{ {member} }}");

        diagnostics.Where(d => d.Id == "MJKB01").Should().HaveCount(expected);
    }

    [Theory]
    [InlineData("void M(Player p) => p.LifeTotal = 3;", 1)]
    [InlineData("void M(Player p) => p.LifeTotal -= 3;", 1)]
    [InlineData("void M(Player p) => p.PoisonCounters++;", 1)]
    [InlineData("void M(Player p, Player q) => (p.LifeTotal, q.LifeTotal) = (1, 2);", 2)]
    [InlineData("int M(Player p) => p.LifeTotal + p.PoisonCounters;", 0)]
    [InlineData("void M(Player p, ref int x) => x = p.LifeTotal;", 0)]
    public async Task RawSetter(string member, int expected)
    {
        var diagnostics = await Run($"using Majik.Core.Players; class Zz {{ {member} }}");

        diagnostics.Where(d => d.Id == "MJKB02").Should().HaveCount(expected);
    }

    [Theory]
    [InlineData("static readonly ConditionalWeakTable<Card, object> T = new();", 1)]
    [InlineData("readonly ConditionalWeakTable<ICard, object> T = new();", 1)]
    [InlineData("static readonly ConditionalWeakTable<Creature, object> T = new();", 1)]
    [InlineData("ConditionalWeakTable<Permanent, object> T { get; } = new();", 1)]
    [InlineData("static readonly ConditionalWeakTable<Card, object> A = new(), B = new();", 2)]
    // Not keyed by a card.
    [InlineData("static readonly ConditionalWeakTable<object, Card> T = new();", 0)]
    [InlineData("static readonly ConditionalWeakTable<string, object> T = new();", 0)]
    [InlineData("static readonly System.Collections.Generic.Dictionary<Card, object> T = new();", 0)]
    public async Task CardKeyedTable(string member, int expected)
    {
        var diagnostics = await Run(
            $"using System.Runtime.CompilerServices; using Majik.Core.Cards; class Zz {{ {member} }}");

        diagnostics.Where(d => d.Id == "MJKB03").Should().HaveCount(expected);
    }

    [Fact]
    public async Task CardKeyedTable_IsCountedInTheBaseline()
    {
        const string source = """
            using System.Runtime.CompilerServices;
            using Majik.Core.Cards;
            class Zz { static readonly ConditionalWeakTable<Card, object> T = new(); }
            """;

        var silenced = await Run(source, baseline: "ConditionalWeakTable keyed by a card\tZz/Probe.cs\t1");
        var reported = await Run(source);

        silenced.Should().ContainSingle().Which.IsSuppressed.Should().BeTrue();
        reported.Should().ContainSingle().Which.IsSuppressed.Should().BeFalse();
    }

    [Fact]
    public async Task Baseline_SilencesUpToItsCount()
    {
        var diagnostics = await Run(TwoClassTests, baseline: "class test: Creature\tZz/Probe.cs\t2");

        diagnostics.Should().HaveCount(2).And.OnlyContain(d => d.IsSuppressed);
    }

    [Fact]
    public async Task Baseline_ReportsEveryUse_WhenThereIsOneMore()
    {
        var diagnostics = await Run(TwoClassTests, baseline: "class test: Creature\tZz/Probe.cs\t1");

        diagnostics.Should().HaveCount(2).And.OnlyContain(d => !d.IsSuppressed);
    }

    [Theory]
    [InlineData("class test: Creature\tOther.cs\t9")]
    [InlineData("class test: Land\tZz/Probe.cs\t9")]
    public async Task Baseline_IsPerSymbolAndFile(string row)
    {
        var diagnostics = await Run(TwoClassTests, baseline: row);

        diagnostics.Should().HaveCount(2).And.OnlyContain(d => !d.IsSuppressed);
    }

    [Theory]
    [InlineData("void M(Card c) => c.Zone = ZoneType.Battlefield;", 1)]
    [InlineData("object M() => new Creature { Zone = ZoneType.Hand };", 1)]
    [InlineData("void M(Creature a, Card b) => (a.Zone, b.Zone) = (ZoneType.Hand, ZoneType.Hand);", 2)]
    [InlineData("bool M(Card c) => c.Zone == ZoneType.Battlefield;", 0)]
    public async Task HandSetZone_InTests(string member, int expected)
    {
        var diagnostics = await Run(
            $"using Majik.Core.Cards; using Majik.Core.Zones; class Zz {{ {member} }}", list: GuardLists.Tests);

        diagnostics.Where(d => d.Id == "MJKB02").Should().HaveCount(expected)
            .And.OnlyContain(d => d.GetMessage(null).Contains("'Card.Zone.set'"));
    }

    /// <summary>The engine sets a card's zone before an add on purpose; the
    /// tests may write life totals and test classes.</summary>
    [Theory]
    [InlineData(GuardLists.Engine, "void M(Card c) => c.Zone = ZoneType.Hand;")]
    [InlineData(GuardLists.Tests, "void M(Player p) => p.LifeTotal = 3;")]
    [InlineData(GuardLists.Tests, "bool M(Card c) => c is Creature;")]
    [InlineData(null, "void M(Card c, Player p) { c.Zone = ZoneType.Hand; p.LifeTotal = 3; var x = c is Creature; }")]
    public async Task EachRule_RunsOnlyWhereItsListIs(string? list, string member)
    {
        var diagnostics = await Run(
            $"using Majik.Core.Cards; using Majik.Core.Players; using Majik.Core.Zones; class Zz {{ {member} }}",
            list: list);

        diagnostics.Should().BeEmpty();
    }

    // #4458 / CR 708.9, 712.8a — code that asks where a card went must say
    // which card it means: the one that arrived or the object that left.
    [Theory]
    [InlineData("bool M(CardMovedEvent e) => e.ToZone == ZoneType.Graveyard && e.Card != null;", 1)]
    [InlineData("bool M(CardMovedEvent e) => e.Card != null && ZoneType.Exile != e.ToZone;", 1)]
    [InlineData("object? M(CardMovedEvent e) => e.ToZone is ZoneType.Graveyard or ZoneType.Exile ? e.Card : null;", 1)]
    [InlineData("object? M(CardMovedEvent e) => e is { ToZone: ZoneType.Graveyard } ? e.Card : null;", 1)]
    [InlineData("object M(CardMovedEvent e) => e.ToZone switch { ZoneType.Exile => e.Card, _ => e.Card };", 2)]
    [InlineData("void M(CardMovedEvent e) { switch (e.ToZone) { case ZoneType.Exile: var c = e.Card; break; } }", 1)]
    [InlineData("bool M(CardMovedEvent e, ZoneType to) => e.ToZone == to && e.Card != null;", 1)]
    [InlineData("void M(CardMovedEvent e) { if (e.ToZone != ZoneType.Hand) return; var c = e.Card; }", 1)]
    // A handler's closures are part of it.
    [InlineData("object? M(CardMovedEvent e) { if (e.ToZone != ZoneType.Hand) return null; Func<object> f = () => e.Card; return f(); }", 1)]
    // Entering the battlefield, leaving it, or no question about the destination.
    [InlineData("bool M(CardMovedEvent e) => e.ToZone == ZoneType.Battlefield && e.Card != null;", 0)]
    [InlineData("bool M(CardMovedEvent e) => e.ToZone != ZoneType.Battlefield && e.Card != null;", 0)]
    [InlineData("bool M(CardMovedEvent e) => e.ToZone is not ZoneType.Battlefield && e.Card != null;", 0)]
    [InlineData("bool M(CardMovedEvent e) => e.FromZone == ZoneType.Graveyard && e.Card != null;", 0)]
    // The two accessors that say which card is meant.
    [InlineData("bool M(CardMovedEvent e) => e.ToZone == ZoneType.Graveyard && e.ArrivedCard != e.DepartedCard;", 0)]
    // One handler's question is not another's.
    [InlineData("void M(CardMovedEvent e) { Func<bool> a = () => e.ToZone == ZoneType.Exile; Func<object> b = () => e.Card; }", 0)]
    public async Task DestinationCard(string member, int expected)
    {
        var diagnostics = await Run(
            $"using System; using Majik.Core.Events; using Majik.Core.Zones; class Zz {{ {member} }}");

        diagnostics.Where(d => d.Id == "MJKB07").Should().HaveCount(expected);
    }

    /// <summary>#4619 — engine code may not name a type of the card factories'
    /// namespace: not by a call, a constant, a constructor, a type argument, an
    /// alias or a <c>using</c>.</summary>
    [Theory]
    [InlineData("class Zz { object M() => Majik.Core.CardData.Factories.ZzFactory.Create(); }", 1)]
    [InlineData("class Zz { string M() => Majik.Core.CardData.Factories.ZzFactory.CardName; }", 1)]
    [InlineData("class Zz { object M() => new Majik.Core.CardData.Factories.ZzEffect(); }", 1)]
    [InlineData("class Zz { Majik.Core.CardData.Factories.ZzEffect? F; }", 1)]
    [InlineData("class Zz { object M() => typeof(Majik.Core.CardData.Factories.ZzFactory.Nested); }", 1)]
    [InlineData("class Zz { object M() => new Majik.Core.CardData.Factories.ZzOf<int>(); }", 1)]
    [InlineData("class Zz { string M() => nameof(Majik.Core.CardData.Factories.ZzFactory); }", 1)]
    [InlineData("using Z = Majik.Core.CardData.Factories.ZzFactory; class Zz { object M() => Z.Create(); }", 1)]
    [InlineData("using static Majik.Core.CardData.Factories.ZzFactory; class Zz { object M() => Create(); }", 1)]
    // The using alone, and each use under it.
    [InlineData("using Majik.Core.CardData.Factories; class Zz { }", 1)]
    [InlineData("using Majik.Core.CardData.Factories; class Zz { object M() => ZzFactory.Create(); }", 2)]
    // Documentation is not a dependency, and a name is not the type.
    [InlineData("/// <summary><see cref=\"Majik.Core.CardData.Factories.ZzFactory\"/></summary>\nclass Zz { }", 0)]
    [InlineData("class Zz { int ZzFactory = 1; int M() => ZzFactory; }", 0)]
    [InlineData("class Zz { string M() => \"ZzFactory\"; }", 0)]
    // Card code names the engine and other cards freely.
    [InlineData("namespace Majik.Core.CardData.Factories { class Other { object M() => ZzFactory.Create(); } }", 0)]
    [InlineData("namespace Majik.Core.CardData.Factories; class Other { object M() => new ZzEffect(); }", 0)]
    // A global using reaches the whole project, so card code may not declare one either.
    [InlineData("global using ZzA = Majik.Core.CardData.Factories.ZzFactory; namespace Majik.Core.CardData.Factories { class Other { } }", 1)]
    [InlineData("global using static Majik.Core.CardData.Factories.ZzFactory; namespace Majik.Core.CardData.Factories { class Other { } }", 1)]
    [InlineData("global using Majik.Core.CardData.Factories; namespace Majik.Core.CardData.Factories { class Other { } }", 1)]
    [InlineData("global using ZzA = Majik.Core.CardData.Factories.ZzFactory; class Zz { object M() => ZzA.Create(); }", 1)]
    public async Task CardFactoryReference(string source, int expected)
    {
        var diagnostics = await Run(source);

        diagnostics.Where(d => d.Id == "MJKB10").Should().HaveCount(expected);
    }

    /// <summary>The rule is the engine's: a project without the engine list
    /// (a test project, the bot) is not checked.</summary>
    [Fact]
    public async Task CardFactoryReference_IsTheEnginesRule()
    {
        var diagnostics = await Run(
            "class Zz { object M() => Majik.Core.CardData.Factories.ZzFactory.Create(); }", list: null);

        diagnostics.Where(d => d.Id == "MJKB10").Should().BeEmpty();
    }

    [Theory]
    [InlineData("object M() => new Recording();", 1)]
    [InlineData("void M() { Recording bus = new(); }", 1)]
    [InlineData("object M() => new Deeper();", 1)]
    // The type itself is RS0030's, by constructor id.
    [InlineData("object M() => new EventBus();", 0)]
    [InlineData("object M() => new object();", 0)]
    public async Task ServiceSubclass(string member, int expected)
    {
        var diagnostics = await Run(
            "using Majik.Core.Events; class Recording : EventBus { } class Deeper : Recording { } " +
            $"class Zz {{ {member} }}");

        diagnostics.Where(d => d.Id == "MJKB04").Should().HaveCount(expected)
            .And.OnlyContain(d => d.GetMessage(null).Contains("'new subclass of EventBus'"));
    }

    [Theory]
    [InlineData("ZoneService.ZoneService(IEventBus?, ReplacementBus?)", "new ZoneService")]
    [InlineData("EventBus.EventBus()", "new EventBus")]
    [InlineData("ICard.HasType(CardType)", "ICard.HasType(CardType)")]
    [InlineData("GameRegistryScope.PushForGame()", "GameRegistryScope.PushForGame()")]
    [InlineData("class test: Creature", "class test: Creature")]
    public void AConstructor_IsCountedByItsType(string symbol, string key) =>
        BannedApiBaselineSuppressor.KeyOf(symbol).Should().Be(key);

    [Fact]
    public async Task Funnel_IsNotCounted()
    {
        var diagnostics = await Run(TwoClassTests, funnels: "class test: Creature\tZz/Probe.cs\tthe funnel");

        diagnostics.Should().HaveCount(2).And.OnlyContain(d => d.IsSuppressed);
    }

    private const string Counted = """
        // stand-in CountedBans list
        M:Majik.Core.Events.EventBus.#ctor;Only GameBuilder constructs it
        E:Majik.Core.Game.EngineDiagnostics.Reported;use EngineDiagnostics.Collect
        M:Majik.Core.Cards.CardInternalExtensions.SetZone(Majik.Core.Cards.ICard,Majik.Core.Zones.ZoneType);use TestGame.Place
        """;

    private const string CountedUsings =
        "using System; using Majik.Core.Cards; using Majik.Core.Events; using Majik.Core.Zones; ";

    private const string TwoBuses = CountedUsings + "class Zz { object A() => new EventBus(); object B() => new EventBus(); }";

    [Theory]
    [InlineData("object M() => new EventBus();", "new EventBus", 1)]
    [InlineData("object M() => new Majik.Core.Events.EventBus();", "new EventBus", 1)]
    [InlineData("void M() { EventBus b = new(); }", "new EventBus", 1)]
    [InlineData("class Sub : EventBus { Sub() : base() { } }", "new EventBus", 1)]
    [InlineData("void M(Card c) => c.SetZone(ZoneType.Hand);", "CardInternalExtensions.SetZone(ICard, ZoneType)", 1)]
    [InlineData("void M(Card c) => CardInternalExtensions.SetZone(c, ZoneType.Hand);", "CardInternalExtensions.SetZone(ICard, ZoneType)", 1)]
    [InlineData("Action<ICard, ZoneType> M() => CardInternalExtensions.SetZone;", "CardInternalExtensions.SetZone(ICard, ZoneType)", 1)]
    [InlineData("void M(Card c) { c.SetZone(ZoneType.Hand); c.SetZone(ZoneType.Battlefield); }", "CardInternalExtensions.SetZone(ICard, ZoneType)", 2)]
    [InlineData("void M(Action h) => Majik.Core.Game.EngineDiagnostics.Reported += h;", "EngineDiagnostics.Reported", 1)]
    [InlineData("void M(Action h) { Majik.Core.Game.EngineDiagnostics.Reported += h; Majik.Core.Game.EngineDiagnostics.Reported -= h; }", "EngineDiagnostics.Reported", 2)]
    [InlineData("object M() => new object();", "", 0)]
    [InlineData("bool M(Card c) => c.Zone == ZoneType.Hand;", "", 0)]
    public async Task CountedBan_FindsEveryUse(string member, string key, int expected)
    {
        var diagnostics = await Run(CountedUsings + $"class Zz {{ {member} }}", counted: Counted);

        diagnostics.Where(d => d.Id == "MJKB05").Should().HaveCount(expected)
            .And.OnlyContain(d => d.GetMessage(null).Contains($"'{key}'"));
    }

    [Fact]
    public async Task CountedBan_FindsAnAliasedType()
    {
        var diagnostics = await Run(
            "using Bus = Majik.Core.Events.EventBus; class Zz { object M() => new Bus(); }", counted: Counted);

        diagnostics.Where(d => d.Id == "MJKB05").Should().ContainSingle();
    }

    /// <summary>#4671 — within its count, a file reports nothing at all (not a
    /// suppressed diagnostic: that is what made the build slow).</summary>
    [Fact]
    public async Task CountedBan_ReportsNothingWithinTheCount()
    {
        var diagnostics = await Run(TwoBuses, baseline: "new EventBus\tZz/Probe.cs\t2", counted: Counted);

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task CountedBan_ReportsEveryUse_WhenThereIsOneMore()
    {
        var diagnostics = await Run(TwoBuses, baseline: "new EventBus\tZz/Probe.cs\t1", counted: Counted);

        diagnostics.Should().HaveCount(2).And.OnlyContain(d => d.Id == "MJKB05" && !d.IsSuppressed);
    }

    [Theory]
    [InlineData("new EventBus\tOther.cs\t9")]
    [InlineData("new ZoneService\tZz/Probe.cs\t9")]
    public async Task CountedBan_IsPerSymbolAndFile(string row)
    {
        var diagnostics = await Run(TwoBuses, baseline: row, counted: Counted);

        diagnostics.Should().HaveCount(2).And.OnlyContain(d => !d.IsSuppressed);
    }

    [Fact]
    public async Task CountedBan_Funnel_ReportsNothing()
    {
        var diagnostics = await Run(TwoBuses, funnels: "new EventBus\tZz/Probe.cs\tthe funnel", counted: Counted);

        diagnostics.Should().BeEmpty();
    }

    /// <summary>A report build lists every use, the allowed ones suppressed, so
    /// scripts/banned-api-baseline.py counts them all.</summary>
    [Theory]
    [InlineData("new EventBus\tZz/Probe.cs\t2", true)]
    [InlineData("new EventBus\tZz/Probe.cs\t1", false)]
    public async Task CountedBan_InAReportBuild_ReportsEveryUse_ForTheSuppressor(string row, bool suppressed)
    {
        var diagnostics = await Run(TwoBuses, baseline: row, counted: Counted, report: true);

        diagnostics.Should().HaveCount(2).And.OnlyContain(d => d.Id == "MJKB05" && d.IsSuppressed == suppressed);
    }

    private const string TaskUsings = "using System; using System.Threading; using System.Threading.Tasks; ";

    [Theory]
    [InlineData("void M(Task t) => t.GetAwaiter().GetResult();", BlockingCallAnalyzer.GetResultSymbol)]
    [InlineData("int M(Task<int> t) => t.GetAwaiter().GetResult();", BlockingCallAnalyzer.GetResultSymbol)]
    [InlineData("void M(ValueTask t) => t.GetAwaiter().GetResult();", BlockingCallAnalyzer.GetResultSymbol)]
    [InlineData("void M(Task t) => t.ConfigureAwait(false).GetAwaiter().GetResult();", BlockingCallAnalyzer.GetResultSymbol)]
    [InlineData("int M(ValueTask<int> t) => t.ConfigureAwait(false).GetAwaiter().GetResult();", BlockingCallAnalyzer.GetResultSymbol)]
    [InlineData("int M(Task<int> t) => t.Result;", BlockingCallAnalyzer.ResultSymbol)]
    [InlineData("int M(ValueTask<int> t) => t.Result;", BlockingCallAnalyzer.ResultSymbol)]
    [InlineData("void M(Task t) => t.Wait();", BlockingCallAnalyzer.WaitSymbol)]
    [InlineData("void M(Task t) => Task.WaitAll(t);", BlockingCallAnalyzer.WaitSymbol)]
    [InlineData("void M(Task t) => Task.WaitAny(t);", BlockingCallAnalyzer.WaitSymbol)]
    [InlineData("async void M() => await Task.Yield();", BlockingCallAnalyzer.AsyncVoidSymbol)]
    [InlineData("void M() { async void L() => await Task.Yield(); L(); }", BlockingCallAnalyzer.AsyncVoidSymbol)]
    [InlineData("Action M() => async () => await Task.Yield();", BlockingCallAnalyzer.AsyncVoidSymbol)]
    public async Task BlockingCall(string member, string key)
    {
        var diagnostics = await Run(TaskUsings + $"class Zz {{ {member} }}");

        diagnostics.Should().ContainSingle(d => d.Id == "MJKB06")
            .Which.GetMessage(null).Should().Contain($"'{key}'");
    }

    [Theory]
    [InlineData("async Task M(Task t) => await t;")]
    [InlineData("Func<Task> M() => async () => await Task.Yield();")]
    [InlineData("string Result => \"\"; string M() => Result;")]
    [InlineData("void M(SemaphoreSlim gate) => gate.Wait();")]
    public async Task BlockingCall_LeavesAwaitedAndUnrelatedMembers(string member)
    {
        var diagnostics = await Run(TaskUsings + $"class Zz {{ {member} }}");

        diagnostics.Should().BeEmpty();
    }

    [Theory]
    [InlineData("GetAwaiter().GetResult()\tZz/Probe.cs\t1", true)]
    [InlineData("GetAwaiter().GetResult()\tOther.cs\t1", false)]
    public async Task BlockingCall_IsCountedInTheBaseline(string row, bool suppressed)
    {
        var diagnostics = await Run(
            TaskUsings + "class Zz { void M(Task t) => t.GetAwaiter().GetResult(); }", baseline: row);

        diagnostics.Should().ContainSingle().Which.IsSuppressed.Should().Be(suppressed);
    }

    [Fact]
    public async Task BlockingCall_IsTheEnginesRule()
    {
        var diagnostics = await Run(
            TaskUsings + "class Zz { void M(Task t) => t.Wait(); }", list: GuardLists.Tests);

        diagnostics.Should().BeEmpty();
    }

    private const string PlayerUsings =
        "using System; using System.Linq; using System.Collections.Generic; using Majik.Core.Players; using Majik.Core.Cards; ";

    /// <summary>#4782 — one player taken from several without saying which.</summary>
    [Theory]
    [InlineData("Player M(IReadOnlyList<Player> all, Player me) => all.First(p => p != me);")]
    [InlineData("Player? M(IReadOnlyList<Player> all, Player me) => all.FirstOrDefault(p => !ReferenceEquals(p, me));")]
    [InlineData("Player? M(IEnumerable<Player> opponents) => opponents.FirstOrDefault();")]
    [InlineData("Player M(IEnumerable<Player> opponents) => opponents.Single(p => !p.HasLost);")]
    [InlineData("Player? M(List<Player> all, Player me) => all.Find(p => p != me);")]
    [InlineData("Player M(IReadOnlyList<Player> opponents) => opponents[0];")]
    [InlineData("Player M(Player[] players) => players[1];")]
    [InlineData("Player? M(IReadOnlyList<Player> all, Player me) { foreach (var p in all) if (p != me) return p; return null; }")]
    [InlineData("Player? M(IReadOnlyList<Player> all, Player me) { Player? found = null; foreach (var p in all) if (p != me) { found = p; break; } return found; }")]
    public async Task OnePlayerPick(string member)
    {
        var diagnostics = await Run(PlayerUsings + $"class Zz {{ {member} }}");

        diagnostics.Should().ContainSingle(d => d.Id == "MJKB08")
            .Which.GetMessage(null).Should().Contain($"'{OnePlayerPickAnalyzer.Symbol}'");
    }

    [Theory]
    // It says which player it means.
    [InlineData("Player M(IReadOnlyList<Player> all, int id) => all.First(p => p.Id == id);")]
    [InlineData("Player M(IReadOnlyList<Player> all, Player me) => all.First(p => ReferenceEquals(p, me));")]
    [InlineData("Player M(IReadOnlyList<Player> all, Card card) => all.First(p => p.Hand.Contains(card));")]
    [InlineData("Player? M(IReadOnlyList<Player> all, Player me) { foreach (var p in all) if (p == me) return p; return null; }")]
    [InlineData("Player M(IReadOnlyList<Player> seats, int turn) => seats[turn % seats.Count];")]
    // There is only the one.
    [InlineData("Player? M(IReadOnlyList<Player> left) => left.Count == 1 ? left[0] : null;")]
    [InlineData("Player? M() { var held = new Player?[] { null }; return held[0]; }")]
    // Every one of them, or a write.
    [InlineData("int M(IReadOnlyList<Player> all, Player me) => all.Where(p => p != me).Count();")]
    [InlineData("void M(Player[] seats, Player p) => seats[0] = p;")]
    [InlineData("Card? M(Player p) => p.Hand.FirstOrDefault();")]
    public async Task OnePlayerPick_LeavesAPickThatSaysWhich(string member)
    {
        var diagnostics = await Run(PlayerUsings + $"class Zz {{ {member} }}");

        diagnostics.Should().BeEmpty();
    }

    [Theory]
    [InlineData("one player of several	Zz/Probe.cs	1", true)]
    [InlineData("one player of several	Other.cs	1", false)]
    public async Task OnePlayerPick_IsCountedInTheBaseline(string row, bool suppressed)
    {
        var diagnostics = await Run(
            PlayerUsings + "class Zz { Player M(IReadOnlyList<Player> o) => o[0]; }", baseline: row);

        diagnostics.Should().ContainSingle().Which.IsSuppressed.Should().Be(suppressed);
    }

    [Fact]
    public async Task OnePlayerPick_IsTheEnginesRule()
    {
        var diagnostics = await Run(
            PlayerUsings + "class Zz { Player M(IReadOnlyList<Player> o) => o[0]; }", list: GuardLists.Tests);

        diagnostics.Should().BeEmpty();
    }

    /// <summary>#4784 — the bot takes the engine's rule without the engine's
    /// lists.</summary>
    [Fact]
    public async Task OnePlayerPick_IsSwitchedOnAlone()
    {
        var diagnostics = await Run(
            PlayerUsings + "class Zz { Player M(IReadOnlyList<Player> o) => o[0]; }", list: GuardLists.PlayerPick);

        diagnostics.Should().ContainSingle(d => d.Id == "MJKB08");
    }

    private const string PayProbe = """
        using System;
        interface IZzCost { void Pay(); }
        class ZzSacrifice : IZzCost { public virtual void Pay() { } }
        class ZzBigger : ZzSacrifice { public override void Pay() { } }
        class ZzNotACost { public void Pay() { } }

        """;

    /// <summary>#4599 — a banned interface member covers every way to call it:
    /// a cost is paid through its own class as often as through the interface.</summary>
    [Theory]
    [InlineData("void M(IZzCost c) => c.Pay();", 1)]
    [InlineData("void M(ZzSacrifice c) => c.Pay();", 1)]
    [InlineData("void M(ZzBigger c) => c.Pay();", 1)]
    [InlineData("void M<T>(T c) where T : IZzCost => c.Pay();", 1)]
    [InlineData("Action M(ZzSacrifice c) => c.Pay;", 1)]
    [InlineData("void M(ZzNotACost c) => c.Pay();", 0)]
    public async Task CountedBan_OfAnInterfaceMember_CoversWhatImplementsIt(string member, int expected)
    {
        var diagnostics = await Run(PayProbe + $"class Zz {{ {member} }}", counted: "M:IZzCost.Pay;Pay through Payment");

        diagnostics.Where(d => d.Id == "MJKB05").Should().HaveCount(expected)
            .And.OnlyContain(d => d.GetMessage(null).Contains("'IZzCost.Pay()'"));
    }

    /// <param name="list">The ban list the project is given, which decides the
    /// rules that run.</param>
    /// <param name="counted">A CountedBans list, for MJKB05.</param>
    /// <param name="report">A report build (BannedApiReport=true).</param>
    private static async Task<ImmutableArray<Diagnostic>> Run(
        string source, string baseline = "", string funnels = "", string? list = GuardLists.Engine,
        string? counted = null, bool report = false, string? entry = null)
    {
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Where(p => Path.GetFileName(p).StartsWith("System.", StringComparison.Ordinal))
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p));
        var compilation = CSharpCompilation.Create(
            "ZzProbe",
            new[]
            {
                CSharpSyntaxTree.ParseText(Engine, path: "C:/zz/Project/Engine.cs"),
                CSharpSyntaxTree.ParseText(Cards, path: "C:/zz/Project/CardData/Factories/ZzFactory.cs"),
                CSharpSyntaxTree.ParseText(source, path: File),
            },
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Should().BeEmpty();

        var files = ImmutableArray.Create<AdditionalText>(
            new Text("C:/zz/Project/" + BannedApiBaselineSuppressor.BaselineFile, baseline),
            new Text("C:/zz/Project/" + BannedApiBaselineSuppressor.FunnelsFile, funnels));
        if (list is not null) files = files.Add(new Text("C:/zz/Analyzers/" + list, ""));
        if (counted is not null) files = files.Add(new Text("C:/zz/Analyzers/CountedBans.Probe.txt", counted));
        if (entry is not null) files = files.Add(new Text("awaited-entry-sites.tsv", entry));
        var options = new CompilationWithAnalyzersOptions(
            new AnalyzerOptions(files, new ReportOption(report)),
            onAnalyzerException: null,
            concurrentAnalysis: true,
            logAnalyzerExecutionTime: false,
            reportSuppressedDiagnostics: true);

        var diagnostics = await compilation
            .WithAnalyzers(
                ImmutableArray.Create<DiagnosticAnalyzer>(
                    new ClassTypeTestAnalyzer(), new RawSetterAnalyzer(), new CardKeyedTableAnalyzer(),
                    new ServiceSubclassAnalyzer(), new CountedBanAnalyzer(), new BlockingCallAnalyzer(),
                    new DestinationCardAnalyzer(), new OnePlayerPickAnalyzer(), new CardLambdaAnalyzer(),
                    new CardFactoryReferenceAnalyzer(), new DefinitionSwitchAnalyzer(), new CardTextReferenceAnalyzer(),
                    new AwaitedEntryAnalyzer(), new AwaitedDepartureAnalyzer(), new BannedApiBaselineSuppressor()),
                options)
            .GetAllDiagnosticsAsync();

        diagnostics.Where(d => d.Id == "AD0001").Should().BeEmpty();
        return diagnostics.Where(d => d.Id.StartsWith("MJKB", StringComparison.Ordinal)).ToImmutableArray();
    }

    private sealed class ReportOption(bool report) : AnalyzerConfigOptionsProvider
    {
        private static readonly AnalyzerConfigOptions None = new Options(ImmutableDictionary<string, string>.Empty);

        public override AnalyzerConfigOptions GlobalOptions { get; } = new Options(report
            ? ImmutableDictionary<string, string>.Empty.Add("build_property.BannedApiReport", "true")
            : ImmutableDictionary<string, string>.Empty);

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => None;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => None;

        private sealed class Options(ImmutableDictionary<string, string> values) : AnalyzerConfigOptions
        {
            public override bool TryGetValue(string key, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? value) =>
                values.TryGetValue(key, out value);
        }
    }

    private sealed class Text(string path, string content) : AdditionalText
    {
        public override string Path => path;

        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(content);
    }
}
