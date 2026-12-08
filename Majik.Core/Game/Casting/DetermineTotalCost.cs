using System.Collections.Immutable;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Payments;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.Game.Casting;

/// <summary>
/// CR 601.2f — the total cost, from everything announced above: the mana cost
/// or the alternative cost, plus X, additional costs and increases, less
/// reductions, then minimums. Locked in here; the one total of the cast.
/// </summary>
internal sealed class DetermineTotalCost : ICastStage
{
    public string Rule => "601.2f";

    public Task<CastProposal> RunAsync(CastProposal proposal, CastStageContext context, CancellationToken ct)
    {
        var (card, caster) = (proposal.Card, proposal.Caster);
        // CR 609.4b — a cast from exile under a grant that lets mana be spent
        // as though it were of any colour (Robber of the Rich).
        var anyColor = proposal.Alternative is ExileCastAlternativeCost
            && card is Card granted
            && granted.RuntimeExileCastSpendAsAnyColor
            && ReferenceEquals(granted.RuntimeExileCastAllowedCaster, caster);
        var total = TotalCost.ForCast(card, caster, context.Game.AllPlayers, proposal.Alternative, proposal.Additional,
            x: proposal.Definition.XInManaCost ? proposal.X : null, spendAsAnyColor: anyColor);
        return Task.FromResult(proposal with { Total = total });
    }
}
