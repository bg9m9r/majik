namespace Majik.TestSupport;

/// <summary>
/// The bound on a test's wait for a game, a prompt or a task (#5136, #5219).
/// The test waits for the thing itself; this only stops a hung one from hanging
/// the run. A loaded machine makes a game slow, not stuck, so the length is one
/// no healthy game gets near.
/// </summary>
public static class HangGuard
{
    public static readonly TimeSpan Bound = TimeSpan.FromMinutes(5);
}
