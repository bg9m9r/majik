using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Tendo Ice Bridge (Champions of Kamigawa).
///
/// Land. Oracle text (Scryfall, verified 2026-06-02):
///   "This land enters with a charge counter on it.
///    {T}: Add {C}.
///    {T}, Remove a charge counter from this land: Add one mana of any
///    color."
///
/// A colour-fixing land with a single charge counter: it taps for {C}
/// indefinitely, but exactly once over its lifetime (one charge counter) it
/// can instead tap to filter into any one colour. Same charge-counter +
/// any-colour shape as <see cref="SphereOfTheSunsFactory"/>, plus an
/// unconditional <c>{T}: Add {C}</c> mana ability.
///
/// ## Implementation
///
/// #4050 — the counters it enters with are a replacement (CR 122.6, 614.1c)
/// that EntersWithCountersBinder registers from the oracle text: it enters
/// with them, and no player gets priority while it has none.
///
/// ## Enters with a charge counter (CR 122 / CR 614.1d)
///
/// #4050 — the counters it enters with are a replacement (CR 122.6, 614.1c)
/// that EntersWithCountersBinder registers from the oracle text: it enters
/// with them, and no player gets priority while it has none.
///
/// ## {T}, Remove a charge counter: Add one mana of any color (CR 605.1)
///
/// Five <see cref="ManaAbility"/> instances (one per WUBRG) — the same modal
/// colour shape as <see cref="SphereOfTheSunsFactory"/> / Chromatic Star; the
/// activator picks a colour by picking the matching ability slot, so no
/// separate colour prompt is needed (CR 605.1 — mana abilities don't use the
/// stack). The cost is {T} PLUS "remove a charge counter", so the standard
/// tap-as-cost overload is used (<c>tapsAsCost</c> defaults to true). Each
/// slot is gated on:
///   (1) the land is still on the battlefield, AND
///   (2) the land is untapped (the printed {T} cost), AND
///   (3) the land has at least one charge counter to remove
///       (CR 605.3a — the cost must be payable).
/// The <c>additionalCostPayer</c> removes one charge counter inline
/// (CR 121.5 / CR 602.1 — paid up front in the same atomic step as mana
/// production).
///
/// The colourless <c>{T}: Add {C}</c> ability (loaded from JSON) carries no
/// charge-counter cost, so it stays activatable for the land's whole life;
/// only the colour abilities consume the single charge counter.
/// </summary>
[CardName("Tendo Ice Bridge")]
public static class TendoIceBridgeFactory
{
    public const string CardName = "Tendo Ice Bridge";
    public const int EntersWithChargeCounters = 1;

    private static readonly CardDefinition Definition =
        CardDefinitionLoader.FromEmbeddedResource("tendo-ice-bridge");

    /// <summary>
    /// Construct Tendo Ice Bridge with no live trigger-manager wiring. The
    /// ETB "a charge counter" trigger is attached for shape observability; the
    /// {C} ability (from JSON) and five WUBRG colour abilities are attached.
    /// Suitable for shape / <see cref="NamedCardFactory"/> dispatch tests.
    /// </summary>
    public static Land Create(Player owner) => Create(owner, triggers: null);

    /// <summary>
    /// Construct Tendo Ice Bridge. When <paramref name="triggers"/> is
    /// supplied, the ETB "enters with a charge counter" trigger is registered
    /// so the centralised ETB event queues it automatically.
    /// </summary>
    public static Land Create(Player owner, TriggerManager? triggers)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var land = (Land)CardDefinitionFactory.Build(Definition, owner);
        Permanent abilitySource = land;

        // #4050 — "enters with a charge counter on it." is a replacement (CR 122.6, 614.1c), registered
        // from the oracle text by EntersWithCountersBinder: it enters with the
        // counters, no trigger, no window in which it has none.

        // ----------------------------------------------------------------
        // {T}, Remove a charge counter from this land: Add one mana of any
        // color. (CR 605.1 — mana ability; CR 605.3b — doesn't use the
        // stack.)
        //
        // Five ManaAbility instances (one per WUBRG) — same modal-colour
        // shape as Sphere of the Suns / Chromatic Star. The activation cost
        // is {T} PLUS "remove a charge counter", so the tap-as-cost overload
        // is used (tapsAsCost defaults to true — the engine taps in
        // ManaAbility.Activate). Each is gated on:
        //   (1) the land is still on the battlefield, AND
        //   (2) the land is untapped (so {T} is payable), AND
        //   (3) the land has at least one charge counter to remove
        //       (CR 605.3a — the cost must be payable).
        // The additionalCostPayer removes one charge counter inline.
        // ----------------------------------------------------------------
        foreach (var color in new[] { "W", "U", "B", "R", "G" })
        {
            land.AddAbility(new ManaAbility(
                source: land,
                controller: owner,
                manaGenerated: ManaCost.Parse(color),
                canActivateCheck: ManaRead.Cost(() => abilitySource.Zone == ZoneType.Battlefield
                                        && !abilitySource.IsTapped
                                        && abilitySource.Counters.Count(CounterType.Charge) > 0),
                additionalCostPayer: ManaAbilityCosts.RemovesCounter(CounterType.Charge, "Removes a charge counter", _ => RemoveOneChargeCounter(abilitySource))));
        }

        return land;
    }

    /// <summary>
    /// CR 121.5 / CR 602.1 — pay part of the colour ability's activation cost
    /// by removing one charge counter from the land. Defensive against an
    /// empty pool (the canActivateCheck gate makes that unreachable in
    /// practice).
    /// </summary>
    private static void RemoveOneChargeCounter(Permanent land)
    {
        if (land.Counters.Count(CounterType.Charge) <= 0) return;
        CountersService.Remove(land, CounterType.Charge, 1);
    }
}
