using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Portable Hole (Adventures in the Forgotten Realms,
/// {W}).
///
/// Artifact. Oracle text (verified against Scryfall):
///   "When this artifact enters, exile target nonland permanent an opponent
///    controls with mana value 2 or less until this artifact leaves the
///    battlefield."
///
/// The same exile-on-ETB / return-on-LTB "Oblivion Ring" template as
/// <see cref="BanishingLightFactory"/> (and Conclave Tribunal / Skyclave
/// Apparition), built on the same per-source closure that captures the exiled
/// card between the two triggered abilities. Portable Hole narrows the target
/// to an opponent's nonland permanent with mana value 2 or less (CR 202.3) and
/// is a {W} Artifact rather than an enchantment.
///
/// ## Implemented (v1)
/// - <b>Artifact {W}</b>. Owner / controller wired.
/// - <b>ETB triggered ability</b> (CR 603.6a / CR 701.21):
///   <list type="bullet">
///     <item>Single 1..1 "target nonland permanent an opponent controls with
///       mana value 2 or less" <see cref="TargetRequest"/>.</item>
///     <item>On resolve: CR 608.2b legality re-check (still on the battlefield,
///       still nonland, controlled by an opponent of the Portable Hole
///       controller, mana value ≤ 2). If legal, exile via raw zone move. A
///       reference to the exiled card AND its owner is captured in a
///       per-Portable-Hole closure shared with the LTB ability.</item>
///   </list>
/// - <b>The return</b> (CR 610.3): <see cref="Majik.Core.Primitives.ExileUntilSourceLeaves"/>
///   returns the card at once when Portable Hole leaves the battlefield; nothing is
///   exiled if Portable Hole has left before its ability resolves (CR 610.3c).
///
/// ## Deferred (v1 gaps)
/// - <b>Legality prompt</b>: CR 601.2c target selection is supplied by the
///   caller via <see cref="TriggeredAbility.SetChosenTargets"/>; the agent
///   prompt is driven by the shared targeting subsystem on the production
///   resolution path.
/// </summary>
[CardName("Portable Hole")]
public static class PortableHoleFactory
{
    public const string CardName = "Portable Hole";
    public const string PrintedManaCost = "{W}";

    /// <summary>The printed "mana value 2 or less" cap (CR 202.3).</summary>
    public const int MaxTargetManaValue = 2;

    /// <summary>
    /// Construct Portable Hole with no runtime services. Both triggered
    /// abilities are attached to the card shape; neither is registered with a
    /// <see cref="TriggerManager"/>. Suitable for shape / dispatcher tests.
    /// </summary>
    public static Artifact Create(Player owner) =>
        Create(owner, eventBus: null, triggers: null);

    /// <summary>
    /// Construct Portable Hole with optional runtime services. When
    /// <paramref name="triggers"/> is supplied, both ETB and LTB abilities are
    /// registered so the bus drives them via <see cref="CardMovedEvent"/>.
    /// </summary>
    public static Artifact Create(
        Player owner,
        IEventBus? eventBus,
        TriggerManager? triggers)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Artifact(
            CardName,
            PrintedManaCost,
            supertypes: null,
            subtypes: null);
        card.SetOwner(owner);
        card.SetController(owner);

        // #4120 — "exile … until this leaves the battlefield": the shared
        // mechanism exiles only while Portable Hole is still the object its ability
        // triggered for (CR 610.3c, 400.7) and returns the card at once when
        // it leaves (CR 610.3).
        var until = ExileUntilSourceLeaves.For(card, owner, triggers);

        // ----------------------------------------------------------------
        // ETB triggered ability — CR 603.6a / CR 701.21.
        //   "When this artifact enters, exile target nonland permanent an
        //    opponent controls with mana value 2 or less until this artifact
        //    leaves the battlefield."
        // ----------------------------------------------------------------
        TriggeredAbility? etbTrigger = null;
        var etbCondition = Triggers.OnEnterBattlefieldSelf(card);

        var etbEffect = new Effect(
            $"{card.Name}: exile target nonland permanent an opponent controls with mv ≤ 2 (CR 701.21)",
            () =>
            {
                // CR 610.3c — "exile … until this leaves the battlefield": if it
                // has already left, nothing is exiled.
                if (card.Zone != ZoneType.Battlefield) return;
                if (etbTrigger == null) return;
                var chosen = etbTrigger.ChosenTargets;
                if (chosen.Count == 0 || chosen[0].Count == 0) return;

                if (chosen[0][0] is not Permanent target) return;

                // CR 608.2b — illegal-on-resolution checks.
                if (target.Zone != ZoneType.Battlefield) return;
                if (target.HasType(CardType.Land)) return;
                // CR 109.5 — must be an opponent's permanent at resolution.
                if (ReferenceEquals(target.Controller, card.Controller ?? owner)) return;
                // CR 202.3 — printed "mana value 2 or less" cap.
                if (target.ManaCostValue.TotalValue > MaxTargetManaValue) return;

                // CR 701.21 — exile until Portable Hole leaves.
                until.Exile(etbTrigger, target);
            });

        etbTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: etbCondition,
            effects: new IEffect[] { etbEffect },
            interveningIf: null,
            activeZones: new[] { ZoneType.Battlefield },
            targetRequests: new[]
            {
                new TargetRequest(
                    Description: "target nonland permanent an opponent controls with mana value 2 or less",
                    MinTargets: 1,
                    MaxTargets: 1,
                    LegalCandidates: Array.Empty<object>(),
                    Intent: BotIntent.Removal),
            });

        card.AddAbility(etbTrigger);
        triggers?.RegisterTriggeredAbility(etbTrigger);

        return card;
    }
}
