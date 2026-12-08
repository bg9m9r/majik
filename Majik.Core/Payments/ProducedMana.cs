using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Mana;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.Core.Payments;

/// <summary>
/// The mana abilities a mana step activated (CR 601.2g, 602.2b, 605.3a), each
/// with what activating it did. When the action then turns out illegal,
/// <see cref="Reverse"/> takes them back, last first (CR 732.1): the permanents
/// the ability tapped are untapped, the mana it added leaves the pool and what
/// it caused to trigger is not put on the stack.
/// <para>Not reversed, as CR 732.1 allows or requires: an ability whose cost
/// did more than tap (a Treasure's sacrifice, life paid, damage taken, a
/// counter, mana: #3759); one that moved cards of a library; and one whose
/// mana was spent on an ability that stays. Their mana stays in the pool.</para>
/// </summary>
internal sealed class ProducedMana
{
    private sealed record Activation(
        IManaAbility Ability, ManaCost Made, IReadOnlyList<ManaUnit> Added, IReadOnlyList<Permanent> Tapped,
        IReadOnlyList<ITriggeredAbility> Triggered, bool TouchedALibrary);

    /// <summary>Nothing was produced (the pool already paid, or nothing could).</summary>
    public static ProducedMana None => new(null);

    private readonly Player? _payer;
    private readonly List<Activation> _activations = new();
    private IReadOnlyList<string>? _kept;

    internal ProducedMana(Player? payer) => _payer = payer;

    public bool IsEmpty => _activations.Count == 0;

    /// <summary>Each ability activated and the mana it made.</summary>
    internal IReadOnlyList<(IManaAbility Ability, ManaCost Produced)> Produced =>
        _activations.Select(a => (a.Ability, a.Made)).ToList();

    /// <summary>Activate <paramref name="ability"/>, noting what it does. False
    /// when it is refused, with nothing done.</summary>
    internal bool Activate(IManaAbility ability, ManaPaymentResolver search)
    {
        var payer = _payer!;
        var triggers = payer.Game?.Services.Triggers;
        var queued = triggers?.PendingCount ?? 0;
        var pool = payer.ManaPool.Units.ToList();
        var untapped = payer.Zones.Battlefield.GetCards().OfType<Permanent>().Where(p => !p.IsTapped).ToList();
        var libraries = LibrarySizes(payer);
        if (search.TryProduce(ability, payer) is not { } made) return false;

        var added = payer.ManaPool.Units.Where(u => !pool.Remove(u)).ToList();
        _activations.Add(new Activation(ability, made, added, untapped.Where(p => p.IsTapped).ToList(),
            triggers?.QueuedSince(queued) ?? Array.Empty<ITriggeredAbility>(),
            !libraries.SequenceEqual(LibrarySizes(payer))));
        return true;
    }

    private static List<int> LibrarySizes(Player payer) =>
        (payer.Game?.Players ?? (IReadOnlyList<Player>)[payer]).Select(p => p.Zones.Library.GetCards().Count()).ToList();

    /// <summary>Take the activations back. Returns each one that stays, with why.</summary>
    public IReadOnlyList<string> Reverse()
    {
        if (_kept is not null) return _kept;
        var kept = new List<string>();
        for (var i = _activations.Count - 1; i >= 0; i--)
        {
            var activation = _activations[i];
            var name = (activation.Ability.Source as ICard)?.Name ?? "A mana ability";
            if (activation.TouchedALibrary)
                kept.Add($"{name}: it moved cards of a library, which may not be reversed (CR 732.1).");
            else if (!activation.Ability.CostOnlyTaps)
                kept.Add($"{name}: its cost did more than tap, so it stays activated (CR 732.1).");
            else if (!Holds(activation.Added))
                kept.Add($"{name}: its mana was spent on a mana ability that stays (CR 732.1).");
            else
            {
                _payer!.TakeBackMana(activation.Added);
                foreach (var permanent in activation.Tapped)
                {
                    if (permanent.Zone == Zones.ZoneType.Battlefield) permanent.ReverseTap(); // CR 732.1: reversed, not untapped
                }
                _payer.Game?.Services.Triggers.Withdraw(activation.Triggered);
            }
        }
        return _kept = kept;
    }

    private bool Holds(IReadOnlyList<ManaUnit> units)
    {
        var pool = _payer!.ManaPool.Units.ToList();
        return units.All(pool.Remove);
    }
}
