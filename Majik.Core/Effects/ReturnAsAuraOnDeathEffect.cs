using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.Zones;

namespace Majik.Core.Effects;

/// <summary>
/// CR 614.12-ish bestow-on-death — the reusable engine primitive behind
/// "return-to-battlefield-as-an-Aura on dies" (Old-Growth Troll).
///
/// When a normally-creature permanent dies, this effect returns it to the
/// battlefield as an <b>Enchantment — Aura</b> attached to a host the
/// controller controls, and grants that host a set of abilities while the
/// Aura remains attached. It composes three pieces that already exist in the
/// engine:
///   1. <see cref="ZoneService"/> battlefield entry (CR 614 / 303.4) — the
///      returning object is a NEW object (CR 614.12), modelled here as a fresh
///      <see cref="Enchantment"/> Aura carrying the dead permanent's name;
///   2. the host-attachment rail (<see cref="Permanent.AttachTo"/>, CR 303.4f
///      — an Aura enters the battlefield already attached to its host);
///   3. the ability-granting rail (<see cref="Majik.Core.Effects.AbilityEffects"/> grant, CR 613.1f
///      — the granted abilities live on the host while the Aura is attached).
///
/// The enchant ability is part of the returning face. Rule 303.4f/g selects a
/// host through the zone service before the return is observable.
/// </summary>
public static class ReturnAsAuraOnDeathEffect
{
    /// <summary>
    /// Perform the return-as-Aura. Builds a fresh Enchantment — Aura named
    /// <paramref name="auraName"/> for the dead permanent's controller, picks
    /// a legal host as it enters under
    /// <paramref name="enchant"/>, puts the Aura onto the battlefield
    /// attached to that host (CR 303.4f), and registers a
    /// <see cref="Majik.Core.Effects.AbilityEffects"/> grant for each ability built by
    /// <paramref name="grantedAbilities"/> against the supplied
    /// <paramref name="continuousEffects"/> service.
    /// </summary>
    /// <returns>The materialised Aura, or <c>null</c> when no legal host was
    /// available (CR 303.4g) — in which case nothing entered.</returns>
    public static Enchantment? Apply(
        Permanent deadPermanent,
        string auraName,
        string auraManaCost,
        string enchant,
        IReadOnlyList<GrantedAbility> grantedAbilities,
        ContinuousEffectsService? continuousEffects,
        ZoneService? zones)
    {
        ArgumentNullException.ThrowIfNull(deadPermanent);
        ArgumentNullException.ThrowIfNull(auraName);
        ArgumentNullException.ThrowIfNull(enchant);
        ArgumentNullException.ThrowIfNull(grantedAbilities);

        var controller = deadPermanent.Controller ?? deadPermanent.Owner;
        if (controller == null)
        {
            return null;
        }

        // CR 614.12 — the returning object is a new object. Model it as a
        // fresh Enchantment — Aura carrying the dead permanent's name.
        var aura = new Enchantment(
            auraName,
            auraManaCost,
            supertypes: null,
            subtypes: new[] { CardSubtype.Aura });
        aura.SetOwner(deadPermanent.Owner ?? controller);
        aura.SetController(controller);

        aura.AddAbility(new KeywordAbility(enchant, aura, controller));
        // CR 613.1f — grant each ability to the host while the Aura is
        // attached. The selector follows the Aura's AttachedTo so the grant
        // tracks re-attachment and drops when the Aura leaves play.
        if (continuousEffects != null)
        {
            foreach (var ability in grantedAbilities)
            {
                aura.AddBattlefieldRegistration(() =>
                {
                    var grant = AbilityEffects.AttachedHas(aura, ability);
                    continuousEffects.Register(grant);
                    grant.Sync();
                    return () => continuousEffects.Unregister(grant);
                });
            }
        }

        ZoneService.PutNewObjectOntoBattlefield(aura, controller, zones);
        return aura.Zone == ZoneType.Battlefield ? aura : null;
    }
}
