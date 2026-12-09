using Majik.Core.Decisions;
using System.Text.RegularExpressions;
using Majik.Core.Abilities;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Majik.Core.Primitives;

namespace Majik.Core.CardData.SpellTemplates.Templates.Bespoke;

/// <summary>
/// Brainstorm (Ice Age and many reprints). Instant — {U}. Oracle text:
///
///   "Draw three cards, then put two cards from your hand on top of your
///    library in any order."
///
/// ## Implemented (v1)
/// - Bespoke template — matches the canonical oracle fragment.
/// - Sequential resolution: draw three first, then return two from hand to
///   the top of the caster's library.
/// - The caster picks the two cards and their order (CR 608.2d); with no
///   agent, the two newest cards in hand go back, the newest on top.
/// - Graceful degradation: empty library produces a partial / no draw and
///   then puts back whatever cards exist (up to 2 from hand). Hand with
///   fewer than 2 cards after drawing returns however many are available.
///
/// ## Deferred (v1 gaps)
/// - <b>SBA on empty library</b>: the per-card draw loop short-circuits on
///   empty library; loss-from-empty-draw state-based action is the engine's
///   responsibility (CR 704.5b). Acceptable because vanilla DrawCards
///   primitives across this codebase behave the same way.
/// </summary>
public sealed class BrainstormTemplate : ISpellTemplate
{
    private static readonly Regex Pattern = new(
        @"draw\s+three\s+cards,\s*then\s+put\s+two\s+cards\s+from\s+your\s+hand\s+"
        + @"on\s+top\s+of\s+your\s+library\s+in\s+any\s+order",
        RegexOptions.IgnoreCase | RegexOptions.Singleline);

    public int Priority => 100;
    public string Name => "Brainstorm";
    public BotIntent Intent => BotIntent.Cantrip | BotIntent.Draw;

    public SpellDefinition? TryBind(SpellBindContext ctx) =>
        SpellTemplateBindHelper.DefaultTryBind(this, ctx);

    public IReadOnlyDictionary<string, string>? TryExtractParams(string oracleText) =>
        Pattern.IsMatch(oracleText) ? EmptyParams.Instance : null;

    public SpellDefinition Rehydrate(IReadOnlyDictionary<string, string> @params, SpellBindContext ctx) =>
        BuildSpell(ctx.Caster);

    private static SpellDefinition BuildSpell(Player caster) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: Array.Empty<TargetRequest>(),
        EffectFactory: _ => new IEffect[] { new Effect("Brainstorm", async rc =>
        {
            var you = rc.YouOf(caster);
            // 1) Draw three cards.
            for (var i = 0; i < 3; i++)
            {
                var top = you.Zones.Library.GetCards().FirstOrDefault();
                if (top == null)
                {
                    you.MarkTriedToDrawFromEmptyLibrary();
                    break;
                }
                Fx.CompleteDraw(you, top);
            }

            // 2) The caster picks two cards from hand and their order, the
            //    first picked ending up on top.
            var hand = you.Zones.Hand.GetCards().ToList();
            var returnCount = Math.Min(2, hand.Count);
            if (returnCount == 0) return;

            // With no agent to ask: the two newest cards, the newest on top.
            IReadOnlyList<ICard> ordered = rc.Decisions.IsSeated(you)
                ? await rc.Decisions.OrderFromHandAsync(you, hand, returnCount, BotIntent.LibraryReorder)
                    .ConfigureAwait(false)
                : hand.Skip(hand.Count - returnCount).Reverse().ToList();

            // Library top is index 0 (see LibrarySpellFactory.DrawCards_).
            for (var i = ordered.Count - 1; i >= 0; i--)
            {
                you.Zones.Hand.RemoveCard(ordered[i]);
                you.Zones.Library.InsertCardAt(0, ordered[i]);
            }
        }) });
}
