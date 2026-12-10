using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.ValueObjects;

namespace Majik.Core.Players.Agents;

/// <summary>
/// The one bot policy for the card to discard as a cost (a "Discard a card",
/// "Discard a creature card" or "Discard a land card" cost: Psychic Frog,
/// Yawgmoth, Fauna Shaman, Seismic Assault), shared by both bot agents. It
/// discards the eligible card least useful to keep, judged by what the hand,
/// the battlefield and the graveyard need (#4098), not by mana value alone.
/// From least to most worth keeping:
/// <list type="number">
///   <item>a creature card a reanimation spell in hand could bring back
///   (the graveyard is where the deck wants it);</item>
///   <item>a land beyond the lands the hand needs (see <see cref="NeededLands"/>);</item>
///   <item>a spell far from castable (mana value above lands on the
///   battlefield + 2);</item>
///   <item>a spell castable in two turns, then next turn, then now, a
///   second copy of a spell before the first; among equals the cheaper one
///   goes first (a cheap spell loses the most value as the game goes on);</item>
///   <item>a reanimation spell with nothing in the graveyard to return;</item>
///   <item>a spell that can be cast without its mana cost (Force of
///   Negation, an evoke creature);</item>
///   <item>a land the hand needs (the only land while under the needed count);</item>
///   <item>a reanimation spell with a creature card already in the
///   graveyard (Goryo's Vengeance with its target waiting).</item>
/// </list>
/// The cleanup discard to hand size (CR 514.1) keeps its own policy.
/// </summary>
public static class DiscardCostPolicy
{
    /// <summary>Answer a cost-discard prompt (<see cref="BotIntent.DiscardCost"/>,
    /// exactly one card, with a <see cref="ChoiceRequest.Chooser"/>). Returns
    /// false for any other request.</summary>
    public static bool TryChoose(ChoiceRequest request, out IReadOnlyList<object> answer)
    {
        ArgumentNullException.ThrowIfNull(request);
        var candidates = request.Candidates ?? Array.Empty<object>();
        if (!request.Intent.HasAny(BotIntent.DiscardCost) || request.Chooser is not { } chooser
            || request.Kind != ChoiceKind.PickN || request.Min != 1 || request.Max != 1
            || candidates.Count == 0 || !candidates.All(c => c is ICard))
        {
            answer = Array.Empty<object>();
            return false;
        }
        answer = new object[] { Choose(chooser, candidates.Cast<ICard>().ToList()) };
        return true;
    }

    /// <summary>The card <paramref name="self"/> discards from
    /// <paramref name="eligible"/> (the cards the cost can discard; the rest
    /// of the hand still counts toward what the hand needs).</summary>
    public static ICard Choose(Player self, IReadOnlyList<ICard> eligible)
    {
        ArgumentNullException.ThrowIfNull(self);
        ArgumentNullException.ThrowIfNull(eligible);
        if (eligible.Count == 0) throw new ArgumentException("nothing to discard", nameof(eligible));
        var view = new HandView(self, eligible);
        return eligible
            .Select((card, index) => (card, index, keep: view.KeepValue(card)))
            .OrderBy(t => t.keep)
            .ThenBy(t => HandView.IsLand(t.card) ? 0 : Cost(t.card))
            .ThenBy(t => t.index)
            .First().card;
    }

    /// <summary>Whether discarding <paramref name="card"/> gives up a land the
    /// hand does not need (a surplus land): used to weigh an ability whose only
    /// cost worth anything is the discard.</summary>
    public static bool IsSurplusLand(Player self, ICard card)
    {
        ArgumentNullException.ThrowIfNull(self);
        ArgumentNullException.ThrowIfNull(card);
        var view = new HandView(self, new[] { card });
        return HandView.IsLand(card) && !view.LandNeeded(card);
    }

    /// <summary>
    /// How many lands on the battlefield the hand needs: enough for its
    /// costliest spell that is not far from castable, at least three and at
    /// most five.
    /// </summary>
    public static int NeededLands(Player self)
    {
        ArgumentNullException.ThrowIfNull(self);
        return new HandView(self, Array.Empty<ICard>()).Needed;
    }

