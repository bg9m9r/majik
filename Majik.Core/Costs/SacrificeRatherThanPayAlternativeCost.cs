using System.Collections.Immutable;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.Targeting;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.Costs;

/// <summary>
/// CR 118.9 / 601.2h — "You may sacrifice [N permanents of a kind] rather than
/// pay this spell's mana cost" (the Flare cycle's nontoken creature of a
/// colour, Fireblast's two Mountains). The one shape of every such
/// alternative cost: the player chooses which permanents as the spell is cast
/// (<see cref="ISacrificeChoiceCost"/>, asked by the cast flow through the
/// shared sacrifice choice, with Cancel), and payment sacrifices exactly those.
/// <para>A cost may be built with the permanents already chosen (a bot's probe
/// names them); otherwise it is offered while enough eligible permanents exist
/// and the choice is asked during the cast. With no choice and more eligible
/// permanents than it needs, it cannot be paid: the cost never picks for the
/// player.</para>
/// </summary>
public abstract class SacrificeRatherThanPayAlternativeCost : IAlternativeCost, ISacrificeChoiceCost, IObjectSelectionCost
{
    private IReadOnlyList<Permanent>? _chosen;
    private readonly ObjectCostSelection _selection;
    private ImmutableArray<PaidObject> _paid;

    ObjectCostSelection IObjectSelectionCost.Selection => _selection;
    ImmutableArray<PaidObject> IObjectSelectionCost.PaidObjects => _paid;

    /// <param name="count">How many permanents the cost sacrifices.</param>
    /// <param name="noun">The printed words for them ("a nontoken blue creature", "two Mountains").</param>
    /// <param name="chosen">The permanents already chosen, or null to ask during the cast.</param>
    protected SacrificeRatherThanPayAlternativeCost(int count, string noun, IReadOnlyList<Permanent>? chosen)
    {
        if (count <= 0) throw new ArgumentOutOfRangeException(nameof(count));
        Count = count;
        Noun = noun ?? throw new ArgumentNullException(nameof(noun));
        _selection = new(ObjectCostAction.Sacrifice, ObjectFilter.Any, count, null, legacy: IsOfKind);
        _chosen = chosen is { Count: > 0 } ? chosen.ToList() : null;
    }

    /// <summary>How many permanents the cost sacrifices.</summary>
    public int Count { get; }

    /// <summary>The printed words for the permanents.</summary>
    public string Noun { get; }

    /// <summary>The permanents chosen so far (null until chosen).</summary>
    public IReadOnlyList<Permanent>? Chosen => _chosen;

    /// <summary>Whether <paramref name="permanent"/> is of the printed kind.</summary>
    protected abstract bool IsOfKind(Permanent permanent);

    /// <inheritdoc/>
    public virtual string Description =>
        _chosen is { } c
            ? $"Sacrifice {string.Join(" and ", c.Select(p => p.Name))} rather than pay this spell's mana cost"
            : $"Sacrifice {Noun} rather than pay this spell's mana cost";

    /// <inheritdoc/>
    /// <remarks>No mana is paid — CR 118.9. The sacrifice is the whole cost.</remarks>
    public ManaCost AlternativeManaCost => ManaCost.Zero;

    int ISacrificeChoiceCost.SacrificeCount => Count;

    /// <summary>CR 701.21a — the permanents of the kind the player controls
    /// (whoever owns them), least valuable first.</summary>
    public IReadOnlyList<Permanent> EligiblePermanents(Player player) =>
        player == null ? [] : _selection.Candidates(player).Cast<Permanent>().ToArray();

    internal void Bind(Player payer, ICard source) => _selection.Bind(payer, source);

    /// <summary>CR 601.2h — stamp the player's choice; an empty list clears it.</summary>
    public void ChoosePermanents(IReadOnlyList<Permanent> chosen) =>
        _chosen = chosen is { Count: > 0 } ? chosen.ToList() : null;

    /// <summary>True when the choice already made is a legal payment for
    /// <paramref name="caster"/>: the right number of distinct permanents, each
    /// still eligible (CR 400.7).</summary>
    public bool HasValidChoice(Player caster) =>
        _chosen is { } c && c.Count == Count
        && c.Distinct(ReferenceEqualityComparer.Instance).Count() == Count
        && c.All(p => IsStillEligible(p, caster));

    private bool IsStillEligible(Permanent p, Player caster) =>
        SacrificeChoice.CanSacrifice(_selection.PaymentBy(caster), p) && IsOfKind(p);

    /// <summary>The permanents to sacrifice: the player's choice, or, when the
    /// eligible permanents are exactly the number needed, those. Null when
    /// neither holds (the cost never chooses for the player).</summary>
    private IReadOnlyList<Permanent>? Picks(Player caster)
    {
        if (HasValidChoice(caster)) return _chosen;
        if (_chosen is not null) return null; // a choice that is no longer legal is not replaced
        var eligible = EligiblePermanents(caster);
        return eligible.Count == Count ? eligible : null;
    }

    /// <summary>CR 118.9 — castable this way while the chosen permanents are
    /// still eligible, or, with nothing chosen yet, while enough eligible
    /// permanents exist to choose from.</summary>
    public bool CanCastFor(ICard card, Player caster)
    {
        if (caster == null) return false;
        Bind(caster, card);
        if (_chosen is not null) return HasValidChoice(caster) && !_chosen.Any(p => ReferenceEquals(p, card));
        return EligiblePermanents(caster).Count(p => !ReferenceEquals(p, card)) >= Count;
    }

    /// <summary>CR 601.2h — the chosen permanents are still there to sacrifice.</summary>
    public bool CanPayAtCast(ICard card, Player caster)
    {
        if (caster is null) return false;
        Bind(caster, card);
        return Picks(caster) is not null;
    }

    /// <summary>
    /// CR 601.2h — paid as the spell is cast, not when it resolves: sacrifice
    /// the chosen permanents. A spell that is countered has still paid it.
    /// </summary>
    public void PayAtCast(ICard card, Player caster)
    {
        if (!CanPayAtCast(card, caster) || Picks(caster) is not { } picks) return;
        _selection.Choose(picks);
        var (objects, paid) = _selection.Take(caster, Description, allowDefault: false);
        SacrificeCostHelper.Sacrifice(_selection.PaymentBy(caster), objects);
        _paid = paid;
    }

    /// <summary>Nothing to do on resolution: the cost was paid at cast.</summary>
    public void OnResolved(ICard card, Player caster) { }

    /// <summary>CR 105.2 — a nontoken creature of <paramref name="color"/>.</summary>
    protected static bool IsNontokenCreatureOf(Permanent p, ManaColor color) =>
        p.IsEffectivelyCreature() && !p.IsToken && CardColors.GetColors(p).Contains(color);
}
