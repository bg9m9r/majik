using Majik.Core.Abilities;
using Majik.Core.Domain.Exceptions;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Game;
using Majik.Core.Mana;
using Majik.Core.ValueObjects;

namespace Majik.Core.Services;

/// <summary>
/// Service for activating mana abilities.
/// Mana abilities don't use the stack and can be activated during mana payment (Rule 605).
/// </summary>
public class ManaAbilityActivator
{
    private readonly IEventBus? _eventBus;
    private readonly TriggerManager? _triggers;

    public ManaAbilityActivator(IEventBus? eventBus = null) : this(eventBus, null) { }

    internal ManaAbilityActivator(IEventBus? eventBus, TriggerManager? triggers)
    {
        _eventBus = eventBus;
        _triggers = triggers;
    }

    /// <summary>
    /// Activate a mana ability and add the generated mana to the player's mana pool.
    /// </summary>
    public ManaCost ActivateManaAbility(IManaAbility ability, Player player)
    {
        Validate(ability, player);
        var (mana, firings) = ProduceBase(ability, player, _eventBus, _triggers);
        TriggeredMana.ResolveNow(firings);
        return mana;
    }

    internal async ValueTask<ManaCost> ActivateManaAbilityAsync(IManaAbility ability, Player player,
        GameContext? view = null, CancellationToken ct = default)
    {
        Validate(ability, player);
        return await ProduceAsync(ability, player, _eventBus, view: view, ct: ct).ConfigureAwait(false);
    }

    private static void Validate(IManaAbility ability, Player player)
    {
        if (ability == null)
        {
            throw new ArgumentNullException(nameof(ability));
        }

        if (player == null)
        {
            throw new ArgumentNullException(nameof(player));
        }

        if (ability.Controller != player)
        {
            throw new InvalidPlayerActionException("Player does not control this mana ability");
        }

        if (!ability.CanActivate())
        {
            throw new InvalidPlayerActionException("Cannot activate mana ability");
        }
    }

    /// <summary>
    /// CR 605 — the one place a mana ability produces mana, for a player's own
    /// activation (above) and for a payment that taps the source
    /// (ManaPaymentResolver): activate it (tap / pay its cost), add exactly
    /// the mana it produced to <paramref name="player"/>'s pool, then publish
    /// <see cref="ManaAbilityActivatedEvent"/> carrying that mana.
    /// <para>CR 106.3, 106.6 — each unit added carries its source (the
    /// ability's), the ability's spend restriction (Ancient Ziggurat: "spend
    /// this mana only to cast a creature spell") and its rider (Arena of
    /// Glory's exert haste), however the ability was activated
    /// (<see cref="UnitsOf"/>).</para>
    /// <para>The event is the only bus-visible signal of a mana ability (it
    /// doesn't use the stack, CR 605.3): "whenever a player taps X for mana"
    /// ordinary triggers such as Manabarbs key on it.</para>
    /// </summary>
    internal static async ValueTask<ManaCost> ProduceAsync(IManaAbility ability, Player player, IEventBus? eventBus,
        IReadOnlyList<ManaSelection>? selections = null, GameContext? view = null, CancellationToken ct = default,
        Action? retain = null, IReadOnlyList<ManaUnit>? activationPayment = null)
    {
        var choices = selections is null ? null : new Queue<ManaSelection>(selections);
        var source = ManaUnit.SourceOf(ability);
        var snow = ManaUnit.IsSnowSource(ability);
        var produced = ability.ActivateWithPayment(activationPayment);
        if (player.Game is { } game)
            await game.Services.Triggers.DrainReturnsAsync(ct: ct).ConfigureAwait(false);
        var (mana, firings) = Deposit(ability, player, eventBus, null, choices, source, snow, produced);
        await TriggeredMana.ResolveAsync(firings, choices, view, ct, player, retain).ConfigureAwait(false);
        return mana;
    }

    private static (ManaCost Mana, IReadOnlyList<ManaFiring> Firings) ProduceBase(
        IManaAbility ability, Player player, IEventBus? eventBus, TriggerManager? triggers = null,
        IReadOnlyList<ManaUnit>? activationPayment = null, Queue<ManaSelection>? choices = null)
    {
        // A sacrifice cost moves the source to a new zone object. The unit
        // belongs to the object whose ability was activated (CR 106.3, 400.7).
        var source = ManaUnit.SourceOf(ability);
        var snow = ManaUnit.IsSnowSource(ability);
        return Deposit(ability, player, eventBus, triggers, choices, source, snow, ability.ActivateWithPayment(activationPayment));
    }

    private static (ManaCost Mana, IReadOnlyList<ManaFiring> Firings) Deposit(
        IManaAbility ability, Player player, IEventBus? eventBus, TriggerManager? triggers,
        Queue<ManaSelection>? choices, Cards.ObjectRef source, bool snow, ManaCost produced)
    {
        var mana = Effects.DampingSphereCappedManaAbility.ApplyReplacement(ability, produced);
        var orders = ManaEventGraph.Outcomes(player, ability.Source, mana);
        var order = ManaEventGraph.ChooseOrder(player, orders, choices, source, false);
        mana = ManaEventGraph.Commit(player, ability.Source, orders[order]);
        player.DepositMana(mana, source, ManaDuration.Step, ability.SpendRestriction, ability.Rider, snow);
        var firings = TriggeredMana.ForProduction(ability, player, mana, triggers);
        eventBus?.Publish(new ManaAbilityActivatedEvent(ability, player, mana));
        return (mana, firings);
    }

    /// <summary>The units <paramref name="ability"/> added when it produced
    /// <paramref name="produced"/> (<see cref="ProduceAsync"/>): what a reversed
    /// activation takes back (CR 732.1).</summary>
    internal static IReadOnlyList<Majik.Core.Mana.ManaUnit> UnitsOf(IManaAbility ability, ManaCost produced)
    {
        return ManaUnit.Of(produced, ManaUnit.SourceOf(ability), ManaDuration.Step, ability.SpendRestriction, ability.Rider,
            ManaUnit.IsSnowSource(ability));
    }

    /// <summary>
    /// Check if a mana ability can be activated.
    /// </summary>
    public bool CanActivateManaAbility(IManaAbility ability, Player player)
    {
        if (ability == null || player == null)
        {
            return false;
        }

        if (ability.Controller != player)
        {
            return false;
        }

        return ability.CanActivate();
    }
}
