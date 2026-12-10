using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Vizier of Remedies (Amonkhet, {1}{W}).
///
/// Creature — Human Cleric 2/1. Oracle text:
///   "If one or more -1/-1 counters would be put on a creature you control,
///    that many -1/-1 counters minus one are put on it instead."
///
/// ## Implementation
///
/// <see cref="VizierOfRemediesReplacement"/>, a
/// <see cref="CounterAmountReplacement{TIntent}"/> (CR 614.1a): one fewer,
/// never below zero. It sees every placement offered to the replacement bus:
/// counters a creature enters with (<see cref="Majik.Core.Services.EntryCounters"/>)
/// and counters put on one already there
/// (<see cref="Majik.Core.Services.CountersService.Add"/>: abilities, costs,
/// persist, wither and infect damage). With Devoted Druid, its one-counter
/// untap cost puts none, so it untaps as often as its controller likes.
/// </summary>
[CardName("Vizier of Remedies")]
public static class VizierOfRemediesFactory
{
    public const string CardName = "Vizier of Remedies";
    public const string PrintedManaCost = "{1}{W}";
    public const int Power = 2;
    public const int Toughness = 1;

    /// <summary>
    /// Construct Vizier of Remedies with no replacement-bus wiring.
    /// Suitable for dispatcher / structural tests. The static
    /// replacement is NOT registered.
    /// </summary>
    public static Creature Create(Player owner) => Create(owner, replacements: null);

    /// <summary>The real game's build (#4006): the replacement effects of this permanent's static abilities are held on the game's bus while it is on the battlefield (CR 611.3a, 614).</summary>
    public static Creature Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return ctx.ReplacementsWhileOnBattlefield(bus => Create(ctx.Owner, bus));
    }

    /// <summary>
    /// Construct Vizier of Remedies with optional replacement-bus
    /// wiring. When <paramref name="replacements"/> is supplied, a
    /// <see cref="VizierOfRemediesReplacement"/> is registered so the
    /// printed "one fewer -1/-1 counter" replacement fires on every matching
    /// <see cref="CounterAddIntent"/> routed via
    /// <see cref="Majik.Core.Services.CountersService.Add"/>.
    /// </summary>
    internal static Creature Create(Player owner, ReplacementBus? replacements)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            name: CardName,
            manaCost: PrintedManaCost,
            power: Power,
            toughness: Toughness,
            subtypes: new[] { CardSubtype.Human, CardSubtype.Cleric });

        card.SetOwner(owner);
        card.SetController(owner);

        if (replacements != null)
        {
            replacements.Register<CounterAddIntent>(new VizierOfRemediesReplacement(card));
        }

        return card;
    }
}

/// <summary>
/// CR 614.1a: "If one or more -1/-1 counters would be put on a creature you
/// control, that many -1/-1 counters minus one are put on it instead."
/// </summary>
public sealed class VizierOfRemediesReplacement : CounterAmountReplacement<CounterAddIntent>
{
    private readonly Permanent _source;

    public VizierOfRemediesReplacement(Permanent source)
        : base(source, CounterAmountChange.MinusOne)
    {
        _source = source;
    }

    protected override bool Covers(CounterAddIntent intent) =>
        intent.Type == CounterType.MinusOneMinusOne
        && intent.Target.IsEffectivelyCreature()
        // CR 122.6 / 614.12 — the controller it enters under, when entering.
        && ReferenceEquals(intent.TargetController, _source.Controller);
}
