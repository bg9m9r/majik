using System.Text.RegularExpressions;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Game;

using Majik.Core.Cards;
using Majik.Core.Cards.Types;
namespace Majik.Core.CardData.SpellTemplates.Templates.Destroy;

public sealed class DestroyArtifactEnchantmentTemplate : ISpellTemplate
{
    private static readonly Regex Pattern = new(
        // Not a longer list ("artifact, creature, or planeswalker", "artifact
        // or creature"): DestroyTargetTypeListTemplate binds those.
        @"destroy\s+target\s+(?<non>noncreature\s+)?(?<a>artifact|enchantment)(?>(\s+or\s+(?<b>artifact|enchantment))?)(?!\s*,\s*(?:or\s+)?(?:artifact|creature|enchantment|land|planeswalker)\b|\s+or\s+(?:creature|land|planeswalker))",
        RegexOptions.IgnoreCase);

    public int Priority => 50;
    public string Name => "DestroyArtifactEnchantment";
    public BotIntent Intent => BotIntent.Removal;

    public SpellDefinition? TryBind(SpellBindContext ctx) =>
        SpellTemplateBindHelper.DefaultTryBind(this, ctx);

    // CR 115.1 — the printed type words decide what can be targeted:
    // "target artifact" is not "target artifact or enchantment". The pattern
    // accepts all three forms; before, every form bound the same
    // "artifact or enchantment" request (Shatter, Kolaghan's Command,
    // Rain of Thorns, Destroy Evil, ...).
    public IReadOnlyDictionary<string, string>? TryExtractParams(string oracleText)
    {
        var m = Pattern.Match(oracleText);
        if (!m.Success) return null;
        var words = new[] { m.Groups["a"].Value, m.Groups["b"].Value }
            .Where(w => w.Length > 0).Select(w => w.ToLowerInvariant()).ToHashSet();
        return new Dictionary<string, string>
        {
            ["artifact"] = words.Contains("artifact") ? "1" : "0",
            ["enchantment"] = words.Contains("enchantment") ? "1" : "0",
            // "Destroy target noncreature artifact" (Crush): CR 205.4b.
            ["noncreature"] = m.Groups["non"].Success ? "1" : "0",
        };
    }

    public SpellDefinition Rehydrate(IReadOnlyDictionary<string, string> @params, SpellBindContext ctx)
    {
        // Older callers without the params keep the two-type form.
        var artifact = !@params.TryGetValue("artifact", out var a) || a == "1";
        var enchantment = !@params.TryGetValue("enchantment", out var e) || e == "1";
        if (@params.TryGetValue("noncreature", out var n) && n == "1")
        {
            var kind = (artifact, enchantment) switch
            {
                (true, false) => "artifact",
                (false, true) => "enchantment",
                _ => "artifact or enchantment",
            };
            return DestroySpellFactory.DestroyTargetSpell(ctx.Resolver, $"target noncreature {kind}",
                c => !c.HasType(CardType.Creature)
                    && ((artifact && c.HasType(CardType.Artifact)) || (enchantment && c.HasType(CardType.Enchantment))));
        }
        return DestroySpellFactory.DestroyArtifactOrEnchantmentSpell(ctx.Resolver, artifact, enchantment);
    }
}
