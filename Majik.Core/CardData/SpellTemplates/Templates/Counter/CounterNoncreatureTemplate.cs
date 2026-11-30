using System.Text.RegularExpressions;
using Majik.Core.Game;

using Majik.Core.Cards;
namespace Majik.Core.CardData.SpellTemplates.Templates.Counter;

public sealed class CounterNoncreatureTemplate : ISpellTemplate
{
    private static readonly Regex Pattern = new(
        @"counter\s+target\s+noncreature\s+spell", RegexOptions.IgnoreCase);

    public int Priority => 50;
    public string Name => "CounterNoncreature";
    public BotIntent Intent => BotIntent.Counter;

    public SpellDefinition? TryBind(SpellBindContext ctx) =>
        SpellTemplateBindHelper.DefaultTryBind(this, ctx);

    public IReadOnlyDictionary<string, string>? TryExtractParams(string oracleText) =>
        !CounterSpellFactory.CountersUnlessPaid(oracleText) && Pattern.IsMatch(oracleText) ? CounterSpellFactory.CounterParams(oracleText) : null;

    public SpellDefinition Rehydrate(IReadOnlyDictionary<string, string> @params, SpellBindContext ctx) =>
        CounterSpellFactory.CounterTypedSpell(ctx.Resolver, ctx.Stack, requireNonCreature: true,
            destination: CounterSpellFactory.Destination(@params),
            targetDescription: CounterSpellFactory.TargetDescription(@params));
}
