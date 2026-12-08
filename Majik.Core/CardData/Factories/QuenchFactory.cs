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
/// Named-card factory for Quench (Ravnica Allegiance, {1}{U}).
///
/// Instant. Oracle text:
///   "Counter target spell unless its controller pays {1}."
///
/// ## Implemented (v1)
/// - Instant shape, mana cost {1}{U}, blue.
/// - <b>Counter target spell unless its controller pays {1}</b> — same
///   pay-or-counter shape as <see cref="ManaLeakFactory"/> /
///   <see cref="MysticalDisputeFactory"/> / <see cref="DazeFactory"/>, routed
///   through <see cref="Majik.Core.Primitives.PayUnlessCounterRider"/>: at
///   resolution the target spell's CONTROLLER is asked (CR 118.4) whether to
///   pay to keep their spell; on "yes" + affordable it is spent and the counter
///   no-ops, on "no" / can't afford the spell is countered (CR 701.5). The
///   default heuristic bot pays when able; remote / human agents get the real
///   prompt.
/// </summary>
[CardName("Quench")]
public static class QuenchFactory
{
    public const string CardName = "Quench";
    public const string PrintedManaCost = "{1}{U}";

    /// <summary>CardDef DSL — card shape only. Resolve behaviour
    /// (counter unless pay the printed {2}) is built via <see cref="BuildSpellDefinition"/>.</summary>
    public static CardDef Define() => CardDef.Instant(CardName, PrintedManaCost);

    public static Instant Create(Player owner) =>
        (Instant)CardDefRuntime.Build(Define(), owner);

    /// <summary>
    /// Build the resolve-time <see cref="SpellDefinition"/>. Targets a single
    /// spell; on resolution checks whether the target's controller can pay {1}
    /// — if so they pay it automatically and the spell resolves normally; if
    /// not, the spell is countered (CR 701.5) and its card goes to the
    /// graveyard. CR 608.2b — illegal target at resolution is handled by the
    /// pre-resolve target-legality check; this body assumes the resolved
    /// target is still a live <see cref="ISpell"/>.
    /// </summary>
    /// <param name="targetResolver">Resolves the raw target token to a live engine object.</param>
    /// <param name="stack">Active stack; required to remove the countered spell.</param>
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
                        $"Quench — counter target spell unless its controller pays {{{amount}}}",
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
