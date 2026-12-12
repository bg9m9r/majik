using System.Text.RegularExpressions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Decisions;
using Majik.Core.Game;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.Targeting;

namespace Majik.Core.CardData.SpellTemplates.Templates.Bespoke;

/// <summary>
/// Redirect family — "Change the target of target spell with a single
/// target."
///
/// Cards bound: Deflection, Imp's Mischief, Shunt, Swerve.
///
/// The spell's lone target changes when the effect resolves (CR 115.7a, 115.9a).
/// </summary>
public sealed class RedirectTemplate : ISpellTemplate
{
    private static readonly Regex Pattern = new(
        @"^\s*change\s+the\s+target\s+of\s+target\s+spell\s+with\s+a\s+single\s+target\.?",
        RegexOptions.IgnoreCase);

    public int Priority => 90;
    public string Name => "Redirect";

    // Redirecting a hostile spell is part Protection (saving your own
    // permanent / yourself) and part Removal (forcing a removal spell to
    // hit a different target). BotIntent is a hint for the heuristic
    // picker — Protection|Removal lines up with the family's actual use.
    public BotIntent Intent => BotIntent.Protection | BotIntent.Removal;

    /// <summary>
    /// Requires <see cref="SpellBindContext.Stack"/> — the redirector
    /// can't function without a stack to scan.
    /// </summary>
    public bool CanBind(SpellBindContext ctx) => ctx.Stack is not null;

    public SpellDefinition? TryBind(SpellBindContext ctx) =>
        SpellTemplateBindHelper.DefaultTryBind(this, ctx);

    public IReadOnlyDictionary<string, string>? TryExtractParams(string oracleText) =>
        Pattern.IsMatch(oracleText) ? EmptyParams.Instance : null;

    public SpellDefinition Rehydrate(IReadOnlyDictionary<string, string> @params, SpellBindContext ctx)
    {
        var stack = ctx.Stack!;
        var resolver = ctx.Resolver;

        return new SpellDefinition(
            Modes: Array.Empty<string>(),
            HasVariableX: false,
            // CR 115.1 / 115.7 — the spell targets the SPELL it changes ("target
            // spell with a single target"); the new target is chosen as it
            // resolves.
            TargetRequests: new[]
            {
                TargetRequest.For(
                    TargetSpec.SpellWithSingleTarget(),
                    BotIntent.Protection | BotIntent.Removal),
            },
            EffectFactory: p =>
            {
                var picked = resolver(p.Targets[0][0]);
                return new IEffect[]
                {
                    new Effect("change the target of target spell with a single target", async rc =>
                    {
                        // CR 608.2b — the spell must still be on the stack with a single target.
                        if (picked is not Majik.Core.Spells.Spell spell
                            || !stack.GetAll().Contains(spell)
                            || spell.ChosenTargets.Count != 1) return;
                        if (rc.Game is null || !rc.Decisions.IsSeated(rc.Controller)) return;

                        // CR 115.7 — only to a legal target for that spell;
                        // with none, the target stays.
                        await new TargetChange(spell, rc.Game)
                            .ChooseAsync(rc.Controller, rc.Decisions, isCopy: false, rc.Ct, TargetChangeKind.All,
                                spell.Controller.Game?.Services.EventBus)
                            .ConfigureAwait(false);
                    }),
                };
            });
    }
}