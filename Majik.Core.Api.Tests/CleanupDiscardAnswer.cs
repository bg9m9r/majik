using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;

namespace Majik.Core.Api.Tests;

/// <summary>
/// CR 514.1 — a seat whose hand is over its maximum at cleanup is asked to
/// discard exactly the excess (a <c>PickN</c> choice labelled "Discard N
/// card(s) ..."). Test seats that do not care which cards go answer with the
/// first candidates.
/// </summary>
internal static class CleanupDiscardAnswer
{
    public static bool IsCleanupDiscard(PromptDto p) =>
        p.ChoiceView is { Kind: "PickN" } && p.Label?.StartsWith("Discard ", StringComparison.Ordinal) == true;

    /// <summary>The first <c>Min</c> hand cards, or null when the prompt is
    /// not the cleanup discard.</summary>
    public static ChoiceCommand? For(PromptDto p) =>
        IsCleanupDiscard(p) && p.Candidates is { } hand
            ? new ChoiceCommand(p.ChoiceView!.Kind, hand.Take(p.ChoiceView.Min).Select(c => c.InstanceId).ToList())
            : null;
}
