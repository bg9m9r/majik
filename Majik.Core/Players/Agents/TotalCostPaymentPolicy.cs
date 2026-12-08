using Majik.Core.Cards;

namespace Majik.Core.Players.Agents;

/// <summary>
/// CR 702.51a / 702.66a / 702.126a — how a bot answers "what pays part of this
/// spell's total cost" (<see cref="Majik.Core.Costs.TotalCostPayments"/>):
/// everything that costs it nothing (every offered graveyard card for delve, a
/// permanent with nothing else to do for improvise and convoke), and beyond
/// that only what its mana cannot pay. The candidates arrive in the order to
/// give them up, so the answer is their first cards. Shared by both bot agents.
/// </summary>
public static class TotalCostPaymentPolicy
{
    public static bool TryChoose(ChoiceRequest request, out IReadOnlyList<object> answer)
    {
        ArgumentNullException.ThrowIfNull(request);
        answer = Array.Empty<object>();
        if (request.PaysPartOfTotal is not { } hint || !request.Intent.HasAny(BotIntent.TotalCostPayment)) return false;

        var candidates = request.Candidates ?? Array.Empty<object>();
        var take = Math.Clamp(Math.Max(hint.Needed, hint.Free), 0, Math.Min(request.Max, candidates.Count));
        answer = candidates.Take(take).ToList();
        return true;
    }
}
