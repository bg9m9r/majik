using System.Text.RegularExpressions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Game;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Majik.Core.Targeting;

namespace Majik.Core.CardData.SpellTemplates.Templates.Control;

/// <summary>
/// "Return up to N target creatures to their owners' hands." family —
/// e.g. Aether Tradewinds, Devastation Tide-style multi-bounce, Recoil-free
/// "Tidal Bore" types ("Return up to two target creatures to their owners'
/// hands."). v1 covers <c>up to two</c> / <c>up to three</c> /
/// <c>up to four</c> / <c>up to five</c>.
///
/// Single-target bounce stays with <see cref="BounceTargetTemplate"/> (its
/// regex doesn't accept the "up to N" prefix). This template only fires when
/// the prefix is present, so the two templates don't fight.
///
/// v1 stub: per-chosen-target return-to-hand. Doesn't model the per-target
/// legality predicate beyond the engine's default creature filter.
/// </summary>
public sealed class MultiBounceTargetTemplate : ISpellTemplate
{
    private static readonly Regex Pattern = new(
        @"^return\s+up\s+to\s+(?<n>two|three|four|five)\s+target\s+creatures\s+to\s+(?:their|its)\s+owners?'?\s+hands?\.?\s*$",
        RegexOptions.IgnoreCase);

    public int Priority => 65;
    public string Name => "MultiBounceTarget";
    public BotIntent Intent => BotIntent.Bounce;

    public SpellDefinition? TryBind(SpellBindContext ctx) =>
        SpellTemplateBindHelper.DefaultTryBind(this, ctx);

    public IReadOnlyDictionary<string, string>? TryExtractParams(string oracleText)
    {
        var m = Pattern.Match(oracleText);
        if (!m.Success) return null;
        var n = SpellTemplateHelpers.WordToInt(m.Groups["n"].Value);
        return new Dictionary<string, string> { ["n"] = n.ToString() };
    }

    public SpellDefinition Rehydrate(IReadOnlyDictionary<string, string> @params, SpellBindContext ctx)
    {
        var n = int.Parse(@params["n"]);
        var resolver = ctx.Resolver;

        return new SpellDefinition(
            Modes: Array.Empty<string>(),
            HasVariableX: false,
            TargetRequests: new[]
            {
                TargetRequest.For(TargetSpec.Target($"up to {n} target creatures", min: 0, max: n), BotIntent.Bounce),
            },
            EffectFactory: param =>
            {
                var chosen = param.Targets.Count > 0 ? param.Targets[0] : Array.Empty<object>();
                return new IEffect[] { new Effect($"bounce up to {n}", rc =>
                    Majik.Core.Primitives.Fx.BounceToHandAsync(chosen.Select(resolver).OfType<ICard>().ToList(), rc)) };
            });
    }
}
