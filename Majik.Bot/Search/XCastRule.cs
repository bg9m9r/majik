using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.Bot.Search;

/// <summary>
/// The bot's one rule for a spell with {X} in its cost (CR 107.3, 601.2f):
/// the X it would choose and whether casting it is worth a card. Used by the X
/// prompt (<see cref="BotPlayerAgent"/>), the cast offers the bot considers
/// (<see cref="LegalActionEnumerator"/>) and the score of a cast
/// (<c>PriorityPolicy</c>), so the three cannot disagree.
/// <list type="bullet">
///   <item>The largest X is <see cref="Majik.Core.Costs.CostReduction.LargestAffordableX"/>:
///   the total with X, every tax, reduction and minimum (Trinisphere), that
///   the bot's mana can pay, among the X no "can't cast" effect or permission forbids
///   (<see cref="Majik.Core.Costs.CostReduction.IsXAllowed"/>, CR 601.2e).</item>
///   <item>A spell that says its X must be a certain value to do anything
///   (Disrupting Shoal) takes the largest such X it can pay.</item>
///   <item>A spell whose X does nothing takes X = 0: an instant or sorcery
///   whose definition reads no X (#4000), and a permanent on
///   <see cref="SpellX.PermanentsWhoseXDoesNothing"/>.</item>
///   <item>A permanent whose X sets the mana value it locks (Chalice of the
///   Void) takes <see cref="ManaValueLockX.Choose"/>.</item>
///   <item>A permanent that does nothing at X = 0 is not cast for X = 0: a
///   0-toughness creature that enters with X counters (Walking Ballista,
///   Hangarback Walker) dies, and a lock at 0 locks nothing unless the
///   opponent has shown a mana-value-0 spell. A cast whose cost is not the
///   mana cost (a free cast) is not judged here.</item>
/// </list>
/// </summary>
internal static class XCastRule
{
    /// <summary>Whether <paramref name="card"/>'s printed cost has {X}.</summary>
    public static bool HasX(ICard card) => ManaCost.Parse(card.ManaCost ?? "").HasX;

    /// <summary>The largest X whose total cost the bot can pay now; 0 when none.</summary>
    /// <param name="alternative">The way it is cast; null: the cast in progress's, if any.</param>
    public static int LargestAffordableX(GameContext ctx, Player self, ICard card, IAlternativeCost? alternative = null)
    {
        alternative = WayWithX(ctx, card, alternative);
        var layers = self.Zones.Battlefield.GetCards().OfType<Permanent>()
            .Select(p => p.ActiveEffects).FirstOrDefault(e => e != null);
        var upTo = Majik.Core.Api.PriorityLegalActions.PotentialMana(self, layers);
        try
        {
            return Majik.Core.Costs.CostReduction.LargestAffordableX(
                card, self, ctx.AllPlayers,
                // #4259 / CR 106.4: only mana this spell may be paid with (Eldrazi
                // Temple's {C}{C} pays no Walking Ballista).
                cost => BotPlayerAgent.CanPay(self, cost, Majik.Core.Mana.ManaSpendContext.ForProspectiveCast(card, self)), upTo, alternative) ?? 0;
        }
        catch (InvalidOperationException) { return 0; }
    }

    /// <summary>The X the bot chooses when it casts <paramref name="card"/>.</summary>
    /// <param name="alternative">The way it is cast; null: the cast in progress's, if any.</param>
    public static int ChooseX(GameContext ctx, Player self, ICard card, IAlternativeCost? alternative = null)
    {
        alternative = WayWithX(ctx, card, alternative);
        bool Allowed(int x) => CostReduction.IsXAllowed(card, self, x, alternative);
        if (XDoesNothing(ctx, self, card)) return 0;
        var largest = LargestAffordableX(ctx, self, card, alternative);
        // CR 702.44a. Paying more colorless mana cannot add a sunburst counter.
        if (largest > 0 && card is Permanent permanent && Majik.Core.Combat.CombatAbilities.HasKeyword(permanent, "Sunburst")
            && Allowed(0))
        {
            var spend = Majik.Core.Mana.ManaSpendContext.ForProspectiveCast(card, self);
            if (!Majik.Core.CardData.ColorChoice.ChoosableColors.Any(color => BotPlayerAgent.CanPay(self, ManaCost.OneOf(color), spend)))
                return 0;
        }
        if (ManaValueLockX.IsManaValueLock(card))
            return ManaValueLockX.Choose(ctx, self, largest, Allowed);
        // A spell that says what its X must be to do anything (Disrupting
        // Shoal: the mana value of the spell it counters) takes the largest
        // such X it can pay; with none, the largest, and EmptySpellRule keeps
        // the bot from casting it.
        if (largest > 0 && ctx.SpellDefinitions?.Invoke(card, self) is { HasVariableX: true, WouldChangeSomething: not null } definition
            && !definition.WouldChange(new SpellEmptinessProbe(ctx, self, largest)))
        {
            for (var x = largest - 1; x >= 0; x--)
            {
                if (definition.WouldChange(new SpellEmptinessProbe(ctx, self, x))
                    && Allowed(x)) return x;
            }
        }
        return largest;
    }

    /// <summary>
    /// Whether casting <paramref name="card"/> for its mana cost now would
    /// waste the card: it is a permanent that does nothing at X = 0 and the X
    /// the bot would choose is 0.
    /// </summary>
    public static bool WastesTheCard(GameContext ctx, Player self, ICard card, IAlternativeCost? alternative = null)
    {
        if (!HasX(card) || !DoesNothingAtZero(ctx, self, card)) return false;
        return ChooseX(ctx, self, card, alternative) == 0;
    }

    // A cost with no {X} takes no choice of X (CR 107.3b), so it sizes none.
    private static IAlternativeCost? WayWithX(GameContext ctx, ICard card, IAlternativeCost? alternative)
    {
        alternative ??= ctx.Stack.BeingCast.LastOrDefault(c => ReferenceEquals(c.Card, card))?.Alternative;
        return alternative is { AlternativeManaCost.HasX: true } ? alternative : null;
    }

    private static bool XDoesNothing(GameContext ctx, Player self, ICard card) =>
        SpellX.PermanentsWhoseXDoesNothing.Contains(card.Name)
        || ((card.HasType(CardType.Instant) || card.HasType(CardType.Sorcery))
            && ctx.SpellDefinitions?.Invoke(card, self) is { HasVariableX: false });

    private static bool DoesNothingAtZero(GameContext ctx, Player self, ICard card) =>
        card is Creature { Toughness: <= 0 }
        || (ManaValueLockX.IsManaValueLock(card) && !ManaValueLockX.OpponentHasShown(ctx, self, 0));
}
