using Majik.Core.CardData;
using Xunit.Sdk;

namespace Majik.TestSupport;

/// <summary>
/// The marker for a real-game test that casts a card the engine refuses for
/// now (<see cref="CardImplementation"/>; #4825: a card with a way to cast
/// that is never offered is refused). While the card is refused the cast is
/// rejected, so the test's assertions fail, and the marked test passes. The
/// day the card is playable again the test runs as written, with nothing to
/// remove first, so no proof of the card's text is lost while it is refused.
/// </summary>
public static class RefusedCard
{
    /// <summary>
    /// Runs <paramref name="test"/>, which casts <paramref name="cardName"/>
    /// in a real game. Refused card: the test must fail on an assertion (any
    /// other exception escapes, so a marker cannot pass on a broken setup).
    /// Playable card: the test is run as written.
    /// </summary>
    public static async Task WhileRefusedAsync(string cardName, Func<Task> test)
    {
        ArgumentNullException.ThrowIfNull(test);
        // A harness game plays a card that is only unproved (#4884): the marker is
        // for a card another rule refuses.
        if (CardImplementation.IsImplementedInFull(cardName, out var refusal))
        {
            await test();
            return;
        }
        try
        {
            await test();
        }
        catch (XunitException)
        {
            return;
        }
        throw new XunitException(
            $"{cardName} is refused ({refusal}), yet a test that casts it in a real game passes: " +
            "the refusal does not reach this cast, or the test does not cast the card (remove the marker).");
    }
}
