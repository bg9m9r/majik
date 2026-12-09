using System.Text.RegularExpressions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.Spells;
using Majik.Core.Targeting;

namespace Majik.Core.CardData.SpellTemplates.Templates.Counter;

/// <summary>
/// "Counter target spell. [If that spell is countered this way, ...
/// instead.] Draw a card." (Remand) — counter, then draw, in printed order
/// (CR 608.2c). Without it the single-clause draw template outranks the
/// counter template and the card only draws.
///
/// CR 608.2b — when the target spell is no longer on the stack the spell's
/// only target is illegal, so it does nothing: no counter and no draw.
/// </summary>
public sealed class CounterAndDrawTemplate : ISpellTemplate
{
    private static readonly Regex Pattern = new(
        @"^counter\s+target\s+spell\.(?:\s*if\s+that\s+spell\s+is\s+countered\s+this\s+way,[^.]*\.)?\s*draw\s+(?<n>a|an|one|two|three|\d+)\s+cards?\.?\s*$",
        RegexOptions.IgnoreCase);

    // Above the draw template (50) so the counter clause is not dropped.
    public int Priority => 60;
    public string Name => "CounterAndDraw";
    public BotIntent Intent => BotIntent.Counter;

    public SpellDefinition? TryBind(SpellBindContext ctx) =>
        SpellTemplateBindHelper.DefaultTryBind(this, ctx);

    public IReadOnlyDictionary<string, string>? TryExtractParams(string oracleText)
    {
        if (CounterSpellFactory.CountersUnlessPaid(oracleText)) return null; // #3952
        var m = Pattern.Match((oracleText ?? string.Empty).Trim());
        if (!m.Success) return null;
        var result = new Dictionary<string, string> { ["n"] = m.Groups["n"].Value.ToLowerInvariant() };
        foreach (var (key, value) in CounterSpellFactory.DestinationParams(oracleText!)) result[key] = value;
        return result;
    }

    public SpellDefinition Rehydrate(IReadOnlyDictionary<string, string> @params, SpellBindContext ctx)
    {
        var count = Count(@params.TryGetValue("n", out var raw) ? raw : "a");
        var destination = CounterSpellFactory.Destination(@params);
        var stack = ctx.Stack;
        var caster = ctx.Caster;
        var resolver = ctx.Resolver;
        return new SpellDefinition(
            Modes: Array.Empty<string>(), HasVariableX: false,
            TargetRequests: new[] { TargetRequest.For(TargetSpec.Spell()) },
            EffectFactory: p =>
            {
                var target = resolver(p.Targets[0][0]);
                return new IEffect[]
                {
                    new Effect($"{ctx.Entity.Name} — counter target spell, then draw", rc =>
                    {
                        if (target is not ISpell spell) return ValueTask.CompletedTask;
                        if (OracleSpellBinder.LiveStack(stack, rc, ctx.Entity.Name) is not { } live) return ValueTask.CompletedTask;
                        if (!live.GetAll().Contains(spell)) return ValueTask.CompletedTask;
                        // CR 701.5b — an uncounterable spell survives; the draw still happens.
                        OracleSpellBinder.CounterSpell(live, spell, destination);
                        Fx.DrawCards(rc.YouOf(caster), count);
                        return ValueTask.CompletedTask;
                    }),
                };
            });
    }

    private static int Count(string word) => word switch
    {
        "a" or "an" or "one" => 1,
        "two" => 2,
        "three" => 3,
        _ => int.TryParse(word, out var n) ? n : 1,
    };
}
