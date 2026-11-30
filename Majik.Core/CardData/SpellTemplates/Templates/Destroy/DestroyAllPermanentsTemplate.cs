using System.Text.RegularExpressions;
using Majik.Core.Cards;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Game;

namespace Majik.Core.CardData.SpellTemplates.Templates.Destroy;

/// <summary>
/// "Destroy all &lt;permanents&gt;" sweep template — Armageddon (lands), Back
/// to Nature (enchantments), Creeping Corrosion (artifacts), Purify
/// (artifacts and enchantments), Planar Cleansing (nonland permanents),
/// Jokulhaups (artifacts, creatures, and lands), Brotherhood's End
/// (artifacts with mana value 3 or less), "nonland permanents your
/// opponents control".
///
/// The description is read by <see cref="SweepDescription.ParsePermanents"/>
/// (#4005): its kinds, modifier words ("nonland"), mana value and
/// controller words. A description of creatures alone is left to
/// <see cref="DestroyAllCreaturesTemplate"/>. A description with a word the
/// selector cannot read ("of the chosen type", "target player controls",
/// "named Wirefly") is refused (<see cref="Refuses"/>), so no lower template
/// binds part of the card.
/// </summary>
public sealed class DestroyAllPermanentsTemplate : ISpellTemplate
{
    private static readonly Regex Pattern = new(@"\bdestroy\s+all\s+", RegexOptions.IgnoreCase);

    private static readonly Regex CantBeRegenerated = new(
        @"can'?t\s+be\s+regenerated", RegexOptions.IgnoreCase);

    public int Priority => 80;
    public string Name => "DestroyAllPermanents";
    public BotIntent Intent => BotIntent.Wrath;

    public SpellDefinition? TryBind(SpellBindContext ctx) =>
        SpellTemplateBindHelper.DefaultTryBind(this, ctx);

    public IReadOnlyDictionary<string, string>? TryExtractParams(string oracleText)
    {
        if (Description(oracleText) is not { } who) return null;
        return SweepDescription.ParsePermanents(who) is null
            ? null
            : new Dictionary<string, string>
            {
                ["who"] = who,
                // CR 701.15 — "They can't be regenerated." (Jokulhaups, Obliterate).
                ["cantBeRegenerated"] = CantBeRegenerated.IsMatch(oracleText) ? "true" : "false",
            };
    }

    /// <inheritdoc/>
    public bool Refuses(string oracleText) =>
        Pattern.Matches(oracleText).Any(m =>
            Description(oracleText, m) is { } who && SweepDescription.ParsePermanents(who) is null);

    // The words after the first "destroy all" when they name permanents
    // other than creatures alone; null otherwise.
    private static string? Description(string oracleText) =>
        Pattern.Match(oracleText) is { Success: true } m ? Description(oracleText, m) : null;

    private static string? Description(string oracleText, Match m)
    {
        var who = SweepDescription.DescriptionAt(oracleText, m.Index);
        if (who is null) return null;
        var kinds = SweepDescription.KindsOf(who);
        if (kinds is null || kinds.All(k => k == "creature")) return null;
        return who;
    }

    public SpellDefinition Rehydrate(IReadOnlyDictionary<string, string> @params, SpellBindContext ctx)
    {
        var who = SweepDescription.ParsePermanents(@params["who"])
            ?? throw new NotSupportedException($"destroy all {@params["who"]}: not a description this template reads");
        return DestroySpellFactory.DestroyAllPermanentsSpell(
            ctx.Caster, who, @params.GetValueOrDefault("cantBeRegenerated") == "true");
    }
}
