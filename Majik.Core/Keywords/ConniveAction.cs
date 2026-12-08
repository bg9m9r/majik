using Majik.Core.Decisions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Majik.Core.Primitives;

namespace Majik.Core.Keywords;

/// <summary>
/// CR 701.50 — Connive. The connived creature's controller draws a card, then
/// discards a card. If a nonland card was discarded this way, that player puts
/// a +1/+1 counter on the connived creature.
///
/// "Connive X" (CR 701.50b) draws X cards, then discards X cards as a single
/// batch — the discarding player sees ALL drawn cards before choosing which to
/// discard — then puts a number of +1/+1 counters on the connived creature
/// equal to the number of NONLAND cards discarded this way.
///
/// The discard pick is the controller's choice (CR 701.50a). It is routed
/// to the controller as a "from hand" decision (their
/// <see cref="IPlayerAgent.ChooseFromHandAsync"/> sink, tagged
/// <see cref="BotIntent.Discard"/>) — the same declarative discard surface
/// Fable of the Mirror-Breaker's rummage (CR 701.7) and Faithless Looting use.
/// When no agent is registered (shape / direct-call tests), the deterministic
/// fallback discards the last card in hand (the just-drawn card preference),
/// preserving the legacy behaviour.
/// </summary>
public static class ConniveAction
{
    /// <summary>Connive once for <paramref name="target"/> (CR 701.50a).</summary>
    public static ValueTask ApplyAsync(Permanent target) => ApplyNAsync(target, 1);

    /// <summary>
    /// Connive X (CR 701.50b) — draw X, then discard X (batched), then put a
    /// +1/+1 counter on <paramref name="target"/> for each NONLAND card
    /// discarded this way. <paramref name="n"/> &lt;= 0 is a clean no-op.
    /// </summary>
    // A permanent connives (CR 701.50a): an animated land can (#4348).
    public static async ValueTask ApplyNAsync(Permanent target, int n)
    {
        if (target == null) throw new ArgumentNullException(nameof(target));
        if (n <= 0) return;
        var controller = target.Controller;
        if (controller == null) return;

        // A permanent that is not on the battlefield still connives (CR 701.50c),
        // with nothing to put counters on; read before anything moves.
        var onBattlefield = target.Zone == ZoneType.Battlefield;

        // ---- Draw X cards (CR 701.50b — all draws happen first). ----
        // The draw funnel: a draw from an empty library is remembered (CR 704.5b).
        Fx.DrawCards(controller, n);

        // ---- Discard X cards (CR 701.50a — the controller's choice). ----
        var decisions = PlayerDecisions.Of(controller);
        var nonlandDiscarded = 0;
        for (var i = 0; i < n; i++)
        {
            var hand = controller.Zones.Hand.GetCards().ToList();
            if (hand.Count == 0) break; // nothing left to discard.

            // The controller picks which card to discard; the last card in
            // hand (the just-drawn-card preference) when nobody is seated.
            var pick = hand[^1];
            if (decisions.IsSeated(controller))
            {
                pick = (await decisions.Ask(new ChooseOne<ICard>(
                    controller, new DecisionContext(DecisionReason.FromHand) { Intent = BotIntent.Discard }, hand)
                {
                    Suggested = hand[^1],
                }).ConfigureAwait(false))!;
            }

            // CR 701.9a — a discard like any other: replaceable (madness,
            // Leyline of the Void) and seen by "whenever you discard".
            Fx.DiscardCard(controller, pick, wasCost: false);

            if (!CurrentTypes.HasType(pick, CardType.Land)) nonlandDiscarded++;
        }

        // ---- +1/+1 counter per nonland card discarded (CR 701.50a/b). ----
        if (nonlandDiscarded > 0 && onBattlefield && target.Zone == ZoneType.Battlefield)
        {
            // #4006 — placed through the game's replacement bus (the
            // controller's, CountersService's fallback): Hardened Scales and
            // Doubling Season see a connive counter (CR 614.1a, 122.6).
            Majik.Core.Services.CountersService.Add(target, CounterType.PlusOnePlusOne, nonlandDiscarded, replacements: null);
        }

        // CR 701.50b — the permanent connived once the process is complete.
        Majik.Core.Events.EventBusRegistry.Get(controller)?.Publish(
            new Majik.Core.Events.KeywordActionEvent(KeywordActionFamilies.Connive, controller, n, [target]));
    }
}
