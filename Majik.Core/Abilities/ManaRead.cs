using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Payments;
using Majik.Core.ValueObjects;

namespace Majik.Core.Abilities;

/// <summary>A CR 605 read shared by live activation and the ordered payment projection.</summary>
internal enum ManaReadFrom { Battlefield, SourceCounters, FixedChoice }

internal sealed class ManaRead<T>(ManaReadFrom from, Func<ManaPaymentState?, T> evaluate)
{
    internal ManaReadFrom From { get; } = from;
    internal T Live() => evaluate(null);
    internal T In(ManaPaymentState state) => evaluate(state);
}

internal static class ManaRead
{
    // The transition already checks the declared tap, object, counter, life and mana costs.
    private sealed record CostCondition(Func<bool> Check)
    {
        internal bool Live() => Check();
    }

    internal static Func<bool> Cost(Func<bool> check) => new CostCondition(check).Live;
    internal static bool IsCost(Func<bool>? check) => check is null || check.Target is CostCondition;

    internal static Func<T> Battlefield<T>(Permanent source, Func<IEnumerable<ICard>, T> evaluate) =>
        new ManaRead<T>(ManaReadFrom.Battlefield, state =>
        {
            // A preview of a card outside the battlefield uses its owner. In
            // play, read the current controller, including after a control change.
            var controller = source.Controller ?? (source.Zone == Zones.ZoneType.Battlefield ? null : source.Owner);
            var cards = controller?.Zones.Battlefield.GetCards() ?? [];
            return evaluate(state == null ? cards : cards.Where(c => !state.Unavailable.Contains(c)));
        }).Live;

    internal static Func<bool> ControlsSubtype(Permanent source, params CardSubtype[] types) =>
        Battlefield(source, cards => cards.Any(card => types.Any(type => CurrentTypes.HasSubtype(card, type))));

    internal static Func<T> Counters<T>(Permanent source, CounterType kind, Func<int, T> evaluate) =>
        new ManaRead<T>(ManaReadFrom.SourceCounters, state => evaluate(source.Counters.Count(kind)
            + (state?.CounterChanges.GetValueOrDefault((source, kind)) ?? 0))).Live;

    internal static Func<T> FixedChoice<T>(Func<T> choice) =>
        new ManaRead<T>(ManaReadFrom.FixedChoice, _ => choice()).Live;
}
