using System.Text.RegularExpressions;
using Majik.Core.Abilities;
using Majik.Core.Game;
using Majik.Core.Keywords;
using Majik.Core.Cards;

namespace Majik.Core.CardData.SpellTemplates.Templates.Tokens;

/// <summary>
/// CR 701.47 — the sentence "Amass [subtype] N." of a spell (Relentless
/// Advance; the second sentence of Callous Dismissal). The action is
/// <see cref="AmassAction"/>; this template reads the sentence. "Amass Orcs
/// X", an amass joined to another instruction by "then" and "amass ... twice"
/// are not this sentence.
/// </summary>
public sealed class AmassTemplate : ISpellTemplate
{
    private static readonly Regex Pattern = new(
        @"(?:^|\.\s|\n)(?<amass>amass [A-Z][a-z]+s \d+)(?:\s*\.|\s*$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public int Priority => 60;
    public string Name => "Amass";
    public BotIntent Intent => BotIntent.Token;

    public SpellDefinition? TryBind(SpellBindContext ctx) =>
        SpellTemplateBindHelper.DefaultTryBind(this, ctx);

    public IReadOnlyDictionary<string, string>? TryExtractParams(string oracleText)
    {
        var m = Pattern.Match(oracleText);
        return m.Success && KeywordActionEffects.TryReadAmass(m.Groups["amass"].Value, out var subtype, out var count)
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["subtype"] = subtype.ToString(),
                ["n"] = count.ToString(System.Globalization.CultureInfo.InvariantCulture),
            }
            : null;
    }

    public SpellDefinition Rehydrate(IReadOnlyDictionary<string, string> @params, SpellBindContext ctx) =>
        SpellDefinition.Of(new AmassEffect(
            Enum.Parse<Majik.Core.Cards.Types.CardSubtype>(@params["subtype"]),
            int.Parse(@params["n"], System.Globalization.CultureInfo.InvariantCulture),
            ctx.Caster));
}
