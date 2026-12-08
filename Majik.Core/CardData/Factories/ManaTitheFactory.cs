using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Spells;
using Majik.Core.Targeting;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Mana Tithe (Planar Chaos, {W}).
///
/// Instant. Oracle text:
///   "Counter target spell unless its controller pays {1}."
///
/// ## Implemented (v1)
/// - Instant shape, mana cost {W}, white — the white "Force Spike".
/// - <b>Counter target spell unless its controller pays {1}</b> — identical
///   "auto-pay-if-able" posture as <see cref="QuenchFactory"/> /
///   <see cref="ManaLeakFactory"/>: at resolution, if the target spell's
///   controller can pay {1} it is spent automatically and the counter no-ops
///   (CR 118.4 — "unless" cost); otherwise the spell is countered via
///   <see cref="OracleSpellBinder.RemoveFromStack"/> and goes to the
///   graveyard (CR 701.5).
///
/// ## Deferred
/// - Real "do you want to pay {1}?" agent prompt — same queue as Quench /
///   Daze / Mana Leak. v1 is deterministic: "pay if able."
/// </summary>
[CardName("Mana Tithe")]
public static class ManaTitheFactory
{
    public const string CardName = "Mana Tithe";
    public const string PrintedManaCost = "{W}";

    public static CardDef Define() => CardDef.Instant(CardName, PrintedManaCost);

    public static Instant Create(Player owner) =>
        (Instant)CardDefRuntime.Build(Define(), owner);

    /// <summary>
    /// Build the resolve-time <see cref="SpellDefinition"/>. Targets a single
    /// spell; on resolution checks whether the target's controller can pay {1}
    /// — if so they pay it automatically and the spell resolves normally; if
    /// not, the spell is countered (CR 701.5) and its card goes to the
    /// graveyard.
    /// </summary>
    public static SpellDefinition BuildSpellDefinition(
        Func<object, object> targetResolver,
        Majik.Core.Stack.Stack? stack,
        int? unlessPay = null)
    {
        // The amount is the printed one (CR 118.12), read from the text (#3952).
        var amount = unlessPay ?? Majik.Core.CardData.SpellTemplates.Templates.Counter.CounterUnlessPayTemplate.PrintedAmountOf(CardName);
        ArgumentNullException.ThrowIfNull(targetResolver);

        return new SpellDefinition(
            Modes: Array.Empty<string>(),
            HasVariableX: false,
            TargetRequests: new[] { TargetRequest.For(TargetSpec.Spell()) },
            EffectFactory: p =>
            {
                var raw = p.Targets[0][0];
                return new IEffect[]
                {
                    // CR 118.4 — ask the target spell's controller whether to
                    // pay to keep it on the stack; counter on no / can't afford
                    // (CR 701.5). See PayUnlessCounterRider.
                    Majik.Core.Primitives.PayUnlessCounterRider.Build(
                        $"Mana Tithe — counter target spell unless its controller pays {{{amount}}}",
                        stack,
                        () => targetResolver(raw) as ISpell,
                        unlessPayN: amount),
                };
            });
    }

    /// <summary>
    /// The live cast path's definition (<see cref="Majik.Core.CardData.NamedSpellDefinitions"/>):
    /// definition-first, so no counter template binds this card in part (#3952).
    /// The target's controller is asked to pay through the shared resolution
    /// payment (CR 118.3, 605.3a).
    /// </summary>
    public static SpellDefinition Definition(Majik.Core.CardData.SpellTemplates.SpellBindContext ctx) =>
        BuildSpellDefinition(ctx.Resolver, ctx.Stack, Majik.Core.CardData.SpellTemplates.Templates.Counter.CounterUnlessPayTemplate.PrintedAmount(ctx.Text));
}
