using Xunit.Sdk;

namespace Majik.TestSupport;

/// <summary>
/// The marker for a rules answer the engine gets wrong today (#4466): the test
/// states the rules' answer, wraps it, and maps it to an issue. It passes while
/// the engine is wrong and fails the day it becomes right, so the list of
/// expected failures only shrinks.
/// </summary>
public static class ExpectedFailure
{
    /// <summary>
    /// Runs <paramref name="ruleAnswer"/>, the rules' answer. While it fails
    /// (issue <paramref name="issue"/> open) the test passes; once it passes,
    /// the test fails and asks for the marker to be removed.
    /// </summary>
    public static void Because(int issue, Action ruleAnswer)
    {
        try
        {
            ruleAnswer();
        }
        catch (XunitException)
        {
            // An assertion failed: still wrong today, as recorded in #issue. Only
            // assertion failures count; anything else (a null snapshot because a
            // setup step never ran, a bad cast) escapes and fails the test, so a
            // marker cannot pass vacuously.
            return;
        }
        throw new XunitException(
            $"Expected failure Majik-Gaming-LLC/majik#{issue} now passes: remove the ExpectedFailure marker from this test " +
            $"(the list only shrinks) and update #{issue}.");
    }
}
