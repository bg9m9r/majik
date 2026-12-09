using System.Text.RegularExpressions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.Players.Agents;
using Majik.Core.Targeting;

namespace Majik.Core.CardData.SpellTemplates.Templates.Counters;

/// <summary>
/// Variable pump where the +N/+N magnitude scales with the number of
/// creatures the caster controls:
///
///   "Until end of turn, target creature gets +1/+1 for each creature you
///    control [and gains [kw]]."
///
/// Cards: Chorus of Might, Get a Leg Up, King Harald's Revenge.
///
/// v1 stub: counts the caster's creatures at resolution time and pumps the
/// target by that amount. Trailing keyword grant (trample, reach) is
/// applied. Other trailing riders ("It must be blocked this turn if able")
/// are dropped.
/// </summary>
public sealed class VarPumpPerCreatureTemplate : ISpellTemplate
{
    private const string KeywordAlt =
        @"flying|trample|first\s+strike|double\s+strike|deathtouch|lifelink|vigilance|haste|reach|menace|indestructible|hexproof|shroud";

    private static readonly Regex Pattern = new(
        @"^until\s+end\s+of\s+turn,\s+target\s+creature\s+gets\s+\+1\/\+1\s+for\s+each\s+creature\s+you\s+control(?:\s+and\s+gains\s+(?<kw>" + KeywordAlt + @"))?",
        RegexOptions.IgnoreCase);

    public int Priority => 55;
    public string Name => "VarPumpPerCreature";
    public BotIntent Intent => BotIntent.Buff;

    public SpellDefinition? TryBind(SpellBindContext ctx) =>
        SpellTemplateBindHelper.DefaultTryBind(this, ctx);

    public IReadOnlyDictionary<string, string>? TryExtractParams(string oracleText)
    {
        var m = Pattern.Match(oracleText);
        if (!m.Success) return null;
        var kw = m.Groups["kw"].Success ? m.Groups["kw"].Value : "";
        return new Dictionary<string, string> { ["kw"] = kw };
    }

    public SpellDefinition Rehydrate(IReadOnlyDictionary<string, string> @params, SpellBindContext ctx)
    {
        var kw = CountersSpellFactory.NormaliseKeyword(@params.GetValueOrDefault("kw", ""));
        var caster = ctx.Caster;
        var resolver = ctx.Resolver;
        return new SpellDefinition(
            Modes: Array.Empty<string>(), HasVariableX: false,
            TargetRequests: new[] { TargetRequest.For(TargetSpec.Creature()) },
            EffectFactory: param =>
            {
                var target = resolver(param.Targets[0][0]);
                return new IEffect[] { Effect.WithContext("var pump per creature EOT", rc =>
                {
                    if (target is not Permanent c || !c.IsEffectivelyCreature() || c.ActiveEffects is null) return;
                    var you = rc.YouOf(caster);
                    var n = you.Zones.Battlefield.GetCards().Creatures().Count();
                    if (n > 0) c.ActiveEffects.Register(PtEffects.PumpUntilEndOfTurn(c, n, n));
                    if (!string.IsNullOrEmpty(kw))
                    {
                        c.ActiveEffects.Register(AbilityEffects.GrantUntilEndOfTurn(c, kw));
                    }
                }) };
            });
    }
}