    // How much mana the card needs: CheapestTotal reads {2/W} as one (the one-pip rule).
    private static int Cost(ICard c)
    {
        try { return ManaCost.Parse(c.ManaCost ?? "").CheapestTotal; }
        catch (FormatException) { return 0; }
        catch (ArgumentException) { return 0; }
    }

    private sealed class HandView
    {
        private readonly List<ICard> _hand;
        private readonly int _landsInPlay;
        private readonly bool _reanimationInHand;
        private readonly bool _creatureInGraveyard;

        public int Needed { get; }

        public HandView(Player self, IReadOnlyList<ICard> eligible)
        {
            _hand = self.Zones.Hand.GetCards().ToList();
            foreach (var c in eligible) if (!_hand.Contains(c)) _hand.Add(c);
            _landsInPlay = self.Zones.Battlefield.GetCards().Count(c => CurrentTypes.HasType(c, CardType.Land));
            _reanimationInHand = _hand.Any(IsReanimation);
            _creatureInGraveyard = self.Zones.Graveyard.GetCards().Any(c => CurrentTypes.HasType(c, CardType.Creature));
            var near = _hand.Where(c => !IsLand(c) && Cost(c) <= _landsInPlay + 2).Select(Cost).DefaultIfEmpty(0).Max();
            Needed = Math.Clamp(near, 3, 5);
        }

        public static bool IsLand(ICard c) => CurrentTypes.HasType(c, CardType.Land);

        /// <summary>A land the hand needs: without it the lands on the
        /// battlefield plus the other lands in hand fall short of
        /// <see cref="Needed"/>.</summary>
        public bool LandNeeded(ICard land) =>
            _landsInPlay + _hand.Count(c => IsLand(c) && !ReferenceEquals(c, land)) < Needed;

        public int KeepValue(ICard c)
        {
            if (IsLand(c)) return LandNeeded(c) ? 80 : 20;
            if (IsReanimation(c)) return _creatureInGraveyard ? 95 : 70;
            // A spell castable without its mana cost (Force of Negation,
            // Subtlety's evoke, Solitude): interaction the mana cannot buy.
            if (CastsWithoutItsManaCost(c)) return 75;
            var cost = Cost(c);
            var far = cost > _landsInPlay + 2;
            if (CurrentTypes.HasType(c, CardType.Creature) && _reanimationInHand && (far || cost >= 5)) return 5;
            // A second copy of a spell is worth less than the first.
            var spare = _hand.Count(h => h.Name == c.Name) > 1 ? 15 : 0;
            if (far) return 30 - spare;
            if (cost <= _landsInPlay) return 60 - spare;
            if (cost <= _landsInPlay + 1) return 50 - spare;
            return 40 - spare;
        }
    }

    /// <summary>A spell whose printed text offers a way to cast it other than
    /// paying its mana cost ("rather than pay this spell's mana cost", evoke).</summary>
    private static bool CastsWithoutItsManaCost(ICard c)
    {
        string text;
        try { text = Majik.Core.CardData.PrintedCardText.Of(c.Name); }
        catch (InvalidOperationException) { return false; }
        return text.Contains("rather than pay this spell's mana cost", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Evoke", StringComparison.Ordinal);
    }

    /// <summary>
    /// An instant or sorcery that puts a creature card from a graveyard onto
    /// the battlefield (Goryo's Vengeance, Persist, Unburial Rites), read from
    /// the printed text.
    /// </summary>
    private static bool IsReanimation(ICard c)
    {
        if (!(CurrentTypes.HasType(c, CardType.Instant) || CurrentTypes.HasType(c, CardType.Sorcery))) return false;
        string text;
        try { text = Majik.Core.CardData.PrintedCardText.Of(c.Name); }
        catch (InvalidOperationException) { return false; }
        return text.Contains("graveyard to the battlefield", StringComparison.OrdinalIgnoreCase)
            || text.Contains("graveyard onto the battlefield", StringComparison.OrdinalIgnoreCase);
    }
}
