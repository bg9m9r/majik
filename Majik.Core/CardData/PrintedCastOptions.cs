using System.Text.RegularExpressions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;

namespace Majik.Core.CardData;

/// <summary>
/// Records on a deck card the casting costs its text prints, so the priority
/// prompt can offer them (<c>CastOptions</c>).
/// </summary>
internal static class PrintedCastOptions
{
    private static readonly Regex ReminderText = new(@"\s*\([^)]*\)");

    private static readonly Regex PrintedFlashbackLine = new(
        @"^Flashback(?:[ —\-–]).*$", RegexOptions.Multiline);

    /// <param name="built">The card.</param>
    /// <param name="printedName">The name its card data is filed under.</param>
    /// <param name="cardRepo">The card data; nothing is recorded without it.</param>
    public static void Record(ICard built, string printedName, ICardRepository? cardRepo)
        => Record(built, cardRepo?.GetByName(printedName));

    internal static void Record(ICard built, CardEntity? entity)
    {
        Majik.Core.Definitions.DefinitionRoute.Refuse(built, "the printed casting options");
        // CR 702.34a — record printed flashback so the priority prompt can
        // offer a cast from the graveyard. Only a keyword line
        // ("Flashback {2}{R}") on an instant or sorcery counts; text that
        // grants flashback to other cards (Snapcaster Mage) does not.
        if (built is Card concrete
            && (CurrentTypes.HasType(built, CardType.Instant) || CurrentTypes.HasType(built, CardType.Sorcery))
            && entity?.OracleText is { } oracle
            && PrintedFlashbackLine.Match(oracle) is { Success: true } line
            // Reminder text ("(You may cast this card from your graveyard
            // ...)") is not part of the cost.
            && FlashbackOracleParser.TryParse(ReminderText.Replace(line.Value, "")) is { } flashback)
        {
            concrete.SetPrintedFlashback(flashback);
            if (flashback.UnsupportedCost is { } unsupported)
            {
                // Never silent: the card keeps its flashback text, but no
                // cast option is offered for a cost the engine cannot charge.
                Majik.Core.Game.EngineDiagnostics.Report(
                    new NotSupportedException($"Flashback cost part not supported: {unsupported}"),
                    $"{concrete.Name}: flashback is not offered; its cost \"{flashback.RawCostText}\" has a part the engine cannot pay ({unsupported})");
            }
        }
        // CR 702.62a — record printed suspend ("Suspend 3—{2}{B}{B}") so the
        // priority prompt can offer suspending the card from hand.
        if (built is Card suspendable && suspendable.PrintedSuspend is null
            && entity?.OracleText is { } suspendOracle
            && SuspendOracleParser.TryParse(suspendOracle) is { } suspend)
        {
            suspendable.SetPrintedSuspend(suspend);
        }

        // CR 702.33a / 702.74a — record printed kicker and evoke so the
        // priority prompt can offer a kicked cast and an evoked cast. Evoke is
        // a creature keyword.
        if (built is Card withCosts && entity?.OracleText is { } costText)
        {
            withCosts.SetPrintedCastCosts(
                PrintedCastCostParser.Kicker(costText),
                CurrentTypes.HasType(built, CardType.Creature)
                    ? PrintedCastCostParser.Evoke(costText)
                    : null,
                // CR 702.118a — spectacle, on any card type that prints it.
                PrintedCastCostParser.Spectacle(costText),
                // CR 702.138a — escape, on any card type that prints it.
                PrintedCastCostParser.Escape(costText));
            var maxSpeedCast = Keywords.SpeedRules.MaxSpeedPrefix + Majik.Core.Definitions.GraveyardCastPermissionDef.Wording;
            if (costText.Contains(maxSpeedCast, StringComparison.Ordinal)
                && costText.Split('\n').Any(line => line.Trim() == maxSpeedCast)
                && !withCosts.Abilities.OfType<Effects.ConditionalSelfGrant>()
                    .Any(a => a.Ability is Majik.Core.Definitions.GraveyardCastPermissionDef.GraveyardCastPermission))
            {
                var ability = new Majik.Core.Definitions.GraveyardCastPermissionDef.GraveyardCastPermission();
                withCosts.AddAbility(Keywords.SpeedRules.Grant(ability));
            }
            // CR 601.3, 118.8 — "You may cast this card from your graveyard
            // by [cost] in addition to paying its other costs".
            withCosts.PrintedGraveyardCastCost = Majik.Core.Costs.AdditionalCostSentence.FindGraveyardCast(costText);
            // CR 118.9 — "You may [cost] rather than pay this spell's mana
            // cost", on any card type that prints it.
            // A line the grammar does not read whole is recorded as unread:
            // the card is refused, never offered in part (#4877).
            withCosts.SetPrintedAlternativeCost(
                Majik.Core.Costs.PrintedAlternativeCostParser.TryParse(costText),
                Majik.Core.Costs.PrintedAlternativeCostParser.LineOf(costText));
        }
    }
}
