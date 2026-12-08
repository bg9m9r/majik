using Majik.Core.Abilities;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.StateMachine;

namespace Majik.Core.Rules;

/// <summary>
/// CR 602.2 / 602.5 — whether a player may begin to activate an ability now:
/// the zone its card is in (CR 113.6), an effect that says it can't be
/// activated (CR 602.5c), its "activate only if" condition and "activate only
/// as a sorcery" (CR 602.5d, 307.1). One answer for the priority offer
/// (<c>PriorityLegalActions</c>, and through it the prompt, auto-pass and the
/// bot's list) and for the dispatch of an activation an agent sends
/// (<see cref="TurnDriver"/>, <c>GameFacade</c>): an activation that is not
/// offered for one of these reasons is refused before anything is chosen or
/// paid. Costs and targets are judged where they are paid and chosen.
/// </summary>
public static class ActivationLegality
{
    private static readonly ActionValidator Validator = new();

    /// <summary>CR 307.1 / 117.1a — <paramref name="player"/> could cast a
    /// sorcery now: their own main phase, with the stack empty.</summary>
    public static bool SorceryWindow(GameContext ctx, Player player)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return ctx.CurrentPhase is { } phase
            && phase.IsMain()
            && ReferenceEquals(ctx.ActivePlayer, player)
            && ctx.Stack.Count == 0;
    }

    /// <summary>The verdict for <paramref name="player"/> activating
    /// <paramref name="ability"/> at this point of <paramref name="ctx"/>.</summary>
    public static ValidationResult Check(IActivatedAbility ability, Player player, GameContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ability);
        ArgumentNullException.ThrowIfNull(player);
        var verdict = Validator.ValidateAction(new ActivateAbilityAction(ability, player, SorceryWindow(ctx, player)));
        // CR 602.5b — an "activate only if" condition that reads the game (the
        // step, what happened this turn) is judged here too: the validator has
        // no context for it.
        if (verdict.IsValid && ability is ActivatedAbility gated && !gated.CanActivateNow(ctx))
        {
            return ValidationResult.Invalid(
                $"{(ability.Source as Cards.ICard)?.Name ?? "That"}'s ability: activate only if its condition is met",
                new RuleViolation("602.5b", "activate-only-if-condition"));
        }
        // CR 602.5b — "activate only once each turn".
        if (verdict.IsValid && ability is ActivatedAbility { OnceEachTurn: true, Source: Cards.Card card } once
            && card.WasActivatedOnTurn(once.Label ?? once.Id.ToString(), ctx.TurnNumber))
        {
            return ValidationResult.Invalid(
                $"{card.Name}'s ability: activate only once each turn",
                new RuleViolation("602.5b", "activate-only-once-each-turn"));
        }
        return verdict;
    }
}
