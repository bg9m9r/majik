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

using Majik.Core.Game.Proposals;

namespace Majik.Core.Game.Casting;

/// <summary>
/// CR 601.2f — the total cost, from everything announced above: the mana cost
/// or the alternative cost, plus X, additional costs and increases, less
/// reductions, then minimums. Locked in here; the one total of the cast.
/// </summary>
internal sealed class DetermineTotalCost : ICastStage
{
    public string Rule => "601.2f";

    public DryStep<CastProposal> DryRun(CastProposal proposal, CastDryContext context)
    {
        try
        {
            return proposal with { Total = Cheapest(proposal, context) };
        }
        // A cost that cannot be read is no cost the player can pay.
        catch (InvalidOperationException ex)
        {
            return new(proposal, ex.Message);
        }
    }

    internal static TotalCost Cheapest(CastProposal proposal, CastDryContext context) =>
        TargetPricedCost.Cheapest(proposal.Card, proposal.Definition, context.Game,
            () => TotalOf(proposal, context.Game, context.Face));

    public Task<CastProposal> RunAsync(CastProposal proposal, CastStageContext context, CancellationToken ct) =>
        Task.FromResult(proposal with { Total = TotalOf(proposal, context.Game, face: null) });

    /// <param name="face">The face to price when the card does not read as it
    /// (a dry run of a back face); null: the card as it reads.</param>
    private static TotalCost TotalOf(CastProposal proposal, GameContext game, SpellFace? face)
    {
        var (card, caster) = (proposal.Card, proposal.Caster);
        // CR 609.4b — a cast from exile under a grant that lets mana be spent
        // as though it were of any colour (Robber of the Rich).
        var anyColor = proposal.Alternative is ExileCastAlternativeCost
            && card is Card granted
            && granted.RuntimeExileCastSpendAsAnyColor
            && ReferenceEquals(granted.RuntimeExileCastAllowedCaster, caster);
        var total = TotalCost.ForCast(card, caster, game.AllPlayers, proposal.Alternative, proposal.Additional, face,
            x: proposal.Definition.XInManaCost ? proposal.X : null, spendAsAnyColor: anyColor);
        return !proposal.Definition.XInManaCost && proposal.X.HasValue
            ? total.WithSpend(CastSpend.For(card, caster, proposal.Alternative, proposal.Additional, proposal.X))
            : total;
    }
}
