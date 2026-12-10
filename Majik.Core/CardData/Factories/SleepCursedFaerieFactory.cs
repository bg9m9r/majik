using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Sleep-Cursed Faerie (Wilds of Eldraine, {U}).
///
/// Creature — Faerie Wizard 3/3. Oracle text (Scryfall, verified 2026-06-14):
///   "Flying, ward {2}
///    This creature enters tapped with three stun counters on it. (If it would
///    become untapped, remove a stun counter from it instead.)
///    {1}{U}: Untap this creature."
///
/// #4050 — the counters it enters with are a replacement (CR 122.6, 614.1c)
/// that EntersWithCountersBinder registers from the oracle text: it enters
/// with them, and no player gets priority while it has none.
///
/// ## Implemented (v1)
/// - <b>3/3 Creature — Faerie Wizard, {U}</b>, owner / controller wired.
/// - <b>Flying (CR 702.9) + Ward {2} (CR 702.21)</b> attached as
///   <see cref="KeywordAbility"/> markers (the NamedCardFactory path does not
///   run the KeywordBinder, so attach inline — same wiring as
///   <see cref="KappaCannoneerFactory"/>'s Ward marker). Ward's
///   battlefield-attached counter trigger is not yet a primitive; the marker is
///   structural-only, matching Kappa Cannoneer's posture.
/// - #4050 — the counters it enters with are a replacement (CR 122.6, 614.1c)
///   that EntersWithCountersBinder registers from the oracle text: it enters
///   with them, and no player gets priority while it has none.
/// - <b>{1}{U} activated ability (CR 602): "Untap this creature."</b> Its
///   effect routes through <see cref="StunAwareUntap"/>: per CR 122.1g a stun
///   counter is a replacement for ANY untap event (not just the untap step), so
///   if the Faerie has a stun counter the activation removes one stun counter
///   instead of untapping. Once the stun counters are gone the activation
///   untaps normally. This is the card's whole point — pay {1}{U} repeatedly to
///   burn through the three stun counters faster than the once-per-turn untap
///   step would.
///
/// ## Deferred (v1 gaps)
/// - <b>Ward {2} trigger wiring</b>: same deferral as Kappa Cannoneer — the
///   marker is attached but the spell/ability-targeting consultation that taxes
///   an opponent {2} is not yet plumbed onto a battlefield trigger primitive.
/// </summary>
[CardName("Sleep-Cursed Faerie")]
public static class SleepCursedFaerieFactory
{
    public const string CardName = "Sleep-Cursed Faerie";
    public const string Slug = "sleep-cursed-faerie";
    public const string ActivatedManaCost = "{1}{U}";

    /// <summary>CR 702.21 — printed Ward cost: {2}.</summary>
    public const string WardCost = "{2}";

    /// <summary>The Faerie enters with this many stun counters (CR 122.1g).</summary>
    public const int StunCountersOnEntry = 3;

    private const string FlyingKeyword = "Flying";
    private const string WardKeyword = "Ward";

    private static readonly CardDefinition Definition =
        CardDefinitionLoader.FromEmbeddedResource(Slug);

    /// <summary>
    /// Construct Sleep-Cursed Faerie owned and controlled by
    /// #4050 — the counters it enters with are a replacement (CR 122.6,
    /// 614.1c) that EntersWithCountersBinder registers from the oracle text:
    /// it enters with them, and no player gets priority while it has none.
    /// </summary>
    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = (Creature)CardDefinitionFactory.Build(Definition, owner);

        // CR 702.9 (Flying) + CR 702.21 (Ward {2}) keyword markers.
        card.AddAbility(new KeywordAbility(FlyingKeyword, card, owner));
        card.AddAbility(new KeywordAbility(WardKeyword, card, owner));

        // #4050 — "enters tapped with three stun counters" is a replacement
        // (CR 122.6, 614.1c), registered from the oracle text by
        // EntersTappedBinder and EntersWithCountersBinder: it enters tapped with
        // the counters, no trigger.

        // {1}{U} activated ability (CR 602) — "Untap this creature."
        card.AddAbility(BuildUntapAbility(card, owner));

        return card;
    }

    // --- {1}{U}: Untap this creature ---------------------------------------

    private static ActivatedAbility BuildUntapAbility(Permanent card, Player owner)
    {
        var untapEffect = new Effect(
            "Sleep-Cursed Faerie — untap this creature",
            () => StunAwareUntap(card));

        return new ActivatedAbility(
            source: card,
            controller: owner,
            costs: new ICost[] { new ManaCostCost(ActivatedManaCost) },
            effects: new IEffect[] { untapEffect });
    }

    /// <summary>
    /// CR 122.1g — a stun counter is a replacement for ANY untap event, not
    /// only the untap step. So "Untap this creature" first consults the stun
    /// counters: if the Faerie has at least one, remove a single stun counter
    /// instead of untapping (it stays tapped); only once they are all gone does
    /// the activation actually untap it. Mirrors the replacement applied in
    /// <c>TurnDriver.UntapStep</c> so the activated untap and the untap-step
    /// untap behave identically.
    /// </summary>
    private static void StunAwareUntap(Permanent card)
    {
        if (card.Zone != ZoneType.Battlefield) return;

        if (card.Counters.Count(CounterType.Stun) > 0)
        {
            CountersService.Remove(card, CounterType.Stun, 1);
            return;
        }

        // Untap() throws when already untapped — guard the no-op case.
        Majik.Core.Primitives.Fx.Untap(card);
    }
}
