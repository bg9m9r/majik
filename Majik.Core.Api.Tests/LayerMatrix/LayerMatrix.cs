using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Xunit.Sdk;

namespace Majik.Core.Api.Tests.LayerMatrix;

/// <summary>
/// #4466 — the CR 613 layer test matrix (structural review, umbrella
/// <c>docs/superpowers/specs/2026-12-07-engine-structural-review.md</c> section 2.3):
/// every row is a real game through <see cref="GameFacade"/>, cards in real
/// zones, effects made by casting and resolving. Each test states the rules'
/// answer. Where today's engine gives another answer the assertions are
/// wrapped in <see cref="ExpectedFailure.Because"/>, mapped to an issue: the
/// test passes while the engine is wrong and fails the day it becomes right,
/// so the list of expected failures only shrinks.
/// </summary>
internal static class ExpectedFailure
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
        catch (Exception)
        {
            return; // still wrong today, as recorded in #issue
        }
        throw new XunitException(
            $"Expected failure bg9m9r/majik#{issue} now passes: remove the ExpectedFailure marker from this test " +
            $"(the list only shrinks) and update #{issue}.");
    }
}

/// <summary>The issues the expected failures map to.</summary>
internal static class LayerIssues
{
    /// <summary>Deck-built Magus of the Moon / Leyline of the Guildpact wire no effect (not migrated to the build context).</summary>
    public const int MagusAndLeylineNotWired = 3654;
    /// <summary>Tarmogoyf's CDA works only on the battlefield (CR 604.3).</summary>
    public const int CdaInAllZones = 4432;
    // Filed by #4466 (numbers set when filed).
    public const int Dependency = 0;
    public const int DryadArborBloodMoon = 0;
}

internal static class Look
{
    /// <summary>The card as Alice's client sees it, in whatever zone it is.</summary>
    public static CardSnapshotDto At(LiveTable t, ICard c) =>
        t.Facade.GetStateFor(t.Alice.Id)!.Players
            .SelectMany(p => p.Battlefield.Cards.Concat(p.Hand.Cards).Concat(p.Graveyard.Cards).Concat(p.Exile.Cards))
            .Single(x => x.InstanceId == c.InstanceId);

    /// <summary>Like <see cref="LiveTable.InMain"/>, but only at a full priority
    /// prompt (one that accepts a cast), not at the mana-ability window inside a cast.</summary>
    public static Func<PromptDto, Commands.GameCommand?> Main(LiveTable t, params Func<Commands.GameCommand?>[] steps)
    {
        var next = 0;
        return p =>
        {
            if (next >= steps.Length || !t.AliceTurn || !t.IsMain || t.StackCount > 0
                || !p.ExpectedKinds.Contains(nameof(Commands.CastSpellCommand))) return null;
            return steps[next++]();
        };
    }

    public static string[] Wastes(int n) => Enumerable.Repeat("Wastes", n).ToArray();

    public static string[] Of(string name, int n) => Enumerable.Repeat(name, n).ToArray();
}
