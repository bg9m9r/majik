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
    private sealed record SeatState(Player Player, List<ManaUnit> Pool, Func<Action> FinishDamage);
    private sealed record Activation(
        IManaAbility Ability, ManaCost Made, IReadOnlyList<(Player Player, IReadOnlyList<ManaUnit> Units)> Added,
        IReadOnlyList<Permanent> Tapped, IReadOnlyList<ITriggeredAbility> Triggered, bool TouchedALibrary,
        IReadOnlyList<Action> UndoDamage, bool RetainRider);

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
    internal async Task<bool> ActivateAsync(IManaAbility ability, ManaPaymentResolver search,
        Game.GameContext? view, CancellationToken ct)
    {
        var payer = _payer!;
        var triggers = payer.Game?.Services.Triggers;
        var queued = triggers?.PendingCount ?? 0;
        var seats = payer.Game?.Players ?? [payer];
        var before = seats.Select(p => new SeatState(p, p.ManaPool.Units.ToList(), p.RecordDamageForReversal())).ToList();
        var untapped = seats.SelectMany(p => p.Zones.Battlefield.GetCards()).OfType<Permanent>()
            .Where(p => !p.IsTapped).ToList();
        var libraries = LibrarySizes(payer);
        ManaCost? made = null;
        var retainRider = false;
        try
        {
            made = await search.TryProduceAsync(ability, payer, view, ct, () => retainRider = true).ConfigureAwait(false);
            return made is not null;
        }
        finally
        {
            var added = before.Select(seat => (seat.Player, Units: (IReadOnlyList<ManaUnit>)NewUnits(seat))).ToList();
            var tapped = untapped.Where(p => p.IsTapped).ToList();
            var triggered = triggers?.QueuedSince(queued) ?? [];
            if (made is not null || added.Any(a => a.Units.Count > 0) || tapped.Count > 0 || triggered.Count > 0 || retainRider)
                _activations.Add(new Activation(ability, made ?? ManaCost.Zero, added, tapped, triggered,
                    !libraries.SequenceEqual(LibrarySizes(payer)), before.Select(p => p.FinishDamage()).ToArray(), retainRider));
        }
    }

    private static List<ManaUnit> NewUnits(SeatState seat)
    {
        var old = seat.Pool.ToList();
        return seat.Player.ManaPool.Units.Where(u => !old.Remove(u)).ToList();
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
            else if (activation.RetainRider)
                kept.Add($"{name}: a triggered effect stays with its activation (CR 732.1).");
            else if (!activation.Ability.CostOnlyTaps)
                kept.Add($"{name}: its cost did more than tap, so it stays activated (CR 732.1).");
            else if (!activation.Added.All(a => Holds(a.Player, a.Units)))
                kept.Add($"{name}: its mana was spent on a mana ability that stays (CR 732.1).");
            else
            {
                foreach (var (player, units) in activation.Added) player.TakeBackMana(units);
                foreach (var undo in activation.UndoDamage) undo();
                foreach (var permanent in activation.Tapped)
                {
                    if (permanent.Zone == Zones.ZoneType.Battlefield) permanent.ReverseTap(); // CR 732.1: reversed, not untapped
                }
                _payer?.Game?.Services.Triggers.Withdraw(activation.Triggered);
            }
        }
        return _kept = kept;
    }

    private static bool Holds(Player player, IReadOnlyList<ManaUnit> units)
    {
        var pool = player.ManaPool.Units.ToList();
        return units.All(pool.Remove);
    }
}
