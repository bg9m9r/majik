using System.Text.RegularExpressions;
using Majik.Core.Abilities;
using Majik.Core.Primitives;
using Majik.Core.Game;
using Majik.Core.Players.Agents;
using Majik.Core.Cards;

namespace Majik.Core.CardData.SpellTemplates.Templates.Bespoke;

/// <summary>
/// Arc Trail — "~ deals 2 damage to any target and 1 damage to any other
/// target." (Arc Trail, Boulder Dash.) <see cref="TwoThenOneDamage"/> is the definition:
/// two requests, the second distinct from the first (CR 601.2c), 2 and 1
/// damage. Before this the generic any-target damage template matched the
/// first clause and bound one target.
/// </summary>
public sealed class ArcTrailTemplate : ISpellTemplate
{
    private static readonly Regex Pattern = new(
        @"^\s*~\s+deals\s+2\s+damage\s+to\s+any\s+target\s+and\s+1\s+damage\s+to\s+any\s+other\s+target\.?\s*$",
        RegexOptions.IgnoreCase);

    // Above every generic damage template.
    public int Priority => 140;
    public string Name => "ArcTrail";
    public BotIntent Intent => BotIntent.Removal;

    public SpellDefinition? TryBind(SpellBindContext ctx) =>
        SpellTemplateBindHelper.DefaultTryBind(this, ctx);

    public IReadOnlyDictionary<string, string>? TryExtractParams(string oracleText) =>
        oracleText is not null && Pattern.IsMatch(oracleText)
            ? EmptyParams.Instance
            : null;

    public SpellDefinition Rehydrate(IReadOnlyDictionary<string, string> @params, SpellBindContext ctx) =>
        TwoThenOneDamage(ctx.Resolver);

    /// <summary>The larger amount, to the first target.</summary>
    public const int MajorDamage = 2;

    /// <summary>The smaller amount, to the other target.</summary>
    public const int MinorDamage = 1;

    /// <summary>
    /// Two "any target" requests, the second not the first (CR 601.2c); 2 damage
    /// to the first and 1 to the second. <paramref name="resolver"/> maps a
    /// chosen target token to the live object.
    /// </summary>
    public static SpellDefinition TwoThenOneDamage(Func<object, object> resolver)
    {
        ArgumentNullException.ThrowIfNull(resolver);

        return new SpellDefinition(
            Modes: Array.Empty<string>(),
            HasVariableX: false,
            TargetRequests: new[]
            {
                new TargetRequest(
                    Description: "any target",
                    MinTargets: 1,
                    MaxTargets: 1,
                    LegalCandidates: Array.Empty<object>(),
                    Intent: BotIntent.Removal),
                // "any other target" — CR 601.2c: not target[0]
                // (TargetCollection filters it out and rejects a repeat).
                new TargetRequest(
                    Description: "any other target",
                    MinTargets: 1,
                    MaxTargets: 1,
                    LegalCandidates: Array.Empty<object>(),
                    Intent: BotIntent.Removal,
                    DistinctFromRequest: 0),
            },
            EffectFactory: chosen =>
            {
                var major = resolver(chosen.Targets[0][0]);
                var minor = resolver(chosen.Targets[1][0]);
                return new IEffect[]
                {
                    Fx.Inline(
                        $"Arc Trail: {MajorDamage} damage to any target and {MinorDamage} to any other target",
                        () =>
                        {
                            Fx.DealDamageAny(major, MajorDamage);
                            Fx.DealDamageAny(minor, MinorDamage);
                        }),
                };
            });
    }
}
