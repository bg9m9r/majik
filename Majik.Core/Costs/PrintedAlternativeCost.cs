using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.Costs;

/// <summary>
/// CR 118.9 / 601.2b / 601.2h — one cast paying a card's printed "You may
/// [cost] rather than pay this spell's mana cost"
/// (<see cref="PrintedAlternativeCostSpec"/>). The one alternative cost for
/// every such line: its mana replaces the mana cost in the total (CR 601.2f,
/// so additional costs, increases and reductions apply to it, CR 118.9d), and
/// its other parts (life, cards exiled or discarded from the hand, permanents
/// returned or sacrificed) are paid as the spell is cast.
/// <para>The player chooses the objects each part takes while casting
/// (<see cref="Majik.Core.Game.AlternativeCostChoice"/>, with Cancel) and the
/// choice is stamped here with <see cref="Choose"/>. Payment takes exactly
/// those. With nothing chosen, a part is paid only when the objects it could
/// take are exactly as many as it needs: the cost never chooses for the
/// player.</para>
/// <para>An instance belongs to one cast in one game; <see cref="ForNewCast"/>
/// gives the same cost with nothing chosen.</para>
/// </summary>
public class PrintedAlternativeCost : IAlternativeCost
{
    private readonly IReadOnlyList<ICard>?[] _chosen;

    /// <summary>A cast paying <paramref name="spec"/>, nothing chosen yet.</summary>
    public PrintedAlternativeCost(PrintedAlternativeCostSpec spec)
    {
        Spec = spec ?? throw new ArgumentNullException(nameof(spec));
        _chosen = new IReadOnlyList<ICard>?[spec.Parts.Count];
    }

    /// <summary>The cost for <paramref name="spec"/>: one that declares X
    /// (CR 107.3b) when a part's card defines it.</summary>
    public static PrintedAlternativeCost For(PrintedAlternativeCostSpec spec) =>
        spec.DeclaresX ? new PrintedAlternativeCostWithX(spec) : new PrintedAlternativeCost(spec);

    /// <summary>The printed cost.</summary>
    public PrintedAlternativeCostSpec Spec { get; }

    /// <summary>The same printed cost for another cast (or the same cast in a
    /// copy of the game), with nothing chosen.</summary>
    public PrintedAlternativeCost ForNewCast() => For(Spec);

    /// <inheritdoc/>
    public string Description => $"{Spec.Words} rather than pay this spell's mana cost";

    /// <inheritdoc/>
    public ManaCost AlternativeManaCost => Spec.Mana;

    /// <summary>The objects chosen for part <paramref name="part"/>, or null.</summary>
    public IReadOnlyList<ICard>? ChosenFor(int part) => _chosen[part];

    /// <summary>CR 601.2h — stamp the objects part <paramref name="part"/>
    /// takes; null clears the choice.</summary>
    public void Choose(int part, IReadOnlyList<ICard>? chosen) =>
        _chosen[part] = chosen is { Count: > 0 } ? chosen.ToList() : null;

    /// <summary>Clear every choice (a cast that asks again).</summary>
    public void ClearChoices() => Array.Clear(_chosen);

    /// <summary>
    /// The order the parts are chosen in: the part with the fewest objects to
    /// choose from first, so a card only it can use ("an Island card") is not
    /// taken by a part that could use any ("another card").
    /// </summary>
    public IReadOnlyList<int> ChoiceOrder(ICard spell, Player caster) =>
        Enumerable.Range(0, Spec.Parts.Count)
            .OrderBy(i => Candidates(i, spell, caster).Count - Spec.Parts[i].Count)
            .ThenBy(i => i)
            .ToList();

