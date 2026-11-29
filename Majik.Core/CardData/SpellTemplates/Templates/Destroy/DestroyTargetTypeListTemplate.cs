using System.Text.RegularExpressions;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Game;

using Majik.Core.Cards;
namespace Majik.Core.CardData.SpellTemplates.Templates.Destroy;

/// <summary>
/// "Destroy target artifact, creature, or planeswalker" (Bedevil), "Destroy
/// target artifact or creature" (Putrefy), "Destroy target artifact,
/// enchantment, or land": a permanent of any listed type (CR 115.1). Before,
/// the artifact-or-enchantment template bound the first word only ("target
/// artifact") and the creature template the words up to "creature", so a
/// listed type was never offered. Checked before both.
/// </summary>
public sealed class DestroyTargetTypeListTemplate : ISpellTemplate
{
    private static readonly Regex Pattern = new(
        @"destroy\s+(?<t>target\s+(?:artifact|creature|enchantment|land|planeswalker)(?:(?:\s*,\s*(?:or\s+)?|\s+or\s+)(?:artifact|creature|enchantment|land|planeswalker))+\b(?!\s+(?:spell|card))(?:\s+(?:you\s+control|you\s+don't\s+control|an\s+opponent\s+controls))?(?:\s+with\s+mana\s+value\s+\d+\s+or\s+(?:less|greater))?(?:\s+with(?:out)?\s+(?:flying|reach))?)",
        RegexOptions.IgnoreCase);

    public int Priority => 55;
    public string Name => "DestroyTargetTypeList";
    public BotIntent Intent => BotIntent.Removal;

    public SpellDefinition? TryBind(SpellBindContext ctx) =>
        SpellTemplateBindHelper.DefaultTryBind(this, ctx);

    public IReadOnlyDictionary<string, string>? TryExtractParams(string oracleText)
    {
        var m = Pattern.Match(oracleText);
        if (!m.Success) return null;
        var target = Regex.Replace(m.Groups["t"].Value.ToLowerInvariant(), @"\s+", " ").Trim();
        // The two-type lists with their own templates keep them.
        if (Majik.Core.Targeting.TargetCandidateService.PermanentTypes(target) == null) return null;
        return new Dictionary<string, string> { ["target"] = target };
    }

    public SpellDefinition Rehydrate(IReadOnlyDictionary<string, string> @params, SpellBindContext ctx) =>
        DestroySpellFactory.DestroyTargetSpell(ctx.Resolver, @params["target"], c => c is Permanent);
}
