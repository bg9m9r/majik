using System.Text.RegularExpressions;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Game;

using Majik.Core.Cards;
namespace Majik.Core.CardData.SpellTemplates.Templates.Damage;

/// <summary>
/// "[Source] deals X damage to each creature" — variable-X creature
/// sweep (Earthquake, Chain Reaction, Savage Twister, Magmaquake,
/// Windstorm/Hurricane/Corrosive Gale's flying-only variant, Gates
/// Ablaze, Cataclysmic Prospecting, etc).
///
/// Mirrors <see cref="DealsDamageEachCreatureTemplate"/> for the
/// variable-X case. Priority 100 so the fixed-numeric template
/// (priority 50) doesn't shadow it — neither could anyway because X
/// isn't in that template's alternation, but the explicit priority
/// makes the intent declarative.
///
/// Flying / non-flying / opponent-only restrictions are lossy at v1
/// (the stub damages every creature on the caster-side battlefield);
/// the spell still binds and resolves with a meaningful effect.
/// </summary>
public sealed class DealsXDamageEachCreatureTemplate : ISpellTemplate
{
    // Same modifier-chain broadening as the fixed-numeric template.
    private static readonly Regex Pattern = new(
        @"deals?\s+x\s+damage\s+to\s+each\s+(?:(?:[\w-]+|or|and|and/or)\s*,?\s*){0,4}creature(?:\s+(?:you\s+control|your\s+opponents\s+control|an\s+opponent\s+controls))?",
        RegexOptions.IgnoreCase);

    public int Priority => 100;
    public string Name => "DealsXDamageEachCreature";
    public BotIntent Intent => BotIntent.Wrath;

    public SpellDefinition? TryBind(SpellBindContext ctx) =>
        SpellTemplateBindHelper.DefaultTryBind(this, ctx);

    public IReadOnlyDictionary<string, string>? TryExtractParams(string oracleText)
    {
        var m = Pattern.Match(oracleText);
        if (!m.Success) return null;
        // #4005 — the creatures the text names; a description the selector
        // cannot read is not bound (it would choose the wrong creatures).
        // "... and each player" / "... and each planeswalker" is read too.
        var who = SweepDescription.DescriptionAt(oracleText, m.Index);
        var also = SweepDescription.AlsoAt(oracleText, m.Index);
        if (who is null || SweepDescription.Parse(who)?.WithAlso(also) is null) return null;
        return new Dictionary<string, string>
        {
            ["who"] = who,
            ["also"] = also ?? string.Empty,
        };
    }

    public SpellDefinition Rehydrate(IReadOnlyDictionary<string, string> @params, SpellBindContext ctx) =>
        DamageSpellFactory.DealsXDamageEachCreatureSpell(ctx.Caster, Selection(@params));

    /// <summary>#4005 — the shape with a description the selector cannot
    /// read: no lower template may bind part of the card.</summary>
    public bool Refuses(string oracleText) =>
        Pattern.Matches(oracleText).Any(m =>
            SweepDescription.DescriptionAt(oracleText, m.Index) is not { } who
            || SweepDescription.Parse(who)?.WithAlso(SweepDescription.AlsoAt(oracleText, m.Index)) is null);

    private static SweepDescription Selection(IReadOnlyDictionary<string, string> @params) =>
        SweepDescription.Parse(@params["who"])?.WithAlso(@params.GetValueOrDefault("also"))
        ?? throw new NotSupportedException($"each {@params["who"]}: not a description this template reads");
}
