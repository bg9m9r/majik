using System.Text.RegularExpressions;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Keywords;

namespace Majik.Core.CardData.SpellTemplates.Templates.Library;

/// <summary>
/// CR 701.57 — the sentence "Discover N." of a spell (the second line of
/// Daring Discovery). The action is <see cref="DiscoverAction"/>; this
/// template reads the sentence. "Discover X" and a discover whose discovered
/// card another sentence asks about are not this sentence.
/// </summary>
public sealed class DiscoverTemplate : ISpellTemplate
{
    private static readonly Regex Pattern = new(
        @"(?:^|\.\s|\n)(?<discover>discover \d+)(?:\s*\.|\s*$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public int Priority => 60;
    public string Name => "Discover";
    public BotIntent Intent => BotIntent.CardAdvantage;

    public SpellDefinition? TryBind(SpellBindContext ctx) =>
        SpellTemplateBindHelper.DefaultTryBind(this, ctx);

    public IReadOnlyDictionary<string, string>? TryExtractParams(string oracleText)
    {
        var m = Pattern.Match(oracleText);
        return m.Success && KeywordActionEffects.TryReadDiscover(m.Groups["discover"].Value, out var count)
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["n"] = count.ToString(System.Globalization.CultureInfo.InvariantCulture),
            }
            : null;
    }

    public SpellDefinition Rehydrate(IReadOnlyDictionary<string, string> @params, SpellBindContext ctx) =>
        SpellDefinition.Of(new DiscoverEffect(
            int.Parse(@params["n"], System.Globalization.CultureInfo.InvariantCulture),
            ctx.Caster));
}
