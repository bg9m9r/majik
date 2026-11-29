using Xunit;

namespace Majik.Bot.Tests.FullGameGate;

/// <summary>
/// Test classes that install the process-wide
/// <c>GameFacade.OnEventHandlerError</c> hook (through
/// <see cref="FullGameGateRunner.CaptureHandlerFaults"/> or directly). They
/// share one collection and do not run in parallel, so one class never sees
/// the hook another class installed (issue 3591).
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class HandlerHookCollection
{
    public const string Name = "GameFacade handler hook";
}