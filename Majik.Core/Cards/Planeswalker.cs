using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.Core.Cards;

/// <summary>
/// Represents a planeswalker card/permanent.
/// </summary>
public class Planeswalker : Permanent
{
    /// <summary>
    /// The starting loyalty of the planeswalker: its printed loyalty.
    /// </summary>
    public int StartingLoyalty { get; private set; }

    /// <summary>#3840 — set the printed loyalty (CR 306.5b) from the card
    /// data after a factory built the card with its own.</summary>
    internal void SetPrintedLoyalty(int loyalty)
    {
        if (loyalty < 0) throw new ArgumentException("Starting loyalty cannot be negative", nameof(loyalty));
        StartingLoyalty = loyalty;
    }

    /// <summary>
    /// CR 306.5a/c — on the battlefield, the number of loyalty counters on the
    /// planeswalker; anywhere else, its printed loyalty. It is put on as the
    /// planeswalker enters (CR 306.5b) by
    /// <see cref="Majik.Core.Services.EntryCounters"/>; there is no separate
    /// loyalty value to set.
    /// </summary>
    public int Loyalty => GetEffectiveLoyalty() ?? 0;

    internal override int? PrintedLoyalty => SelectedPrint is { } faces ? faces.Printed.FirstOrDefault()?.Loyalty : StartingLoyalty;

    private protected override bool HasOwnLoyaltyBody => true;

    public Planeswalker(string name, string manaCost, int startingLoyalty, IEnumerable<CardSupertype>? supertypes = null, IEnumerable<CardSubtype>? subtypes = null)
        : base(name, manaCost, new[] { CardType.Planeswalker }, supertypes, subtypes)
    {
        if (startingLoyalty < 0)
        {
            throw new ArgumentException("Starting loyalty cannot be negative", nameof(startingLoyalty));
        }

        StartingLoyalty = startingLoyalty;
    }

    /// <summary>Simulation copy constructor. Chains through
    /// <see cref="Permanent(Permanent)"/> for base + Permanent runtime state,
    /// the loyalty counters among them.
    /// </summary>
    protected Planeswalker(Planeswalker src) : base(src)
    {
        StartingLoyalty = src.StartingLoyalty;
    }

    /// <inheritdoc cref="Card.CloneForSim"/>
    internal override Card CloneForSim() => new Planeswalker(this);

    /// <summary>
    /// Add loyalty counters to the planeswalker.
    /// </summary>
    public void AddLoyalty(int amount)
    {
        if (amount < 0)
        {
            throw new ArgumentException("Loyalty amount cannot be negative", nameof(amount));
        }

        AddTransientLoyalty(amount);
    }

    /// <summary>
    /// Remove loyalty counters from the planeswalker.
    /// </summary>
    public void RemoveLoyalty(int amount)
    {
        if (amount < 0)
        {
            throw new ArgumentException("Loyalty removal amount cannot be negative", nameof(amount));
        }

        RemoveTransientLoyalty(amount);
    }

    /// <summary>
    /// CR 120.3c / 120.3e — damage marked on a planeswalker that is also a
    /// creature (Kaito, Bane of Nightmares on his controller's turn) is both:
    /// it removes that many loyalty counters and is marked on the creature.
    /// Only a creature body is marked this way (combat damage to a blocker or
    /// a blocked attacker, CR 510.2).
    /// </summary>
    public override void MarkDamage(int amount)
    {
        base.MarkDamage(amount);
        RemoveLoyalty(amount);
    }

    /// <summary>
    /// Check if the planeswalker is dead (0 loyalty).
    /// </summary>
    public bool IsDead()
    {
        return Loyalty <= 0;
    }
}
