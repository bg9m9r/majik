using System.Text.RegularExpressions;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Game;

using Majik.Core.Cards;
namespace Majik.Core.CardData.SpellTemplates.Templates.Destroy;

public sealed class DestroyPermanentTemplate : ISpellTemplate
{
    private static readonly Regex Pattern = new(
        // The printed target phrase, with a controller and a mana value
        // rider (Assassin's Trophy, Abrupt Decay), is the description (CR 115.1).
        @"destroy\s+(?<t>target\s+(?:(?:white|blue|black|red|green|or|monocolored|multicolored|colorless|nontoken|noncreature|nonartifact|nonenchantment|non(?:white|blue|black|red|green))[\s,]+){0,4}permanent(?:\s+(?:you\s+control|you\s+don't\s+control|an\s+opponent\s+controls))?(?:\s+with\s+mana\s+value\s+\d+\s+or\s+(?:less|greater))?)",
        RegexOptions.IgnoreCase);

    public int Priority => 10;
    public string Name => "DestroyPermanent";
    public BotIntent Intent => BotIntent.Removal;

    public SpellDefinition? TryBind(SpellBindContext ctx) =>
        SpellTemplateBindHelper.DefaultTryBind(this, ctx);

    public IReadOnlyDictionary<string, string>? TryExtractParams(string oracleText)
    {
        var m = Pattern.Match(oracleText);
        return m.Success
            ? new Dictionary<string, string> { ["target"] = Regex.Replace(m.Groups["t"].Value.ToLowerInvariant(), @"\s+", " ").Trim() }
            : null;
    }

    public SpellDefinition Rehydrate(IReadOnlyDictionary<string, string> @params, SpellBindContext ctx) =>
        DestroySpellFactory.DestroyTargetSpell(
            ctx.Resolver, @params.TryGetValue("target", out var t) && t.Length > 0 ? t : "target permanent", _ => true);
}
