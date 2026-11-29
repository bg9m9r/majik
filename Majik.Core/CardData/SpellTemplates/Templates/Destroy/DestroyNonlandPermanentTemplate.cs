using System.Text.RegularExpressions;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Game;

namespace Majik.Core.CardData.SpellTemplates.Templates.Destroy;

public sealed class DestroyNonlandPermanentTemplate : ISpellTemplate
{
    private static readonly Regex Pattern = new(
        // The printed target phrase, with a controller and a mana value
        // rider (Assassin's Trophy, Abrupt Decay), is the description (CR 115.1).
        @"destroy\s+(?<t>target\s+(?:noncreature,?\s+)?nonland\s+permanent(?:\s+(?:you\s+control|you\s+don't\s+control|an\s+opponent\s+controls))?(?:\s+with\s+mana\s+value\s+\d+\s+or\s+(?:less|greater))?)",
        RegexOptions.IgnoreCase);

    public int Priority => 50;
    public string Name => "DestroyNonlandPermanent";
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
            ctx.Resolver, @params.TryGetValue("target", out var t) && t.Length > 0 ? t : "target nonland permanent",
            c => !c.HasType(CardType.Land));
}
