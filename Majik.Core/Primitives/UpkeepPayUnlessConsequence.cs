using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;

namespace Majik.Core.Primitives;

/// <summary>
/// CR 603.1 / CR 117.1 — the <b>"pay {cost} unless you {consequence}"</b>
/// upkeep / delayed-trigger resolution primitive (the Pact cycle + Stasis +
/// Kataki + Mana Vault + Mana Crypt "you may pay … if you don't, …" family).
///
/// <para>
/// This is the trigger-resolution sibling of <see cref="PayUnlessCounterRider"/>
/// (the cast-time "counter unless its controller pays {N}" rider). The shape is
/// identical: at resolution the player who must pay is the resolving ability's
/// <b>controller</b> (CR 117.1 — "you" in "pay {cost}, if you don't, …"). On the
/// live async path it asks that controller's agent
/// (<see cref="IPlayerAgent.ChooseYesNoAsync(string,Cards.BotIntent,System.Threading.CancellationToken)"/>)
/// "Pay {cost}?", with a non-destructive affordability probe against a copy of
/// the pool (the SAME probe <see cref="PayUnlessCounterRider"/> /
/// <see cref="RepeatableManaPayment"/> use) BEFORE the prompt so a "yes" that
/// can't be paid is never offered (CR 601.2g — no half-payment leaks). On a
/// "yes" it commits via <see cref="Player.PayMana"/> and the consequence tail is
/// skipped; on a "no" / can't-afford / no-agent it runs the supplied
/// <c>consequence</c> (lose the game / sacrifice the source / take damage).
/// </para>
///
/// <para>
/// LEGACY / SHAPE-ONLY path (no live agent OR no game context — direct
/// <c>effect.Execute()</c> unit tests and shape-only resolves through
/// <see cref="ResolutionContext.Legacy"/>): there is no decision surface, so the
/// historical deterministic posture is preserved — the controller
/// <b>auto-pays if able</b>, otherwise the consequence fires. This keeps every
/// pre-existing factory-direct test (the pact cycle / Stasis / Kataki / Mana
/// Vault, which call the synchronous <c>Execute()</c>) green while the live
/// engine now genuinely prompts the bearer's controller.
/// </para>
///
/// <para>
/// The payment itself is <see cref="ResolutionPayment"/>: the controller may
/// pay from the pool and by activating mana abilities then (CR 605.3a, #3952),
/// and is asked only when they can pay.
/// </para>
/// </summary>
public static class UpkeepPayUnlessConsequence
{
    /// <summary>
    /// Build the "pay <paramref name="cost"/> unless <paramref name="consequence"/>"
    /// resolution effect for the upkeep / delayed pact trigger of
    /// <paramref name="controller"/>.
    /// </summary>
    /// <param name="description">Human-readable effect description.</param>
    /// <param name="controller">The player who may pay (CR 117.1 — the resolving
    /// ability's controller). Their <see cref="Player.ManaPool"/> is drained on a
    /// "yes".</param>
    /// <param name="cost">The mana cost to (optionally) pay to AVOID the
    /// consequence (the Pact's {2}{B}, Stasis's {U}, Kataki's {1}, …).</param>
    /// <param name="consequence">The "if you don't" tail — run when the
    /// controller declines, cannot afford, or has no live decision surface and
    /// no mana. Lose the game / sacrifice the source / take damage.</param>
    /// <param name="promptText">The yes/no question shown to the agent. Defaults
    /// to "Pay {cost}?".</param>
    /// <param name="intent">Heuristic intent the default bot uses to answer.
    /// Defaults to <see cref="BotIntent.CostToDecline"/> — the "unless you pay X"
    /// classifier (pay only when affordable and the tax is small).</param>
    /// <param name="guard">Optional resolution-time intervening-if re-check
    /// (CR 603.4) — e.g. Mana Vault's "if this is tapped". When it returns false
    /// the whole effect no-ops (neither pays nor runs the consequence). Null ⇒
    /// always proceed.</param>
    /// <param name="source">The card whose ability asks (names the prompts).</param>
    /// <param name="ifUnpaid">What not paying costs the controller (the bots
    /// answer on it): a Pact <see cref="UnpaidConsequence.LoseGame"/>, echo
    /// <see cref="UnpaidConsequence.SacrificePermanent"/>.</param>
    /// <param name="atStake">The permanent sacrificed when unpaid, if any.</param>
    public static IEffect Build(
        string description,
        Player controller,
        ManaCost cost,
        Action consequence,
        string? promptText = null,
        BotIntent intent = BotIntent.CostToDecline,
        Func<bool>? guard = null,
        ICard? source = null,
        UnpaidConsequence ifUnpaid = UnpaidConsequence.ForgoBenefit,
        object? atStake = null)
    {
        ArgumentNullException.ThrowIfNull(consequence);
        return Build(description, controller, cost, (_, _) => { consequence(); return ValueTask.CompletedTask; }, promptText, intent, guard, source, ifUnpaid, atStake);
    }

