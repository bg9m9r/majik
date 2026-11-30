using System.Text.RegularExpressions;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Game;

using Majik.Core.Cards;
namespace Majik.Core.CardData.SpellTemplates.Templates.Damage;

public sealed class DealsXDamageAnyTemplate : ISpellTemplate
{
    private static readonly Regex Pattern = new(
        @"deals?\s+x\s+damage\s+to\s+any\s+target(?:\s+and\s+you\s+gain\s+(?<gain>x)\s+life)?",
        RegexOptions.IgnoreCase);

    public int Priority => 100;
    public string Name => "DealsXDamageAny";
    public BotIntent Intent => BotIntent.Burn | BotIntent.Reach;

    public SpellDefinition? TryBind(SpellBindContext ctx) =>
        SpellTemplateBindHelper.DefaultTryBind(this, ctx);

    public IReadOnlyDictionary<string, string>? TryExtractParams(string oracleText)
    {
        var m = Pattern.Match(oracleText);
        if (!m.Success) return null;
        return m.Groups["gain"].Success
            ? new Dictionary<string, string> { ["gain"] = m.Groups["gain"].Value }
            : EmptyParams.Instance;
    }

    public SpellDefinition Rehydrate(IReadOnlyDictionary<string, string> @params, SpellBindContext ctx) =>
        DamageSpellFactory.AndYouGainLife(
            DamageSpellFactory.DealsXAnyTargetSpell(ctx.Resolver, ctx.Replacements, ctx.Caster, ctx.EventBus, ctx.Stack), ctx.Caster, @params);
}
