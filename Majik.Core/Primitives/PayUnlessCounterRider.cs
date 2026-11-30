using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Spells;
using Majik.Core.ValueObjects;

namespace Majik.Core.Primitives;

/// <summary>
/// CR 118.4 / CR 701.5 — the <b>"counter target spell unless its controller
/// pays {N}"</b> rider (the Cancel/Force-Spike family: Mana Leak, Daze,
/// Quench, Mana Tithe, Miscalculation, Make Disappear, Metallic Rebuke, and
/// the Ghostly Prison "pay {N}" attack/cast taxes).
///
/// <para>
/// This is the <em>resolution-time single optional mana payment</em> primitive,
/// the sibling of <see cref="RepeatableManaPayment"/> (the "pay any number of
/// times" loop). The choosing player here is NOT the resolving ability's
/// controller — it is the <b>target spell's controller</b> (CR 118.4: "its
/// controller"), the player who must decide whether to pay to keep their spell
/// on the stack. So the prompt is routed to <em>that</em> player's agent,
/// looked up off <see cref="AgentRegistry"/> by the spell's controller (the
/// resolution context's <see cref="ResolutionContext.Agent"/> is the
/// COUNTERSPELL caster's agent, the wrong seat to ask).
/// </para>
///
/// <para>
/// The payment is <see cref="ResolutionPayment"/> (#3952): the spell's
/// controller is asked only when they can pay from their pool and untapped
/// mana sources (CR 605.3a); the question names the spell countered otherwise.
/// Paid ⇒ the counter does nothing; otherwise the spell is countered (an
/// uncounterable spell survives, CR 701.5b).
/// </para>
/// </summary>
public static class PayUnlessCounterRider
{
    /// <summary>
    /// Build the resolution effect for "counter <paramref name="resolveTarget"/>
    /// unless its controller pays {<paramref name="unlessPayN"/>}".
    /// </summary>
    /// <param name="description">The effect's human-readable description.</param>
    /// <param name="stack">Active stack; required to remove the countered spell.
    /// Null ⇒ the effect is a clean no-op (shape-only build).</param>
    /// <param name="resolveTarget">Resolves the live target spell at resolution
    /// (closes over the chosen-target token + the binder's resolver). Null ⇒
    /// no-op.</param>
    /// <param name="unlessPayN">The generic mana the controller may pay to keep
    /// the spell (CR 118.4). 0 ⇒ no pay rider (always counter).</param>
    public static IEffect Build(
        string description,
        Majik.Core.Stack.Stack? stack,
        Func<ISpell?> resolveTarget,
        int unlessPayN,
        Majik.Core.Zones.ZoneType destination = Majik.Core.Zones.ZoneType.Graveyard)
    {
        ArgumentNullException.ThrowIfNull(description);
        ArgumentNullException.ThrowIfNull(resolveTarget);

        return new Effect(description, async ctx =>
        {
            var spell = resolveTarget();
            if (spell is null) return;
            if (Majik.Core.CardData.OracleSpellBinder.LiveStack(stack, ctx, description) is not { } live) return;

            if (await TryPayUnlessAsync(spell, unlessPayN, ctx).ConfigureAwait(false))
            {
                // Paid — the counter no-ops; the spell stays on the stack.
                return;
            }

            // Not paid (declined / can't afford / no decision surface) —
            // counter the spell (CR 701.5; uncounterable spells survive),
            // into the counter's own destination when it names one.
            if (destination == Majik.Core.Zones.ZoneType.Graveyard) Fx.Counter(live, spell);
            else Majik.Core.CardData.OracleSpellBinder.CounterSpell(live, spell, destination);
        });
    }

    /// <summary>
    /// Returns true when <paramref name="target"/>'s controller pays
    /// {<paramref name="unlessPayN"/>} to keep it (so the caller must NOT
    /// counter): asked through <see cref="ResolutionPayment"/>. False when there
    /// is no pay clause, the controller is gone, cannot pay, or declines.
    /// </summary>
    public static System.Threading.Tasks.ValueTask<bool> TryPayUnlessAsync(
        ISpell target,
        int unlessPayN,
        ResolutionContext ctx)
        => unlessPayN <= 0
            ? System.Threading.Tasks.ValueTask.FromResult(false) // no pay clause: always counter
            : TryPayUnlessAsync(target, ManaCost.Zero.AddGenericCost(unlessPayN), ctx);

    /// <summary>
    /// "Counter target spell or ability unless its controller pays
    /// <paramref name="cost"/>" for any stack object (ward counters abilities
    /// too); <paramref name="otherCosts"/> are a ward's non-mana parts.
    /// </summary>
    public static async System.Threading.Tasks.ValueTask<bool> TryPayUnlessAsync(
        object target,
        ManaCost cost,
        ResolutionContext ctx,
        IReadOnlyList<Majik.Core.Costs.ICost>? otherCosts = null,
        ICard? source = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(ctx);
        var others = otherCosts ?? Array.Empty<Majik.Core.Costs.ICost>();
        // CR 118.5 — a cost of {0} (Logic Knot or Spectral Denial with X = 0)
        // is paid by acknowledging it: the spell is not countered.
        if (cost.TotalValue <= 0 && others.Count == 0) return true;
        var controller = target switch
        {
            ISpell s => s.Controller,
            Majik.Core.Stack.IStackObject so => so.Controller,
            _ => null,
        };
        if (controller is null) return false;
        var offer = PaymentOffer.CounterUnless(controller, cost, target, source ?? ctx.SourceCard ?? ctx.Source, others);
        return await ResolutionPayment.TryPayAsync(offer, ctx).ConfigureAwait(false);
    }
}
