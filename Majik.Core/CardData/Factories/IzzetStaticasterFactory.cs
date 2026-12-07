using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Players;
using Majik.Core.Players.Agents;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Izzet Staticaster (Return to Ravnica,
/// Creature — Human Wizard {1}{U}{R} 0/3).
///
/// Oracle text:
///   "Flash
///    {T}: Izzet Staticaster deals 1 damage to target creature and each
///    other creature with the same name as that creature."
///
/// ## Implemented (v1)
/// - 0/3 Human Wizard with mana cost {1}{U}{R}, owner/controller assigned.
/// - <b>Flash</b> (CR 702.8) — <see cref="KeywordAbility"/> marker.
///   <c>TimingRules.CanCastAtInstantSpeed</c> consumes this marker.
/// - <b>Activated ability {T}</b>: tap cost via
///   <see cref="AdditionalCost.Tap"/>. Declares a 1..1
///   <see cref="TargetRequest"/> for "target creature". On resolution:
///   <ol>
///     <li>Deal 1 damage to the chosen target creature.</li>
///     <li>Iterate ALL creatures reachable via
///         <paramref name="allCreaturesResolver"/> and deal 1 damage to
///         each creature whose EFFECTIVE name equals the target's effective
///         name, excluding the already-damaged target ("each OTHER creature
///         with the same name" — CR 109.2 exact string match).</li>
///   </ol>
///   "Same name" = <c>creature.GetEffectiveName() == target.GetEffectiveName()</c>
///   (CR 707.2 — reads the copy-effect Layer-1 name slot so a clone of the
///   target counts; exact string match, case-sensitive).
///   Damage is dispatched via <c>Creature.TakeDamage(1)</c>.
///
/// ## Overloads
/// - <see cref="Create(Player)"/> — single-arg dispatcher path. Attaches the
///   tap ability to the card for shape tests / <see cref="NamedCardFactory"/>
///   dispatch. The name-sweep body is a no-op (no
///   <paramref name="allCreaturesResolver"/> wired) — only the primary
///   target takes damage.
/// - <see cref="Create(Player, Func{IReadOnlyList{Creature}})"/> — fully-
///   wired overload. Supplies the name-sweep iterator so all creatures on
///   all battlefields with the same name as the chosen target also take 1
///   damage.
///
/// ## Deferred (v1 gaps)
/// - <b>Agent prompt for target legality</b>: the ActionValidator does not
///   filter candidates to creatures only at activation time; the resolution-
///   time guard catches non-creature picks (CR 608.2b).
/// - <b>Indestructible / damage prevention</b>: damage routing goes through
///   <c>TakeDamage</c> directly (same as other ping effects). Prevention
///   replacement effects (CR 615) are not wired at this call site.
/// </summary>
[CardName("Izzet Staticaster")]
public static class IzzetStaticasterFactory
{
    public const string CardName = "Izzet Staticaster";

    /// <summary>
    /// Construct Izzet Staticaster with no cross-creature name-sweep.
    /// The activated ability damages the chosen target only — suitable for
    /// shape / dispatcher tests.
    /// </summary>
    public static Creature Create(Player owner) =>
        Create(owner, allCreaturesResolver: null);

    /// <summary>
    /// Construct a fully-wired Izzet Staticaster. When
    /// <paramref name="allCreaturesResolver"/> is non-null, the activated
    /// ability iterates every creature it returns and deals 1 damage to
    /// each whose name matches the chosen target's name (excluding the
    /// target itself — "each OTHER creature" per the oracle text).
    /// </summary>
    public static Creature Create(
        Player owner,
        Func<IReadOnlyList<Creature>>? allCreaturesResolver)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            name: CardName,
            manaCost: "{1}{U}{R}",
            power: 0,
            toughness: 3,
            subtypes: new[] { CardSubtype.Human, CardSubtype.Wizard });

        card.SetOwner(owner);
        card.SetController(owner);

        // ----------------------------------------------------------------
        // Flash — CR 702.8. Allows casting at instant speed.
        // TimingRules.CanCastAtInstantSpeed checks for this keyword.
        // ----------------------------------------------------------------
        card.AddAbility(new KeywordAbility("Flash", card, owner));

        // ----------------------------------------------------------------
        // {T}: Izzet Staticaster deals 1 damage to target creature and each
        // other creature with the same name as that creature.
        //
        // CR 602 — activated ability. Tap cost expressed via AdditionalCost.Tap.
        // CR 602.2b — TargetRequest declares the target at activation time.
        // Resolution reads ChosenTargets[0][0] for the primary target.
        //
        // RE-SOURCE-SAFE (agatha-bespoke-migration-remaining-audit-grep-tail):
        // the effect reads its chosen target off the live
        // ResolutionContext.ChosenTargets rather than capturing the authoring
        // ActivatedAbility instance, falling back to the ability's own
        // ChosenTargets only on the context-less legacy sync path
        // (ResolutionContext.Legacy). The {T} tap cost re-homes via
        // AdditionalCost.RebindSource (Stage 1). The same-name sweep is a
        // game-global resolver — independent of the ability's source — so the
        // damage is correct whether the original Staticaster or a rebound
        // bearer (Agatha's Soul Cauldron group-grant; CR 707.2 / 613.1f) is
        // dealing it. The damage's source per CR 119.3 is the live
        // ResolutionContext.Source (the new bearer after a RebindTo). Marked
        // RebindSafe so Agatha may RebindTo it.
        // ----------------------------------------------------------------
        ActivatedAbility? pingAbility = null;

        var pingEffect = new Effect(
            "Izzet Staticaster: 1 damage to target creature and each other creature with the same name",
            ctx =>
            {
                // Prefer the live context's chosen targets; fall back to the
                // ability's own captured targets on the legacy sync path.
                var chosenTargets = ctx.ChosenTargets.Count > 0
                    ? ctx.ChosenTargets
                    : pingAbility?.ChosenTargets;
                if (chosenTargets == null
                    || chosenTargets.Count == 0
                    || chosenTargets[0].Count == 0)
                {
                    return ValueTask.CompletedTask;
                }

                if (chosenTargets[0][0] is not Permanent targetCreature || !targetCreature.IsEffectivelyCreature())
                {
                    return ValueTask.CompletedTask;
                }

                // Deal 1 damage to the primary target.
                Majik.Core.Primitives.Fx.DealDamage(targetCreature, 1);

                // CR 608.2b — "each other creature with the same name":
                // iterate every reachable creature; skip the primary target
                // (already damaged) and any creature whose name doesn't match.
                if (allCreaturesResolver == null) return ValueTask.CompletedTask;

                // CR 707.2 — "same name" reads the EFFECTIVE name so a clone of
                // the target (copy effect overwrites the Layer-1 name slot) is
                // counted, not just printed-name twins.
                var targetName = targetCreature.GetEffectiveName();
                var allCreatures = allCreaturesResolver();
                foreach (var other in allCreatures)
                {
                    if (ReferenceEquals(other, targetCreature)) continue;
                    if (other.GetEffectiveName() != targetName) continue;
                    Majik.Core.Primitives.Fx.DealDamage(other, 1);
                }

                return ValueTask.CompletedTask;
            });

        pingAbility = new ActivatedAbility(
            source: card,
            controller: owner,
            costs: new ICost[] { AdditionalCost.Tap(card) },
            effects: new IEffect[] { pingEffect },
            rebindSafe: true,
            targetRequests: new[]
            {
                new TargetRequest(
                    Description: "target creature",
                    MinTargets: 1,
                    MaxTargets: 1,
                    LegalCandidates: Array.Empty<object>()),
            });

        card.AddAbility(pingAbility);

        return card;
    }
}
