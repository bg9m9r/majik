using System.Runtime.CompilerServices;
using Majik.Core.Costs;
using Majik.Core.Counters;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.Core.Abilities;

/// <summary>
/// #4023 / #3949 — what a mana ability costs beyond tapping its source
/// (CR 605.1, 602.2b): mana, life, or something else (a counter, energy,
/// tapping another permanent). Sacrifice and discard keep their own flags
/// (<see cref="IManaAbility.CostSacrificesOrDiscards"/>).
/// <para>Declared through <see cref="ManaAbilityCosts"/>, which returns the
/// payer the ability runs: the declaration and the payment are one object,
/// so they cannot disagree. The mana prompt's list, auto-pay, payment and
/// the cast offer all read it.</para>
/// <para>#4492 — the declared <paramref name="Mana"/> and
/// <paramref name="Energy"/> are paid by the <see cref="ManaAbility"/>
/// itself, never by its payer: they are the costs that can be refused, so
/// they are paid first and a refusal aborts the activation with nothing
/// changed (CR 601.2h, 602.2b, 732.1).</para>
/// </summary>
/// <param name="Mana">Mana paid from the pool to activate it (a filter land's
/// {R/G}, a Signet's {1}); null when none.</param>
/// <param name="Life">Life paid to activate it (Mana Confluence, the horizon
/// lands), or lost to the damage it deals you (a painland); 0 when none.</param>
/// <param name="Other">Any other cost, as a note to show ("Removes a charge
/// counter"); null when none.</param>
/// <param name="DamageToController">Damage the ability's source deals its
/// controller when it is activated (a painland's "This land deals 1 damage to
/// you"); 0 when none. The ability deals it through the damage funnel with
/// itself as the source (CR 120.3, 605.3), so prevention and replacement
/// apply; <paramref name="Life"/> carries the same amount for auto-pay.</param>
/// <param name="Energy">Energy paid to activate it (Aether Hub); 0 when none.</param>
/// <param name="OnlyTaps">What it costs beyond tapping the source is tapping
/// other permanents (Springleaf Drum), so it can be taken back (CR 732.1).</param>
public sealed record ManaAbilityCost(ManaCost? Mana = null, int Life = 0, string? Other = null, int DamageToController = 0, int Energy = 0,
    bool OnlyTaps = false)
{
    internal ICost? Component { get; init; }
    internal CounterType? PlacedCounter { get; init; }
    internal CounterType? RemovedCounter { get; init; }
    internal bool SacrificesWhenEmpty { get; init; }
    internal bool Opaque { get; init; }

    /// <summary>What using the ability costs beyond tapping, to show as it is.</summary>
    public string Note => Other is not null ? Other
        : Mana is not null ? $"Costs {Mana.ToBraceString()} from your mana pool"
        : Life > 0 ? $"Pays {Life} life"
        : "";
}

/// <summary>
/// The payers for mana abilities with a cost beyond tapping, each carrying its
/// declaration (<see cref="ManaAbilityCost"/>). A
/// <see cref="ManaAbility"/> built with one of these reads its
/// <see cref="ManaAbility.ExtraCost"/> from it.
/// </summary>
public static class ManaAbilityCosts
{
    private static readonly ConditionalWeakTable<Action<Player>, ManaAbilityCost> Declarations = new();

    /// <summary>
    /// CR 701.21: "Sacrifice this" in a mana ability (Treasure, Lotus Petal), through the one
    /// cost-sacrifice helper. Whoever activates the ability settles the returns it causes before
    /// the mana is made (<see cref="Services.ManaAbilityActivator"/>, CR 610.3). Does nothing to a
    /// permanent that has already left.
    /// </summary>
    internal static void SacrificeSource(Cards.Permanent source)
    {
        if (source.Zone != Zones.ZoneType.Battlefield) return;
        if ((source.Controller ?? source.Owner) is not { } controller) return;
        SacrificeCostHelper.Sacrifice(controller, source, source);
    }

    /// <summary>"Pay N life" (CR 119.4, 119.8).</summary>
    public static Action<Player> PayLife(int life) =>
        Declare(p => Primitives.Fx.PayLife(p, life), new ManaAbilityCost(Life: life));

    /// <summary>"[This] deals N damage to you" on activation (a painland,
    /// City of Brass). It is damage, not life paid: the
    /// <see cref="ManaAbility"/> deals it through
    /// <see cref="Majik.Core.Effects.DamageFunnel"/> with its source, so
    /// Worship, prevention and redirection apply (CR 120.3a, 615). The payer
    /// does nothing itself; only the ability knows the source. Auto-pay
    /// prices it like paying that much life.</summary>
    public static Action<Player> DealsDamage(int damage) =>
        Declare(_ => ArgumentOutOfRangeException.ThrowIfNegative(damage), new ManaAbilityCost(Life: damage, Other: $"Deals {damage} damage to you", DamageToController: damage));