    /// <summary>
    /// The objects part <paramref name="part"/> may take: cards of its kind in
    /// the caster's hand, or permanents of its kind the caster controls
    /// (whoever owns them), never the spell itself and never an object another
    /// part has chosen. In the order a bot gives them up: the card that defines
    /// X by greatest mana value, other cards by what the hand needs least,
    /// permanents least valuable first.
    /// </summary>
    public IReadOnlyList<ICard> Eligible(int part, ICard spell, Player caster)
    {
        var taken = new HashSet<ICard>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < _chosen.Length; i++)
            if (i != part && _chosen[i] is { } other) taken.UnionWith(other);
        return Candidates(part, spell, caster).Where(c => !taken.Contains(c)).ToList();
    }

    private IReadOnlyList<ICard> Candidates(int part, ICard spell, Player caster)
    {
        var p = Spec.Parts[part];
        if (!p.FromHand)
        {
            // A permanent with a mana ability that uses it up (a Treasure, an
            // Eldrazi Spawn) last: taken for this cost it makes no mana for
            // the same cast (Kept), so the others are given up first.
            return SacrificeChoice.Eligible(caster, c => !ReferenceEquals(c, spell) && p.Filter.Matches(c), new(spell, IsCost: true))
                .OrderBy(c => c.EffectiveAbilities.OfType<Majik.Core.Abilities.IManaAbility>().Any(a => a.CostSacrificesOrDiscards) ? 1 : 0)
                .ToList<ICard>();
        }
        var cards = caster.Zones.Hand.GetCards()
            .Where(c => c.Zone == ZoneType.Hand && !ReferenceEquals(c, spell) && p.Filter.Matches(c))
            .ToList();
        if (p.ManaValueIsX) return cards.OrderByDescending(ManaValueOf).ToList();
        // What the hand needs least first (the same rule as a discard cost).
        var ordered = new List<ICard>(cards.Count);
        while (cards.Count > 0)
        {
            var next = Majik.Core.Players.Agents.DiscardCostPolicy.Choose(caster, cards);
            ordered.Add(next);
            cards.Remove(next);
        }
        return ordered;
    }

    /// <summary>
    /// CR 601.2g-h — the objects this cost takes, which the mana payment of
    /// the same cast must leave to it (<see cref="Majik.Core.Game.CastSpend"/>):
    /// each part's chosen objects, or, before the choice, the first of its
    /// candidates (the ones a bot gives up, and the ones that make no mana by
    /// being used up, so an offer is judged against the choice that leaves the
    /// most mana).
    /// </summary>
    public IReadOnlyCollection<ICard> Kept(ICard spell, Player caster)
    {
        var kept = new List<ICard>();
        var cost = _chosen.Any(c => c is null) ? ForNewCast() : this;
        if (!ReferenceEquals(cost, this))
        {
            for (var i = 0; i < _chosen.Length; i++) cost.Choose(i, _chosen[i]);
            foreach (var i in cost.ChoiceOrder(spell, caster))
            {
                if (cost.ChosenFor(i) is null) cost.Choose(i, cost.Eligible(i, spell, caster).Take(Spec.Parts[i].Count).ToList());
            }
        }
        for (var i = 0; i < _chosen.Length; i++)
            if (cost.ChosenFor(i) is { } chosen) kept.AddRange(chosen);
        return kept;
    }

    /// <summary>The mana value a card in hand has (CR 202.3).</summary>
    protected static int ManaValueOf(ICard card) => Majik.Core.Rules.SpellManaValue.Of(card);

    /// <summary>
    /// The objects each part takes, or null when a part cannot be paid as
    /// things stand: the player's choice while every chosen object is still
    /// one the part may take (CR 400.7), else, with nothing chosen, the
    /// eligible objects when they are exactly as many as the part needs.
    /// </summary>
    private IReadOnlyList<ICard>[]? Picks(ICard spell, Player caster)
    {
        var picks = new IReadOnlyList<ICard>[_chosen.Length];
        var used = new HashSet<ICard>(ReferenceEqualityComparer.Instance);
        // Chosen parts first: an unchosen part takes what they leave.
        foreach (var i in Enumerable.Range(0, _chosen.Length).OrderBy(i => _chosen[i] is null).ThenBy(i => i))
        {
            var part = Spec.Parts[i];
            var open = Candidates(i, spell, caster).Where(c => !used.Contains(c)).ToList();
            IReadOnlyList<ICard> take;
            if (_chosen[i] is { } chosen)
            {
                if (chosen.Count != part.Count
                    || chosen.Distinct(ReferenceEqualityComparer.Instance).Count() != part.Count
                    || !chosen.All(open.Contains)) return null;
                take = chosen;
            }
            else if (open.Count == part.Count) take = open;
            else return null;
            picks[i] = take;
            used.UnionWith(take);
        }
        return picks;
    }

    /// <summary>
    /// Whether the parts can all be paid from different objects: each part,
    /// fewest candidates first, takes the candidates the other parts can use
    /// least.
    /// </summary>
    private bool CanBeChosen(ICard spell, Player caster)
    {
        var candidates = Enumerable.Range(0, Spec.Parts.Count).Select(i => Candidates(i, spell, caster)).ToList();
        var used = new HashSet<ICard>(ReferenceEqualityComparer.Instance);
        foreach (var i in Enumerable.Range(0, Spec.Parts.Count).OrderBy(i => candidates[i].Count - Spec.Parts[i].Count))
        {
            var open = candidates[i].Where(c => !used.Contains(c))
                .OrderBy(c => candidates.Count(other => other.Contains(c)))
                .Take(Spec.Parts[i].Count).ToList();
            if (open.Count < Spec.Parts[i].Count) return false;
            used.UnionWith(open);
        }
        return true;
    }

    /// <summary>
    /// CR 118.9 / 601.2b — whether <paramref name="caster"/> may cast
    /// <paramref name="card"/> for this cost: its condition holds, the life can
    /// be paid (CR 119.4) and every part has objects to take. The turn
    /// condition is <see cref="IsLegalOnTurnOf"/>.
    /// </summary>
    public bool CanCastFor(ICard card, Player caster)
    {
        if (card is null || caster is null) return false;
        if (!Spec.ConditionHolds(caster)) return false;
        if (!Majik.Core.Rules.LifePayment.CanPay(caster, Spec.Life)) return false;
        return CanBeChosen(card, caster);
    }

    /// <summary>"If it's not your turn" / "If it's your turn": whether the
    /// cost may be used while <paramref name="activePlayer"/> has the turn.</summary>
    public bool IsLegalOnTurnOf(Player? activePlayer, Player caster) => Spec.Turn switch
    {
        AlternativeCostTurn.NotYours => activePlayer is not null && !ReferenceEquals(activePlayer, caster),
        AlternativeCostTurn.Yours => ReferenceEquals(activePlayer, caster),
        _ => true,
    };

    /// <summary>CR 601.2h — the chosen objects are still there to take, and
    /// the life can be paid (CR 119.4).</summary>
    public bool CanPayAtCast(ICard card, Player caster) =>
        caster is not null && Majik.Core.Rules.LifePayment.CanPay(caster, Spec.Life) && Picks(card, caster) is not null;

    /// <summary>
    /// CR 601.2h — pay everything but the mana as the spell is cast: the life,
    /// then each part in printed order. A spell that is countered has still
    /// paid it. Every move goes through the engine's own exile, discard,
    /// return and sacrifice, so replacements and triggers see it.
    /// </summary>
    /// <exception cref="InvalidOperationException">A chosen object is no
    /// longer there to take (it left while the mana was paid, CR 601.2g): the
    /// cast is illegal and is reversed (CR 732.1). Nothing of this cost is
    /// paid, and the spell is never cast without it.</exception>
    public void PayAtCast(ICard card, Player caster)
    {
        if (Picks(card, caster) is not { } picks)
        {
            throw new InvalidOperationException(
                $"Cannot cast {card?.Name}: {Description} can no longer be paid (CR 601.2h).");
        }
        Fx.PayLife(caster, Spec.Life);
        for (var i = 0; i < picks.Length; i++)
        {
            // Each part takes its cards at the same time: one event.
            using var together = Majik.Core.Services.ZoneService.SimultaneouslyIn(caster);
            foreach (var taken in picks[i].ToList())
            {
                switch (Spec.Parts[i].Action)
                {
                    case AlternativeCostAction.ExileFromHand:
                        Fx.MoveToExile(taken);
                        break;
                    case AlternativeCostAction.Discard:
                        Fx.DiscardCard(caster, taken, wasCost: true, source: card);
                        break;
                    case AlternativeCostAction.ReturnToHand:
                        Fx.BounceToHand(taken, Majik.Core.Services.ZoneServiceRegistry.Get(caster));
                        break;
                    case AlternativeCostAction.Sacrifice:
                        SacrificeCostHelper.Sacrifice(caster, taken, card);
                        break;
                }
            }
        }
    }

    /// <summary>Nothing to do on resolution: the cost was paid at cast.</summary>
    public void OnResolved(ICard card, Player caster) { }
}

/// <summary>
/// CR 107.3b — a printed alternative cost whose exiled card defines X (the
/// Shoals' "exile a blue card with mana value X from your hand"): X is that
/// card's mana value, 0 until it is chosen.
/// </summary>
public sealed class PrintedAlternativeCostWithX : PrintedAlternativeCost, IAlternativeCostWithX
{
    /// <inheritdoc cref="PrintedAlternativeCost(PrintedAlternativeCostSpec)"/>
    public PrintedAlternativeCostWithX(PrintedAlternativeCostSpec spec) : base(spec) { }

    /// <inheritdoc/>
    public int X
    {
        get
        {
            for (var i = 0; i < Spec.Parts.Count; i++)
                if (Spec.Parts[i].ManaValueIsX && ChosenFor(i) is { Count: > 0 } chosen) return ManaValueOf(chosen[0]);
            return 0;
        }
    }
}
