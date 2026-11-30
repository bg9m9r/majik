using System.Text.RegularExpressions;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Game;

using Majik.Core.Cards;
namespace Majik.Core.CardData.SpellTemplates.Templates.Damage;

public sealed class DealsDamageEachCreatureTemplate : ISpellTemplate
{
    // Accepts an optional modifier chain between "each" and "creature":
    // "each nontoken creature" (Incandescent Aria), "each nonartifact
    // creature" (Whipflare), "each non-Dragon creature" (Breath Weapon),
    // "each attacking creature" (Rain of Blades), "each white and/or
    // blue creature" (Ember Gale-tail), "each creature your opponents
    // control" (Disaster Radius). The chain is read by SweepDescription
    // (#4005); a chain it cannot read is not bound.
    private static readonly Regex Pattern = new(
        @"deals?\s+(?<n>\d+|one|two|three|four|five|six|seven|eight|nine|ten)\s+damage\s+to\s+each\s+(?:(?:[\w-]+|or|and|and/or)\s*,?\s*){0,4}creature(?:\s+(?:you\s+control|your\s+opponents\s+control|an\s+opponent\s+controls))?",
        RegexOptions.IgnoreCase);

    public int Priority => 50;
    public string Name => "DealsDamageEachCreature";
    public BotIntent Intent => BotIntent.Wrath;

    public SpellDefinition? TryBind(SpellBindContext ctx) =>
        SpellTemplateBindHelper.DefaultTryBind(this, ctx);

    public IReadOnlyDictionary<string, string>? TryExtractParams(string oracleText)
    {
        var m = Pattern.Match(oracleText);
        if (!m.Success) return null;
        // #4005 — the creatures the text names; a description the selector
        // cannot read is not bound (it would choose the wrong creatures).
        var who = SweepDescription.DescriptionAt(oracleText, m.Index);
        if (who is null || SweepDescription.Parse(who) is null) return null;
        return new Dictionary<string, string>
        {
            ["who"] = who,
            ["n"] = m.Groups["n"].Value,
        };
    }

    public SpellDefinition Rehydrate(IReadOnlyDictionary<string, string> @params, SpellBindContext ctx) =>
        DamageSpellFactory.DealsDamageEachCreatureSpell(
            SpellTemplateHelpers.WordToInt(@params["n"]), ctx.Caster,
            SweepDescription.Parse(@params["who"]));
}
