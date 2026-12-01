using System.Text.RegularExpressions;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Game;

using Majik.Core.Cards;
namespace Majik.Core.CardData.SpellTemplates.Templates.Library;

public sealed class ScrySelfTemplate : ISpellTemplate
{
    private static readonly Regex Pattern = new(
        @"^\s*scry\s+(?<n>\d+|one|two|three|four|five|six|seven|eight|nine|ten)\b",
        RegexOptions.IgnoreCase | RegexOptions.Multiline);

    public int Priority => 60;
    public string Name => "ScrySelf";
    public BotIntent Intent => BotIntent.Cantrip;

    public SpellDefinition? TryBind(SpellBindContext ctx) =>
        SpellTemplateBindHelper.DefaultTryBind(this, ctx);

    public IReadOnlyDictionary<string, string>? TryExtractParams(string oracleText)
    {
        var m = Pattern.Match(oracleText);
        return m.Success ? LibrarySpellFactory.ScryParams(oracleText, m) : null;
    }

    public SpellDefinition Rehydrate(IReadOnlyDictionary<string, string> @params, SpellBindContext ctx) =>
        LibrarySpellFactory.ScryNSpell(ctx.Caster, SpellTemplateHelpers.WordToInt(@params["n"]),
            @params.TryGetValue("draw", out var draw) ? SpellTemplateHelpers.WordToInt(draw) : 0);
}
