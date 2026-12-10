using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Doubling Season (Ravnica, {4}{G}).
///
/// Enchantment. Oracle text:
///   "If an effect would create one or more tokens under your control,
///    it creates twice that many of those tokens instead.
///    If an effect would put one or more counters on a permanent you
///    control, it puts twice that many of those counters on that
///    permanent instead."
///
/// ## Implementation
///
/// Two independent CR 614 replacements:
///
/// 1. <b>Token half</b> — <see cref="TokenDoublerReplacement"/> gated
///    on controller-match. Identical wiring to Parallel Lives /
///    Anointed Procession; the three doublers stack multiplicatively
///    via CR 616.1c per-effect dedup.
/// 2. <b>Counter half</b> — a <see cref="CounterAmountReplacement{TIntent}"/>
///    over <see cref="CounterAddIntent"/> for permanents its controller
///    controls. Only counters an effect puts (CR 614.16): not a cost, not
///    damage. With another counter replacement the permanent's controller
///    orders them (CR 616.1).
///
/// ## Caller integration
///
/// Token creation must route through the bus-aware
/// <c>TokenFactory.CreateOnBattlefield(spec, controller, count, zones, replacements)</c>
/// overload; counter placement must route through
/// <see cref="Majik.Core.Services.CountersService.Add"/>.
///
/// ## Stacking examples
///
/// - Doubling Season alone, ship-1 token → 2 tokens.
/// - Doubling Season + Parallel Lives, ship-1 → 4 tokens (multiplicative).
/// - Doubling Season + Anointed Procession + Parallel Lives, ship-1
///   → 8 tokens (three independent fires, 1 → 2 → 4 → 8).
/// - Doubling Season alone, place 1 +1/+1 counter → 2 counters.
/// - Doubling Season + Hardened Scales, place 1 → 4 or 3 counters, as the
///   creature's controller chooses (CR 616.1).
/// </summary>
[CardName("Doubling Season")]
public static class DoublingSeasonFactory
{
    public const string CardName = "Doubling Season";
    public const string PrintedManaCost = "{4}{G}";

    public static Enchantment Create(Player owner)
        => Create(owner, replacements: null);

    /// <summary>The real game's build (#4006): the replacement effects of this permanent's static abilities are held on the game's bus while it is on the battlefield (CR 611.3a, 614).</summary>
    public static Enchantment Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return ctx.ReplacementsWhileOnBattlefield(bus => Create(ctx.Owner, bus));
    }

    internal static Enchantment Create(Player owner, ReplacementBus? replacements)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Enchantment(
            CardName,
            PrintedManaCost,
            supertypes: null,
            subtypes: null);
        Permanent abilitySource = card;
        card.SetOwner(owner);
        card.SetController(owner);

        if (replacements != null)
        {
            // Token half — CR 111.10 / "creates twice that many".
            replacements.Register<TokenCreationIntent>(new TokenDoublerReplacement(
                intent => abilitySource.Zone == ZoneType.Battlefield
                          && ReferenceEquals(intent.Controller, abilitySource.Controller ?? owner), source: card));

            // Counter half — CR 121.2 / "puts twice that many of those
            // counters on that permanent instead". Gated on the target's
            // controller (the permanent receiving the counters).
            replacements.Register<CounterAddIntent>(new ConditionalCounterAmountReplacement<CounterAddIntent>(
                card,
                CounterAmountChange.Twice,
                // CR 614.16 — "if an effect would put": not a cost or damage.
                // CR 122.6 / 614.12 — also the counters a permanent enters with.
                intent => intent.ByEffect
                          && intent.TargetOnBattlefield
                          && ReferenceEquals(intent.TargetController, abilitySource.Controller ?? owner)));
        }

        return card;
    }
}