    /// <summary>"{N}" or "{A/B}" paid from the mana pool (CR 605.1, 107.4e).
    /// The payer does nothing itself: the <see cref="ManaAbility"/> pays the
    /// declared mana and stops if it is refused (#4492).</summary>
    public static Action<Player> PayMana(ManaCost mana)
    {
        ArgumentNullException.ThrowIfNull(mana);
        // Captures `mana`: one delegate, and so one declaration, per ability.
        return Declare(_ => ArgumentNullException.ThrowIfNull(mana), new ManaAbilityCost(Mana: mana));
    }

    /// <summary>"Pay {E}" (CR 107.14), paid by the <see cref="ManaAbility"/>
    /// like a mana cost.</summary>
    public static Action<Player> PayEnergy(int energy)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(energy);
        return Declare(_ => ArgumentOutOfRangeException.ThrowIfNegativeOrZero(energy),
            new ManaAbilityCost(Other: $"Pays {string.Concat(Enumerable.Repeat("{E}", energy))}", Energy: energy));
    }

    /// <summary>Any other cost, with the note a player is shown.</summary>
    public static Action<Player> Other(string note, Action<Player> pay)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(note);
        ArgumentNullException.ThrowIfNull(pay);
        return Declare(pay, new ManaAbilityCost(Other: note) { Opaque = true });
    }

    /// <summary>A cost of several parts (mana and an exert, mana and a
    /// sacrifice), declared as <paramref name="cost"/>. The ability pays its
    /// mana and energy; <paramref name="pay"/> does the other parts, once
    /// those are paid.</summary>
    public static Action<Player> Declared(ManaAbilityCost cost, Action<Player> pay)
    {
        ArgumentNullException.ThrowIfNull(cost);
        ArgumentNullException.ThrowIfNull(pay);
        return Declare(pay, DeclaredFor(pay) is { Component: { } component }
            ? cost with { Component = component }
            : cost with { Opaque = true });
    }

    /// <summary>A mana ability's additional effect, with no extra activation cost.</summary>
    internal static Action<Player> WithEffect(string note, Action<Player> effect) =>
        Declare(effect, new ManaAbilityCost(Other: note));

    /// <summary>A counter placed on the source as an activation cost.</summary>
    internal static Action<Player> PlacesCounter(CounterType counter, string note, Action<Player> pay) =>
        Declare(pay, new ManaAbilityCost(Other: note) { PlacedCounter = counter });

    /// <summary>A counter removed from the source each time the ability is used.</summary>
    internal static Action<Player> RemovesCounter(CounterType counter, string note, Action<Player> pay,
        bool sacrificesWhenEmpty = false) =>
        Declare(pay, new ManaAbilityCost(Other: note) { RemovedCounter = counter, SacrificesWhenEmpty = sacrificesWhenEmpty });

    private static Action<Player> DeclareComponent(ICost cost, Action<Player> pay) =>
        Declare(pay, new ManaAbilityCost { Component = cost });

    /// <summary>The payer of a part of a mana ability's cost that is a cost of
    /// its own: a sacrifice, tapping other permanents (CR 605.3a, 601.2h).
    /// Paid through <see cref="Payments.Payment"/>, as every cost is.</summary>
    /// <exception cref="InvalidOperationException">It cannot be paid.</exception>
    public static Action<Player> Pays(Costs.ICost cost)
    {
        ArgumentNullException.ThrowIfNull(cost);
        return DeclareComponent(cost, player => PayComponent(cost, player, Mana.ManaSpendContext.None));
    }

    internal static void PayComponent(ICost cost, Player player, Mana.ManaSpendContext spend)
    {
        var receipt = Payments.Payment.PayFromPool(
            Payments.TotalCost.Of([cost], player, spend), Payments.PaymentContext.For(player));
        if (!receipt.Paid) throw new InvalidOperationException(receipt.Failure);
    }

    /// <summary>The declaration <paramref name="payer"/> carries; null for a
    /// payer built without one.</summary>
    public static ManaAbilityCost? DeclaredFor(Action<Player>? payer) =>
        payer is not null && Declarations.TryGetValue(payer, out var cost) ? cost : null;

    /// <summary>
    /// Whether a payment that picks sources (auto-pay, named sources, the cast
    /// offer, the prompt's list) may use <paramref name="ability"/>. An ability
    /// that costs mana is activated on its own, its cost paid from the pool
    /// (ActivateManaAbility), and its mana then pays from the pool: counting
    /// its output as a source would count the mana it consumes twice (#3949).
    /// </summary>
    public static bool UsableAsSource(IManaAbility ability) => ability.ExtraCost?.Mana is null;

    /// <summary>The life <paramref name="ability"/> costs; 0 when none.</summary>
    public static int LifeCost(IManaAbility ability) => ability.ExtraCost?.Life ?? 0;

    /// <summary>#4148 — a simulated copy's payer declares what the live one declared.</summary>
    internal static void CarryOver(Action<Player> original, Action<Player> copy)
    {
        if (Declarations.TryGetValue(original, out var cost)) Declarations.AddOrUpdate(copy, cost);
    }

    private static Action<Player> Declare(Action<Player> pay, ManaAbilityCost cost)
    {
        Declarations.AddOrUpdate(pay, cost);
        return pay;
    }
}