    /// <summary>
    /// As <see cref="Build(string, Player, ManaCost, Action, string?, BotIntent, Func{bool}?, ICard?, UnpaidConsequence, object?)"/>,
    /// for a consequence that happens to "you" (#4225): it is given the
    /// resolution and the player who was asked to pay, the resolving ability's
    /// controller (CR 603.3a), so a stolen permanent's "sacrifice it" or
    /// "it deals damage to you" falls on the player who controls the ability.
    /// </summary>
    public static IEffect Build(
        string description,
        Player controller,
        ManaCost cost,
        Func<ResolutionContext, Player, ValueTask> consequence,
        string? promptText = null,
        BotIntent intent = BotIntent.CostToDecline,
        Func<bool>? guard = null,
        ICard? source = null,
        UnpaidConsequence ifUnpaid = UnpaidConsequence.ForgoBenefit,
        object? atStake = null)
    {
        ArgumentNullException.ThrowIfNull(controller);
        // The player it was built for pays only when it is run by hand, with
        // no resolving ability.
        return Build(description, ctx => (Player?)ctx.Controller ?? controller, cost, consequence,
            promptText, intent, guard, source, ifUnpaid, atStake);
    }

    /// <summary>
    /// The same effect for a permanent's own "at the beginning of your
    /// upkeep" ability (#4225). No player is given: "you" is read as the
    /// ability resolves (<see cref="ResolutionContext.You"/>, CR 603.3a), so
    /// the player who controls a stolen <paramref name="permanent"/> pays.
    /// </summary>
    public static IEffect Build(
        string description,
        ICard permanent,
        ManaCost cost,
        Func<ResolutionContext, Player, ValueTask> consequence,
        string? promptText = null,
        BotIntent intent = BotIntent.CostToDecline,
        Func<bool>? guard = null,
        ICard? source = null,
        UnpaidConsequence ifUnpaid = UnpaidConsequence.ForgoBenefit,
        object? atStake = null)
    {
        ArgumentNullException.ThrowIfNull(permanent);
        return Build(description, ctx => ctx.You(permanent), cost, consequence,
            promptText, intent, guard, source, ifUnpaid, atStake);
    }

    private static IEffect Build(
        string description,
        Func<ResolutionContext, Player> you,
        ManaCost cost,
        Func<ResolutionContext, Player, ValueTask> consequence,
        string? promptText,
        BotIntent intent,
        Func<bool>? guard,
        ICard? source,
        UnpaidConsequence ifUnpaid,
        object? atStake)
    {
        ArgumentNullException.ThrowIfNull(description);
        ArgumentNullException.ThrowIfNull(cost);
        ArgumentNullException.ThrowIfNull(consequence);

        var prompt = promptText ?? $"Pay {cost}?";

        return new Effect(description, async ctx =>
        {
            // CR 603.4 — re-check the printed intervening "if" at resolution.
            if (guard != null && !guard()) return;

            // #4225 / CR 603.3a — "you" is the resolving ability's controller:
            // the player who controlled the source when it triggered (a stolen
            // Mana Vault's upkeep is paid by the player who controls it).
            var payer = you(ctx);

            // #3948 — the question says what happens otherwise.
            var offer = ifUnpaid switch
            {
                UnpaidConsequence.LoseGame => PaymentOffer.LoseUnless(payer, cost, source),
                UnpaidConsequence.SacrificePermanent when atStake is ICard permanent
                    => PaymentOffer.SacrificeUnless(payer, cost, permanent, source),
                _ => new PaymentOffer(payer, cost, Array.Empty<Majik.Core.Costs.ICost>(),
                    source ?? atStake as ICard, prompt, ifUnpaid, atStake, intent),
            };
            if (await ResolutionPayment.TryPayAsync(offer, ctx).ConfigureAwait(false))
            {
                // Paid — the consequence is skipped.
                return;
            }

            // Declined / can't afford / no decision surface with no mana —
            // run the "if you don't" tail (lose / sacrifice / damage).
            await consequence(ctx, payer).ConfigureAwait(false);
        });
    }
}
