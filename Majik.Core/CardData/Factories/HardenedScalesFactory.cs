using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Hardened Scales (Magic Origins, {G}).
///
/// Enchantment. Oracle text:
///   "If one or more +1/+1 counters would be put on a creature you
///    control, that many plus one +1/+1 counters are put on it instead."
///
/// ## Implementation
///
/// CR 614 replacement effect on counter-placement: one
/// <see cref="CounterAddIntent"/> replacement. It sees every +1/+1
/// placement, including the counters a creature enters with (CR 122.6,
/// <see cref="Majik.Core.Services.EntryCounters"/>: Walking Ballista,
/// modular, "enters with N +1/+1 counters"), and bumps the amount by 1 when
/// the target is a creature its controller controls (or enters under their
/// control, CR 614.12). CR 616.1c — multiple Hardened Scales each fire once
/// per intent, so two copies bump by +2 total. With another counter
/// replacement (Doubling Season) the affected permanent's controller orders
/// them (CR 616.1, #4425).
///
/// ## Caller integration
///
/// Callers wanting their +1/+1 counter placement to honour Hardened
/// Scales must route through <see cref="CountersService.Add"/> instead
/// of mutating <see cref="Permanent.Counters"/> directly. The new
/// helper pushes a <see cref="CounterAddIntent"/> through the supplied
/// <see cref="ReplacementBus"/> first, then commits the final amount
/// to the target. Existing direct <c>Counters.Add</c> call sites
/// (Champion of the Parish, Arcbound Ravager's modular self-bump,
/// etc.) are NOT yet routed — that retrofit is a follow-up. The ETB
/// pathway is wired automatically because <see cref="ZoneService"/>
/// already pumps every ETB through the bus.
///
/// ## Lifecycle
///
/// The replacements are gated on Hardened Scales sitting on the
/// battlefield via the <c>Applies</c> check (<see cref="Permanent.Zone"/>).
/// Registration happens once at <see cref="Create"/> time when a
/// <see cref="ReplacementBus"/> is supplied; the gating predicate
/// short-circuits while the enchantment is in any other zone, so
/// blink / bounce / destroy don't require explicit deregistration.
///
/// ## Deferred (v1 gaps)
///
/// - <b>Direct-add retrofit</b>: existing factories that call
///   <c>Counters.Add(CounterType.PlusOnePlusOne, n)</c> directly
///   (Champion of the Parish, Arcbound Ravager modular, Walking
///   Ballista activations, etc.) won't see Hardened Scales' bump
///   until they route through <see cref="CountersService.Add"/>.
///   Tracked as a separate cleanup PR.
/// </summary>
[CardName("Hardened Scales")]
public static class HardenedScalesFactory
{
    public const string CardName = "Hardened Scales";
    public const string PrintedManaCost = "{G}";

    /// <summary>
    /// Constructs a Hardened Scales with card identity only — no
    /// replacement registered. Suitable for shape / dispatcher tests.
    /// </summary>
    public static Enchantment Create(Player owner)
        => Create(owner, replacements: null);

    /// <summary>
    /// The real game's build (#3929): the counter replacements are registered
    /// with the game's replacement bus while Hardened Scales is on the
    /// battlefield (CR 611.3a) and unregistered as it leaves. Before this the
    /// deck build called <see cref="Create(Player)"/>, which registers
    /// nothing, so Hardened Scales did nothing in a game.
    /// </summary>
    public static Enchantment Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var card = Create(ctx.Owner, replacements: null);
        var bus = ctx.Services.Replacements;
        ctx.WhileOnBattlefield(card, () =>
        {
            var adding = new HardenedScalesAddReplacement(card);
            bus.Register<CounterAddIntent>(adding);
            return () => bus.Unregister<CounterAddIntent>(adding);
        });
        return card;
    }

    /// <summary>
    /// Constructs a Hardened Scales. When <paramref name="replacements"/>
    /// is supplied, a <see cref="HardenedScalesAddReplacement"/> is
    /// registered so the printed "+1 counter" bump fires on every
    /// <see cref="CounterAddIntent"/>: placements routed via
    /// <see cref="CountersService.Add"/> and entry counters (CR 122.6).
    /// </summary>
    internal static Enchantment Create(Player owner, ReplacementBus? replacements)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Enchantment(
            CardName,
            PrintedManaCost,
            supertypes: null,
            subtypes: null);
        card.SetOwner(owner);
        card.SetController(owner);

        if (replacements != null)
        {
            replacements.Register<CounterAddIntent>(new HardenedScalesAddReplacement(card));
        }

        return card;
    }
}

/// <summary>
/// CR 614 replacement: when a direct +1/+1 counter placement intent
/// would put one or more +1/+1 counters on a creature controlled by
/// Hardened Scales' controller, bump the count by 1.
/// </summary>
public sealed class HardenedScalesAddReplacement : IReplacementEffect<CounterAddIntent>, IReplacementSource
{
    ICard IReplacementSource.Source => _source;

    private readonly Enchantment _source;

    public HardenedScalesAddReplacement(Enchantment source)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
    }

    public bool OneShot => false;
    public object? Tag => this;

    public bool Applies(CounterAddIntent intent, IReadOnlyList<object> history)
    {
        if (_source.Zone != ZoneType.Battlefield) return false;
        if (intent.Type != CounterType.PlusOnePlusOne) return false;
        if (intent.Amount < 1) return false;
        if (intent.Target is not Creature) return false;
        // CR 122.6 / 614.12 — the controller it enters under, when entering.
        return ReferenceEquals(intent.TargetController, _source.Controller);
    }

    public CounterAddIntent? Replace(CounterAddIntent intent, IReadOnlyList<object> history) =>
        intent with { Amount = intent.Amount + 1 };
}
