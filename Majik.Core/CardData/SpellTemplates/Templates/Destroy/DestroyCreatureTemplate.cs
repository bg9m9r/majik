using System.Text.RegularExpressions;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Game;

using Majik.Core.Cards;
namespace Majik.Core.CardData.SpellTemplates.Templates.Destroy;

public sealed class DestroyCreatureTemplate : ISpellTemplate
{
    // Matches "destroy target [modifiers]? creature" for arbitrary modifier
    // chains seen on real cards: hyphenated subtypes ("non-Merfolk", "non-Elf"),
    // combat-state modifiers ("tapped", "blocking", "attacking or blocking",
    // "blocked"), color modifiers ("black", "green or white", "monocolored"),
    // and stacked non-X non-Y forms. Words the engine's target pool does not
    // read (combat state, "power 2 or less") leave the pool broad.
    //
    // The captured target phrase (CR 115.1) is the request's description:
    // its colour and type words ("nonblack", "nonartifact", "monocolored",
    // "non-Vampire"), an "or planeswalker" alternative and a controller rider
    // restrict the engine's pool and the resolution recheck (CR 608.2b).
    // Before, every form bound a plain "target creature".
    private static readonly Regex Pattern = new(
        @"destroy\s+(?<t>target\s+(?:(?:[\w-]+|or)\s*,?\s*){0,6}(?<!non)(?<!non-)creature\b(?:\s+or\s+planeswalker\b)?(?:\s+(?:you\s+control|you\s+don't\s+control|an\s+opponent\s+controls))?(?:\s+with\s+mana\s+value\s+\d+\s+or\s+(?:less|greater))?(?:\s+with(?:out)?\s+(?:flying|reach))?)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public int Priority => 30;
    public string Name => "DestroyCreature";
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
        @params.TryGetValue("target", out var t) && t.Length > 0
            ? DestroySpellFactory.DestroyTargetSpell(ctx.Resolver, t, c => c is Permanent)
            : DestroySpellFactory.DestroyCreatureSpell(ctx.Resolver);
}
