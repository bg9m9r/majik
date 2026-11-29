using System.Text.RegularExpressions;
using Majik.Core.Cards;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Game;

namespace Majik.Core.CardData.SpellTemplates.Templates.Damage;

/// <summary>
/// "~ deals N damage to each of one or two targets" (Prismari Charm's second
/// mode). One request for one or two different targets (CR 601.2c); "targets"
/// with no noun is any target (CR 115.4). Each chosen target takes N.
/// Before, no template bound the clause and the mode did nothing.
/// </summary>
public sealed class DamageEachOfOneOrTwoTargetsTemplate : ISpellTemplate
{
    private static readonly Regex Pattern = new(
        @"~\s+deals\s+(?<n>\d+)\s+damage\s+to\s+each\s+of\s+one\s+or\s+two\s+targets\b",
        RegexOptions.IgnoreCase);

    public int Priority => 60;
    public string Name => "DamageEachOfOneOrTwoTargets";
    public BotIntent Intent => BotIntent.Burn | BotIntent.Removal;

    public SpellDefinition? TryBind(SpellBindContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var m = Pattern.Match(ctx.Text);
        if (!m.Success || !int.TryParse(m.Groups["n"].Value, out var n) || n <= 0) return null;
        return DamageSpellFactory.DamageEachTargetSpell(
            n, 1, 2, "one or two targets", ctx.Resolver, ctx.Replacements, ctx.Caster, ctx.EventBus, ctx.Stack);
    }
}
