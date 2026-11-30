using System.Runtime.CompilerServices;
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
/// </summary>
/// <param name="Mana">Mana paid from the pool to activate it (a filter land's
/// {R/G}, a Signet's {1}); null when none.</param>
/// <param name="Life">Life paid to activate it (Mana Confluence, the horizon
/// lands), or lost to the damage it deals you (a painland); 0 when none.</param>
/// <param name="Other">Any other cost, as a note to show ("Removes a charge
/// counter"); null when none.</param>
public sealed record ManaAbilityCost(ManaCost? Mana = null, int Life = 0, string? Other = null)
{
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

    /// <summary>"Pay N life" (CR 119.4, 119.8).</summary>
    public static Action<Player> PayLife(int life) =>
        Declare(p => p.LoseLife(life), new ManaAbilityCost(Life: life));

    /// <summary>"[This] deals N damage to you" on activation (a painland,
    /// City of Brass): not a cost, but it loses life the same way, so auto-pay
    /// treats it like paying that much life (CR 120.3a).</summary>
    public static Action<Player> DealsDamage(int damage) =>
        Declare(p => p.LoseLife(damage), new ManaAbilityCost(Life: damage, Other: $"Deals {damage} damage to you"));

    /// <summary>"{N}" or "{A/B}" paid from the mana pool (CR 605.1, 107.4e).</summary>
    public static Action<Player> PayMana(ManaCost mana)
    {
        ArgumentNullException.ThrowIfNull(mana);
        return Declare(p => p.PayMana(mana), new ManaAbilityCost(Mana: mana));
    }

    /// <summary>Any other cost, with the note a player is shown.</summary>
    public static Action<Player> Other(string note, Action<Player> pay)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(note);
        ArgumentNullException.ThrowIfNull(pay);
        return Declare(pay, new ManaAbilityCost(Other: note));
    }

    /// <summary>A cost of several parts (mana and an exert, mana and a
    /// sacrifice), declared as <paramref name="cost"/> and paid by
    /// <paramref name="pay"/>.</summary>
    public static Action<Player> Declared(ManaAbilityCost cost, Action<Player> pay)
    {
        ArgumentNullException.ThrowIfNull(cost);
        ArgumentNullException.ThrowIfNull(pay);
        return Declare(pay, cost);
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
