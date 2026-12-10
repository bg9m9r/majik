using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Events;
using Majik.Core.Mana;
using Majik.Core.Players;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.Abilities;

/// <summary>CR 605.1b: a targetless trigger that can add mana. Registered
/// with the other triggers and resolved at the mana event (CR 605.4a).</summary>
internal sealed class TriggeredManaAbility(
    object source,
    Player controller,
    ManaTriggerEvent when,
    Func<TriggeredManaAbility, ManaProduction, bool> matches,
    Func<TriggeredManaAbility, ManaProduction, IReadOnlyList<ManaCost>> outputs,
    Func<TriggeredManaAbility, ManaProduction, Player>? recipient = null,
    Func<TriggeredManaAbility, ManaProduction, Player>? chooser = null,
    SpendRestriction? restriction = null,
    ManaDuration duration = ManaDuration.Step,
    Func<TriggeredManaAbility, ManaProduction, bool>? rider = null,
    bool expiresAtCleanup = false)
    : TriggeredAbility(source, controller, new EventTriggerCondition<ManaAbilityActivatedEvent>((_, _) => false),
        activeZones: source is ICard ? [ZoneType.Battlefield] : null)
{
    internal bool ExpiresAtCleanup { get; } = expiresAtCleanup;
    internal SpendRestriction? SpendRestriction { get; } = restriction;

    internal ManaFiring? Match(ManaProduction production)
    {
        if (when != production.Event || !IsActiveFace()
            || !ExpiresAtCleanup && Source is ICard card && !ActiveZones.Contains(card.Zone)
            || Source is Permanent p && (p.ActiveEffects?.HasLostPrintedAbilities(p) ?? p.IsFaceDown)
            || !matches(this, production)) return null;
        var options = outputs(this, production);
        if (options.Count == 0) return null;
        var player = recipient?.Invoke(this, production) ?? production.Player;
        return new ManaFiring(player, chooser?.Invoke(this, production) ?? player,
            Source as Card, Source is Card c ? c.Ref : default, options, SpendRestriction, duration,
            rider is null ? null : () => rider(this, production));
    }

    internal static bool AttachedLand(TriggeredManaAbility ability, ManaProduction production) =>
        ability.Source is Permanent aura && ReferenceEquals(aura.AttachedTo, production.Source)
        && production.Source is Permanent land && CurrentTypes.HasType(land, CardType.Land);

    internal static IReadOnlyList<ManaCost> OneOfProduced(ManaProduction production) =>
        ManaUnit.Of(production.Mana, default, ManaDuration.Step, null, null)
            .Select(u => u.Color).Distinct().Select(OneOfType).ToArray();

    internal static ManaCost OneOfType(ManaColor type) =>
        type == ManaColor.Colorless ? ManaCost.Parse("{C}") : ManaCost.OneOf(type);

    internal static IReadOnlyList<ManaCost> AnyColor { get; } =
        [ManaCost.Parse("G"), ManaCost.Parse("W"), ManaCost.Parse("U"), ManaCost.Parse("B"), ManaCost.Parse("R")];

    internal static IReadOnlyList<ManaCost> TwoOfAnyColors { get; } = AnyColor
        .SelectMany((first, index) => AnyColor.Skip(index).Select(first.Combine)).ToArray();
}

internal enum ManaTriggerEvent { Activated, Resolved, TappedForMana, Added }

internal sealed record ManaProduction(ManaTriggerEvent Event, Player Player, object? Source, ManaCost Mana, IManaAbility? Ability = null);

internal sealed record ManaFiring(Player Recipient, Player Chooser, Card? Card, ObjectRef Source,
    IReadOnlyList<ManaCost> Options, SpendRestriction? Restriction, ManaDuration Duration, Func<bool>? Rider)
{
    internal IReadOnlyList<ManaUnit> Units(ManaCost output) => ManaUnit.Of(output, Source, Duration, Restriction, null);
}
