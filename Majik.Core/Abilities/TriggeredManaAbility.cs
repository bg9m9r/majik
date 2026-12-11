using Majik.Core.CardData;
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
internal abstract class TriggeredManaAbility(object source, Player controller, bool expiresAtCleanup = false,
    SpendRestriction? restriction = null)
    : TriggeredAbility(source, controller, new EventTriggerCondition<ManaAbilityActivatedEvent>((_, _) => false),
        activeZones: source is ICard ? [ZoneType.Battlefield] : null)
{
    internal bool ExpiresAtCleanup { get; } = expiresAtCleanup;
    internal SpendRestriction? SpendRestriction { get; } = restriction;

    internal bool Active => IsActiveFace()
        && (ExpiresAtCleanup || Source is not ICard card || ActiveZones.Contains(card.Zone))
        && (Source is not Permanent p || !(p.ActiveEffects?.HasLostPrintedAbilities(p) ?? p.IsFaceDown));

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

internal sealed class TappedForManaAbility(object source, Player controller,
    Func<TriggeredManaAbility, ManaProduction, bool> matches,
    Func<TriggeredManaAbility, ManaProduction, IReadOnlyList<ManaCost>> outputs,
    Func<TriggeredManaAbility, ManaProduction, Player>? recipient = null,
    Func<TriggeredManaAbility, ManaProduction, Player>? chooser = null,
    SpendRestriction? restriction = null, ManaDuration duration = ManaDuration.Step,
    Func<TriggeredManaAbility, ManaProduction, bool>? rider = null, bool expiresAtCleanup = false)
    : TriggeredManaAbility(source, controller, expiresAtCleanup, restriction)
{
    internal ManaFiring? Match(ManaProduction production)
    {
        if (!matches(this, production)) return null;
        var options = outputs(this, production);
        if (options.Count == 0) return null;
        var player = recipient?.Invoke(this, production) ?? production.Player;
        return new ManaFiring(Controller, player, chooser?.Invoke(this, production) ?? player, Source as Card,
            Source is Card c ? c.Ref : default, options, SpendRestriction, duration,
            rider is null ? null : () => rider(this, production));
    }
}

// The chainable shape has no user-supplied predicate, output function or rider.
internal sealed class ManaAddedAbility(Card source, Player controller)
    : TriggeredManaAbility(source, controller)
{
    internal ManaColor? Chosen => ColorChoice.Of((Card)Source)?.Chosen;

    internal ManaFiring? Match(ManaAddedEvent added)
    {
        var color = Chosen;
        if (color is null || !added.FromLand || added.Player != Controller.Id || added.Mana[color.Value] == 0)
            return null;
        return new ManaFiring(Controller, Controller, Controller, (Card)Source, ((Card)Source).Ref,
            [ManaCost.OneOf(color.Value)], null, ManaDuration.Step, null);
    }
}

internal sealed record ManaProduction(Player Player, object? Source, ManaCost Mana, IManaAbility Ability);

// Only characteristics that the pool's mana-added trigger reads are captured.
internal sealed record ManaAddedEvent(Guid Player, ObjectRef Source, Guid? Controller, bool FromLand, ManaCounts Mana);

internal sealed record ManaFiring(Player Controller, Player Recipient, Player Chooser, Card? Card, ObjectRef Source,
    IReadOnlyList<ManaCost> Options, SpendRestriction? Restriction, ManaDuration Duration, Func<bool>? Rider)
{
    internal IReadOnlyList<ManaUnit> Units(ManaCost output) => ManaUnit.Of(output, Source, Duration, Restriction, null);
}
