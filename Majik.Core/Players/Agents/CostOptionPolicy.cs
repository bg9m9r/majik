using Majik.Core.Cards;
using Majik.Core.Costs;

namespace Majik.Core.Players.Agents;

/// <summary>
/// CR 601.2b — how a bot answers "which option of this 'or' cost do you pay?"
/// (<see cref="BotIntent.CostOption"/>, <see cref="IChooseCostOption"/>). It
/// keeps the order the costs used before the option was asked: the first
/// option offered that is not mana (a card or a permanent the bot can spare
/// rather than mana it may need), else the first option.
/// </summary>
public static class CostOptionPolicy
{
    /// <summary>Answer a cost-option request; false for any other request.</summary>
    public static bool TryChoose(ChoiceRequest request, out IReadOnlyList<object> answer)
    {
        ArgumentNullException.ThrowIfNull(request);
        var options = (request.Candidates ?? Array.Empty<object>()).OfType<CostOption>().ToList();
        if (!request.Intent.HasAny(BotIntent.CostOption) || options.Count == 0)
        {
            answer = Array.Empty<object>();
            return false;
        }
        answer = new object[] { options.FirstOrDefault(o => !o.IsMana) ?? options[0] };
        return true;
    }
}
