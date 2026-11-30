using System.Text.RegularExpressions;
using Majik.Core.Cards;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Game;

namespace Majik.Core.CardData.SpellTemplates.Templates.Damage;

public sealed class DamageAnyTargetTemplate : ISpellTemplate
{
    private static readonly Regex Pattern = new(
        @"deals?\s+(?<n>\d+|one|two|three|four|five|six|seven|eight|nine|ten)\s+damage\s+to\s+any\s+target(?:\s+and\s+you\s+gain\s+(?<gain>\d+|one|two|three|four|five|six|seven|eight|nine|ten|x)\s+life)?",
        RegexOptions.IgnoreCase);

    public int Priority => 50;
    public string Name => "DamageAnyTarget";
    public BotIntent Intent => BotIntent.Burn | BotIntent.Reach;

    public SpellDefinition? TryBind(SpellBindContext ctx) =>
        SpellTemplateBindHelper.DefaultTryBind(this, ctx);

    public IReadOnlyDictionary<string, string>? TryExtractParams(string oracleText)
    {
        var m = Pattern.Match(oracleText);
        if (!m.Success) return null;
        var p = new Dictionary<string, string> { ["n"] = m.Groups["n"].Value };
        if (m.Groups["gain"].Success) p["gain"] = m.Groups["gain"].Value;
        return p;
    }

    public SpellDefinition Rehydrate(IReadOnlyDictionary<string, string> @params, SpellBindContext ctx) =>
        DamageSpellFactory.AndYouGainLife(DamageSpellFactory.DamageAnySpell(
            SpellTemplateHelpers.WordToInt(@params["n"]), ctx.Resolver,
            ctx.Replacements, ctx.Caster, ctx.EventBus, ctx.Stack), ctx.Caster, @params);
}
