using System.Text.RegularExpressions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Game;
using Majik.Core.Players.Agents;

namespace Majik.Core.CardData.SpellTemplates.Templates.Tokens;

/// <summary>
/// CR 701.36 — Populate. "Create a token that's a copy of a creature
/// token you control." The action is <see cref="Majik.Core.Keywords.PopulateAction"/>;
/// this template reads the sentence.
///
/// Triggers on bare "Populate." sentences (Wake the Reflections,
/// Druid's Deliverance's second clause); multi-populate ("Populate X
/// times" — Full Flowering) and conditional-populate ("Whenever a
/// creature dealt damage this way dies this turn, populate" — Ghired's
/// Belligerence) need their own bindings.
/// </summary>
public sealed class PopulateTemplate : ISpellTemplate
{
    // Matches a "Populate." sentence, allowing surrounding reminder text
    // and other clauses. Wake the Reflections ("Populate. (Create a token
    // that's a copy of a creature token you control.)") matches via the
    // sentence anchor; multi-clause spells with populate as one of several
    // clauses also match since the composer fires Rehydrate per clause.
    private static readonly Regex Pattern = new(
        @"(?:^|\.\s|\n)populate(?:\s*\.|\s*$)",
        RegexOptions.IgnoreCase);

    public int Priority => 60;
    public string Name => "Populate";
    public BotIntent Intent => BotIntent.Token;

    public SpellDefinition? TryBind(SpellBindContext ctx) =>
        SpellTemplateBindHelper.DefaultTryBind(this, ctx);

    public IReadOnlyDictionary<string, string>? TryExtractParams(string oracleText) =>
        Pattern.IsMatch(oracleText) ? EmptyParams.Instance : null;

    // CR 701.36 — the one populate (PopulateAction): the player's choice of
    // creature token, a copy of it, the action's event.
    public SpellDefinition Rehydrate(IReadOnlyDictionary<string, string> @params, SpellBindContext ctx) =>
        SpellDefinition.Of(new Majik.Core.Keywords.PopulateEffect(ctx.Caster));
}
