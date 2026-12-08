using System.Reflection;
using Majik.Core.Api;
using Majik.Core.Game;
using Xunit.Sdk;

[assembly: Majik.Core.Api.Tests.FailOnUnexpectedContainedFault]

namespace Majik.Core.Api.Tests;

/// <summary>
/// Opt-in for a test (or test class) that deliberately provokes an engine
/// fault the facade contains (see <see cref="GameFacade.OnEngineDiagnostic"/>).
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class)]
public sealed class ExpectsContainedFaultAttribute : Attribute
{
}

/// <summary>
/// Opt-in for a test (or test class) whose scripted seat deliberately answers
/// with something its question does not allow, to prove it is refused (#4610).
/// The channel reports each such answer of a bot seat; those reports are
/// expected only for the kinds of decision named (<paramref name="decision"/>
/// and <paramref name="more"/>): an illegal answer to any other decision, and
/// every other contained fault, still fails the test.
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class)]
public sealed class ExpectsRefusedAnswerAttribute(Type decision, params Type[] more) : Attribute
{
    /// <summary>The decision records whose refused answers the test provokes.</summary>
    public IReadOnlyList<Type> Decisions { get; } = [decision, .. more];

    internal bool Covers(Majik.Core.Decisions.IllegalAnswerException illegal) =>
        Decisions.Any(kind => kind.IsInstanceOfType(illegal.Refused.Decision));
}

/// <summary>
/// Production contains some engine faults (a card's gate throwing while a
/// prompt's legal-action hint is built, a fault while a concession unwinds)
/// and only reports them. In tests that would hide real defects, so every test
/// in this assembly fails if a contained fault was reported on its async flow,
/// unless it is marked <see cref="ExpectsContainedFaultAttribute"/>.
/// Faults raised on flows the test did not start (e.g. inside a test host's
/// request pipeline) are no test's: they only reach the host's sink or Trace.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly | AttributeTargets.Class | AttributeTargets.Method)]
public sealed class FailOnUnexpectedContainedFaultAttribute : BeforeAfterTestAttribute
{
    private static readonly AsyncLocal<FaultCollector?> Current = new();

    public override void Before(MethodInfo methodUnderTest) => Current.Value = EngineDiagnostics.Collect();

    public override void After(MethodInfo methodUnderTest)
    {
        var collector = Current.Value;
        Current.Value = null;
        if (collector is null) return;
        collector.Dispose();
        var faults = collector.Faults;
        if ((methodUnderTest.GetCustomAttribute<ExpectsRefusedAnswerAttribute>()
                ?? methodUnderTest.DeclaringType?.GetCustomAttribute<ExpectsRefusedAnswerAttribute>()) is { } refused)
        {
            faults = faults.Where(f => f.Exception is not Majik.Core.Decisions.IllegalAnswerException illegal
                || !refused.Covers(illegal)).ToArray();
        }
        if (faults.Count == 0) return;
        if (methodUnderTest.GetCustomAttribute<ExpectsContainedFaultAttribute>() != null
            || methodUnderTest.DeclaringType?.GetCustomAttribute<ExpectsContainedFaultAttribute>() != null)
        {
            return;
        }
        throw new XunitException(
            "The engine reported contained fault(s) this test did not expect (mark it [ExpectsContainedFault] if intended):"
            + Environment.NewLine + string.Join(Environment.NewLine, faults));
    }
}
