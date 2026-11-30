using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;

namespace Majik.Core.Game;

/// <summary>
/// CR 601.2h / 602.2b / 701.21a — a cost that sacrifices permanents the player
/// chooses (<see cref="ISacrificeChoiceCost"/>: "Sacrifice a creature",
/// "Sacrifice another creature", "Sacrifice a Food", "Sacrifice two
/// artifacts", a spell's "As an additional cost … sacrifice a creature") is
/// chosen before it is paid. Paying is synchronous and has no agent, so the
/// flow asks first, through the shared choice
/// (<see cref="SacrificeChoice.ChooseForCostAsync"/>, a PickOne or PickN
/// <c>ChoiceCommand</c> with Cancel — no new wire contract), and stamps the
/// pick on the cost.
///
/// <para>Called by every place a cost is paid: activation dispatch
/// (<c>GameFacade.DispatchActivate</c>, <c>TurnDriver.DispatchActivate</c>),
/// mana abilities activated while paying, and the additional costs of a spell
/// (<see cref="AdditionalCostChooserPrompt"/>). A cancel throws
/// <see cref="CastCancelledException"/> before anything is paid, which backs
/// out of the cast or activation (CR 732.1).</para>
/// </summary>
public static class SacrificeCostPrompt
{
    /// <summary>Ask for every sacrifice choice among <paramref name="ability"/>'s costs.</summary>
    public static async Task ChooseSacrificesAsync(
        Player actor,
        IActivatedAbility ability,
        IPlayerAgent agent,
        GameContext ctx,
        CancellationToken ct = default)
    {
        if (actor == null || ability == null || agent == null) return;
        foreach (var cost in ability.Costs)
        {
            if (cost is ISacrificeChoiceCost choice)
                await ChooseAsync(choice, cost.Description, actor, ability.Source, agent, ctx, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Ask <paramref name="actor"/> which permanents <paramref name="cost"/>
    /// sacrifices and stamp them on it. No eligible permanent leaves the cost
    /// alone (the affordability check rejects that case).
    /// </summary>
    public static async Task ChooseAsync(
        ISacrificeChoiceCost cost,
        string costText,
        Player actor,
        object? source,
        IPlayerAgent agent,
        GameContext ctx,
        CancellationToken ct = default)
    {
        var eligible = cost.EligiblePermanents(actor);
        if (eligible.Count == 0) return;
        var count = Math.Max(1, cost.SacrificeCount);
        var what = count == 1 ? "a permanent" : $"{count} permanents";
        var picks = await SacrificeChoice.ChooseForCostAsync(agent, ctx, eligible, count,
                $"Choose {what} to sacrifice ({costText})", source, ct)
            .ConfigureAwait(false);
        cost.ChoosePermanents(picks ?? throw new CastCancelledException());
    }
}
