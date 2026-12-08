using System.Text.RegularExpressions;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Keywords;

namespace Majik.Core.CardData.SpellTemplates.Templates.Counters;

/// <summary>
/// CR 701.39 — the sentence "Bolster N." of a spell (Cached Defenses; the
/// second sentence of Honor's Reward). The action is
/// <see cref="BolsterAction"/>; this template reads the sentence. "Bolster X"
/// and a bolster joined to another instruction by "then" are not this
/// sentence.
/// </summary>
public sealed class BolsterTemplate : ISpellTemplate
{
    private static readonly Regex Pattern = new(
        @"(?:^|\.\s|\n)(?<bolster>bolster \d+)(?:\s*\.|\s*$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public int Priority => 60;
    public string Name => "Bolster";
    public BotIntent Intent => BotIntent.Buff;

    public SpellDefinition? TryBind(SpellBindContext ctx) =>
        SpellTemplateBindHelper.DefaultTryBind(this, ctx);

    public IReadOnlyDictionary<string, string>? TryExtractParams(string oracleText)
    {
        var m = Pattern.Match(oracleText);
        return m.Success && KeywordActionEffects.TryReadBolster(m.Groups["bolster"].Value, out var count)
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["n"] = count.ToString(System.Globalization.CultureInfo.InvariantCulture),
            }
            : null;
    }

    public SpellDefinition Rehydrate(IReadOnlyDictionary<string, string> @params, SpellBindContext ctx) =>
        SpellDefinition.Of(new BolsterEffect(
            int.Parse(@params["n"], System.Globalization.CultureInfo.InvariantCulture),
            ctx.Caster));
}
