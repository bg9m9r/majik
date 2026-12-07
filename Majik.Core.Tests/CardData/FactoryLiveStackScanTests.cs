using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Game;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// The card-name dispatcher builds every card through its one-argument
/// <c>Create(owner)</c>, so anything a factory captures as <c>null</c> there
/// (the stack, the turn state) is null in every real game. An effect that
/// checks the captured value for null and returns early then does nothing,
/// silently (issue 3585: five counter cards; issue 3554: Chalice of the Void).
/// The live value belongs on the resolution context
/// (<see cref="OracleSpellBinder.LiveStack"/>, <c>ctx.Game?.TurnState</c>).
///
/// <para>This scan fails on a new factory with that shape, and on a listed
/// factory that no longer has it (fixed: remove it from the list, so the list
/// cannot go stale).</para>
/// </summary>
public class FactoryLiveStackScanTests
{
    private readonly TestGame _game = new();

    // Issue 3594: effects that need the stack and capture a null one.
    private static readonly string[] KnownCapturedNullStack =
    {
        // #3952 fixed Cursecatcher, Mage's Attendant and Unsettled Mariner.
        // #4001 fixed Boromir, Glen Elendra Archmage, Kozilek, Muck Drubb,
        // Nimble Obstructionist, Pyromancer Ascension, Sea Gate Stormcaller and
        // Vexing Bauble: their effects read the resolving game's stack.
        "HydroelectricSpecimenFactory", "VenserShaperSavantFactory",
        "VoiceOfResurgenceFactory",
    };

    // Issue 3593: storm and other turn-state readers that capture a null one.
    private static readonly string[] KnownCapturedNullTurnState =
    {
        "BrainFreezeFactory", "DampingSphereFactory", "EmptyTheWarrensFactory", "FlusterstormFactory",
        "GalvanicRelayFactory", "GrapeshotFactory", "HollowOneFactory", "StormscaleScionFactory",
        "TendrilsOfAgonyFactory",
    };

    // A null check on the captured `stack` variable itself (not `liveStack`,
    // not `ctx.Stack`).
    private static readonly Regex StackNullCheck = new(
        @"(?<![\w.])stack\s*(==|!=)\s*null|(?<![\w.])stack\s+is\s+(not\s+)?null|(?<![\w.])stack\?\.");
    private static readonly Regex CreateWithNullStack = new(@"\bCreate\([^;]*\bstack:\s*null");
    private static readonly Regex BuiltWithNullTurnState = new(
        @"StormHelper\.Build\([^;]*\b(stack|turnState):\s*null|\bCreate\([^;]*\bturnState:\s*null");
    private static readonly Regex ReadsLiveTurnState = new(@"Game\??\.TurnState\b");

    [Fact]
    public void NoDispatchedFactory_NullChecksAStackItWasBuiltWithout()
    {
        var found = Scan((code) => CreateWithNullStack.IsMatch(code) && StackNullCheck.IsMatch(code));

        found.Except(KnownCapturedNullStack).Should().BeEmpty(
            "a dispatcher-built card has no stack: read it with OracleSpellBinder.LiveStack(stack, ctx, name)");
        KnownCapturedNullStack.Except(found).Should().BeEmpty(
            "a listed factory no longer has the shape: remove it from the list (issue 3594)");
    }

    [Fact]
    public void NoDispatchedFactory_ReadsATurnStateItWasBuiltWithout()
    {
        var found = Scan((code) => BuiltWithNullTurnState.IsMatch(code) && !ReadsLiveTurnState.IsMatch(code));

        found.Except(KnownCapturedNullTurnState).Should().BeEmpty(
            "a dispatcher-built card has no turn state: read the live one off the game (ctx.Game?.TurnState)");
        KnownCapturedNullTurnState.Except(found).Should().BeEmpty(
            "a listed factory no longer has the shape: remove it from the list (issue 3593)");
    }

    // Issue 3613: a permission to play an exiled card ("until end of turn",
    // "until the end of your next turn") whose expiry is scheduled only when
    // a bus was captured at construction never ends in a real game.
    private static readonly Regex GrantsExilePlay = new(@"\.GrantRuntimeExile(Cast|LandPlay)\(");
    // An early return, or a guard on the expiry, keyed on the captured bus.
    private static readonly Regex CapturedBusNullCheck = new(
        @"(?<![\w.])eventBus\s*(==\s*null|is\s+null)\s*\)\s*return|(?<![\w.])eventBus\s*(!=\s*null|is\s+not\s+null)\s*&&");
    private static readonly Regex OwnStepSubscription = new(@"Action<StepStartedEvent>");
    private static readonly Regex ResolvesLiveBus = new(@"ExilePlayPermission\.(LiveBus|ScheduleRevocation|GrantUntil)\(");

    [Fact]
    public void NoDispatchedFactory_SchedulesAnExilePlayExpiryOnlyWhenBuiltWithABus()
    {
        var found = Scan(code => GrantsExilePlay.IsMatch(code)
            && (CapturedBusNullCheck.IsMatch(code) || (OwnStepSubscription.IsMatch(code) && !ResolvesLiveBus.IsMatch(code))));

        found.Should().BeEmpty(
            "a dispatcher-built card has no captured bus: schedule the expiry with ExilePlayPermission.ScheduleRevocation " +
            "(or resolve the bus with ExilePlayPermission.LiveBus) when the grant is stamped (issue 3613)");
    }

    [Fact]
    public void LiveStack_WithNoStackAnywhere_ReportsAContainedFault_InsteadOfSkippingSilently()
    {
        var reports = new List<(Exception Ex, string Context)>();
        void Record(Exception ex, string context) => reports.Add((ex, context));
        EngineDiagnostics.Reported += Record;
        try
        {
            var stack = OracleSpellBinder.LiveStack(null, ResolutionContext.Legacy, "Some Card");

            stack.Should().BeNull();
            reports.Should().ContainSingle(r => r.Context == "Some Card")
                .Which.Ex.Message.Should().Contain("no stack");
        }
        finally
        {
            EngineDiagnostics.Reported -= Record;
        }
    }

    [Fact]
    public void LiveStack_PrefersTheCapturedStack_AndReportsNothing()
    {
        var reports = 0;
        void Record(Exception _, string __) => reports++;
        var captured = _game.Services.Stack;
        EngineDiagnostics.Reported += Record;
        try
        {
            OracleSpellBinder.LiveStack(captured, ResolutionContext.Legacy, "Some Card").Should().BeSameAs(captured);
        }
        finally
        {
            EngineDiagnostics.Reported -= Record;
        }
        reports.Should().Be(0);
    }

    private static List<string> Scan(Func<string, bool> offends)
    {
        var dir = Path.Combine(CoreProjectRoot(), "CardData", "Factories");
        Directory.Exists(dir).Should().BeTrue($"expected factories dir at {dir}");
        var found = new List<string>();
        foreach (var file in Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories))
        {
            var code = string.Join("\n", File.ReadAllLines(file).Select(l =>
            {
                var i = l.IndexOf("//", StringComparison.Ordinal);
                return i >= 0 ? l[..i] : l;
            }));
            if (!code.Contains("[CardName(", StringComparison.Ordinal)) continue;
            if (offends(code)) found.Add(Path.GetFileNameWithoutExtension(file));
        }
        return found;
    }

    private static string CoreProjectRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.Core.Tests.csproj")))
        {
            dir = dir.Parent;
        }
        var testRoot = dir?.FullName
            ?? throw new InvalidOperationException("Could not locate Majik.Core.Tests project root.");
        return Path.Combine(Directory.GetParent(testRoot)!.FullName, "Majik.Core");
    }
}
