using System.Collections.Immutable;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Payments;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.Spells;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

using Majik.Core.Game.Proposals;

namespace Majik.Core.Game.Casting;

/// <summary>
/// CR 601.2i — the spell becomes cast: what modifies it as it is cast is put on
/// it, it is on the stack, and what triggers on casting or targeting triggers.
/// Nothing here can fail the cast.
/// </summary>
internal sealed class BecomeCast : ICastStage
{
    public string Rule => "601.2i";

    /// <summary>The dry run: a paid spell is cast; nothing refuses it.</summary>
    public DryStep<CastProposal> DryRun(CastProposal proposal, CastDryContext context) => proposal;

    public Task<CastProposal> RunAsync(CastProposal proposal, CastStageContext context, CancellationToken ct)
    {
        var (card, caster, definition, alternative) =
            (proposal.Card, proposal.Caster, proposal.Definition, proposal.Alternative);
        var additional = proposal.Additional;
        var targets = proposal.Targets;

        var chosen = new ChosenSpellParams(
            proposal.Modes.Count > 0 ? proposal.Modes[0] : (int?)null, proposal.X, targets, proposal.Plan,
            context.Game.AllPlayers,
            ModeIndexes: definition.IsMultiMode && proposal.Modes.Count > 0 ? proposal.Modes : null,
            AdditionalCostPayments: additional.Count > 0 ? additional : null,
            DamageDivision: proposal.Division,
            Caster: caster);
        // Built after the costs are paid: an effect coupled to a sacrifice
        // (Eldritch Evolution) reads what was paid.
        var effects = ApplySpliceRiders(definition.EffectFactory(chosen), additional, caster);

        // The zone change of a card cast from elsewhere than the hand (ProposeTheSpell).
        if (proposal.From != ZoneType.Hand)
        {
            context.Zones.MoveCard(card, card.Zone, ZoneType.Stack, controller: caster);
        }

        var spell = new Spells.Spell(card, caster,
            effects: AppendCleanupEffects(effects, card, caster, alternative, additional));
        // CR 601.2a — the spell keeps the id it was shown under while being cast.
        if (context.Stack.FindCast(card) is { } inProgress) spell.Id = inProgress.Id;

        // CR 707.10 — kept so a copy can be given new targets.
        if (definition.TargetRequests is { Count: > 0 } requests) spell.RetargetRequests = requests.ToArray();

        // CR 702.33 / 702.32a — a multikicker paid zero times leaves the spell un-kicked.
        var kicked = additional.OfType<KickerAdditionalCost>().Any()
            || additional.OfType<MultikickerAdditionalCost>().Any(m => m.Times > 0);
        StampSpellAndCardSentinels(
            spell, card, caster, alternative, proposal.Total!.ManaToPay, kicked, proposal.GiftRecipient, proposal.From);
        // CR 702.27a — buyback paid: to hand as it resolves (SpellStackExit).
        spell.ReturnToHandOnResolution = additional.OfType<BuybackAdditionalCost>().Any();

        // CR 115.7 / 608.2b — the announced targets are the spell's current
        // targets, and its effects are rebuilt when they change; a copy
        // (CR 707.10) rebuilds without the card's clean-ups.
        spell.SetCastTargets(targets, (slots, controller, forCopy) =>
        {
            var rebuilt = ApplySpliceRiders(
                definition.EffectFactory(chosen with { Targets = slots, Caster = controller }), additional, controller);
            return forCopy
                ? rebuilt
                : AppendCleanupEffects(rebuilt, card, caster, alternative, additional);
        });

        // CR 903.8 — a cast from the command zone counts once the spell is cast,
        // whether or not it then resolves. A reversed proposal never gets here.
        if (proposal.From == ZoneType.Command) caster.Game?.Commanders.NoteCastFromCommandZone(card, caster);

        // Hand over from the in-progress entry to the stack object (same id)
        // with nothing published in between.
        context.Stack.EndCast(card);
        context.Stack.Push(spell);
        context.Events.Publish(new SpellCastEvent(spell));
        PublishTargetsChosen(context.Events, spell, targets);

        if (card is Card concrete) concrete.ClearPendingCastTargets();

        // CR 601.3 — the per-turn ledgers of what has been cast.
        Majik.Core.Rules.CastingRestrictions.ConsumeAdditionalSpellAllowance(caster);
        Majik.Core.Rules.CastingRestrictions.RecordSpellCast(caster);
        if (!CurrentTypes.HasType(card, Cards.Types.CardType.Artifact))
        {
            Majik.Core.Rules.CastingRestrictions.RecordNonartifactSpellCast(caster);
        }

        return Task.FromResult(proposal with { Spell = spell });
    }

    /// <summary>
    /// CR 115.6 / 603.6c — broadcast a <see cref="TargetsChosenEvent"/> for the
    /// freshly-pushed <paramref name="spell"/> so "becomes the target of a
    /// spell" triggered abilities (Ward — CR 702.21e, Bonecrusher Giant, …)
    /// fire on the live cast path. The raw chosen objects (per-slot, CR 601.2c)
    /// are wrapped into <see cref="ITarget"/>s by runtime kind. No-op when the
    /// spell chose no targets (CR 115.6 — an untargeted spell never "becomes
    /// targeted").
    /// </summary>
    private static void PublishTargetsChosen(
        IEventBus events,
        Spells.Spell spell,
        IReadOnlyList<IReadOnlyList<object>> collectedTargets)
    {
        if (collectedTargets is null || collectedTargets.Count == 0) return;

        var targets = new List<Majik.Core.Targeting.ITarget>();
        foreach (var slot in collectedTargets)
        {
            if (slot is null) continue;
            foreach (var obj in slot)
            {
                var wrapped = WrapTarget(obj);
                if (wrapped != null) targets.Add(wrapped);
            }
        }

        if (targets.Count == 0) return;

        events.Publish(new TargetsChosenEvent(spell, targets));
    }

    /// <summary>
    /// Wrap a raw chosen-target object (CR 601.2c) into the engine's
    /// <see cref="Majik.Core.Targeting.Target"/> abstraction by runtime kind so
    /// the <see cref="TargetsChosenEvent"/> consumers (the becomes-targeted
    /// trigger predicates) can read <c>TargetType</c> + <c>TargetObject</c>.
    /// Returns null for an unrecognised shape (defensive — never block the cast).
    /// </summary>
    private static Majik.Core.Targeting.Target? WrapTarget(object obj) => Majik.Core.Targeting.Target.Wrap(obj);

    /// <summary>CR 702.46 — Splice onto Arcane: spliced riders' effects
    /// concatenate after the printed body in announcement order
    /// (CR 702.46b).</summary>
    private static IReadOnlyList<IEffect> ApplySpliceRiders(
        IReadOnlyList<IEffect> effects, IReadOnlyList<IAdditionalCost> mergedAdditional, Player caster)
    {
        var spliceRiders = mergedAdditional.OfType<SpliceOntoArcaneCost>().ToList();
        if (spliceRiders.Count == 0) return effects;
        var combined = effects.ToList();
        foreach (var rider in spliceRiders)
        {
            combined.AddRange(rider.BuildSplicedEffects(caster));
        }
        return combined;
    }

    /// <summary>CR 702.34b / 702.27c — append what a resolving spell does for the
    /// costs paid: the alternative cost's OnResolved and buyback's return. What
    /// was paid is not cleared here: it is gone when the card changes zones
    /// (CR 400.7, <see cref="ObjectState.CarryOver"/>).</summary>
    private static IReadOnlyList<IEffect> AppendCleanupEffects(
        IReadOnlyList<IEffect> effects,
        ICard card,
        Player caster,
        IAlternativeCost? alternativeCost,
        IReadOnlyList<IAdditionalCost> mergedAdditional)
    {
        IReadOnlyList<IEffect> finalEffects = effects;
        if (alternativeCost != null)
        {
            finalEffects = finalEffects.Append(Effect.WithContext(
                $"{alternativeCost.Description} cleanup",
                rc => alternativeCost.OnResolved(card, rc.YouOf(caster)))).ToList();
        }

        // CR 702.27c — Buyback. If the optional buyback additional cost was
        // paid, the spell returns to its owner's hand instead of the graveyard
        // as it resolves. Appended as the LAST printed-body effect so the
        // spell's own body resolves first, then the return-to-hand fires before
        // the engine's default stack → graveyard disposition.
        var buyback = mergedAdditional.OfType<BuybackAdditionalCost>().FirstOrDefault();
        if (buyback != null)
        {
            finalEffects = finalEffects.Append(Effect.WithContext(
                "Buyback — return spell to hand on resolve (CR 702.27c)",
                rc => buyback.ReturnOnResolve(rc.YouOf(caster)))).ToList();
        }

        return finalEffects;
    }

    /// <summary>CR 608.2 / 715.3d / 118 / 702.138b / 702.62d / 702.33b /
    /// 702.115 / 701.5b / 701.59 / 113.5 / 601.2 — stamp every per-cast
    /// sentinel on the resolving spell + (mirrored) on the underlying Card so
    /// stack-side and battlefield-side gates can read the same truth without
    /// the spell handle.</summary>
    private static void StampSpellAndCardSentinels(
        Spells.Spell spell,
        ICard card,
        Player caster,
        IAlternativeCost? alternativeCost,
        ManaCost totalCost,
        bool hasKickerPayment,
        Player? giftRecipient,
        ZoneType sourceZoneAtCast)
    {
        // CR 608.2 / CR 715.3d — alt-cost post-resolution zone override.
        if (alternativeCost?.PostResolutionZone is { } overrideZone)
        {
            spell.PostResolutionZoneOverride = overrideZone;
        }

        // CR 118 — "no mana was spent" sentinel (Roiling Vortex, Eidolon).
        spell.WasFreeCast = totalCost.IsZero;

        // CR 118.10 — total amount of mana spent to cast this spell (the mana
        // value of the resolved totalCost). WasFreeCast is exactly this being
        // zero. Stamp the magnitude on the spell handle AND mirror it onto the
        // card so "if {N} or more mana was spent to cast it" payoffs (Prompto
        // Argentum / Blazing Bomb / the Opus family) can read it off either
        // the watched SpellCastEvent's spell or a battlefield-resident card.
        var totalManaSpent = totalCost.TotalValue;
        spell.TotalManaSpentThisCast = totalManaSpent;
        if (card is Card concreteForTotalSpent)
        {
            concreteForTotalSpent.SetTotalManaSpentThisCast(totalManaSpent);
        }

        // CR 702.34a / 702.133a — flashback (and jump-start, which casts with a
        // FlashbackAlternativeCost) exiles the card on any exit from the stack.
        if (alternativeCost is FlashbackAlternativeCost)
        {
            spell.ExileWhenLeavesStack = true;
        }

        // CR 702.138b — Escape sentinel (Uro's "sacrifice unless escaped").
        if (alternativeCost is EscapeAlternativeCost)
        {
            spell.WasCastForEscape = true;
            if (card is Card concreteForEscape)
            {
                concreteForEscape.SetWasCastForEscape(true);
            }
        }

        // CR 702.62d / 702.62g — suspend cast sentinel.
        if (alternativeCost is CastFromExileAlternativeCost { IsSuspendCast: true })
        {
            spell.WasCastFromSuspend = true;
            if (card is Card concreteForSuspend)
            {
                concreteForSuspend.SetWasCastFromSuspend(true);
            }
        }

        // CR 702.33b / 702.32c — kicked posture mirror onto the resolving
        // spell. The kick count was already stamped on the underlying card by
        // the (Multi)Kicker cost's Pay; surface it on the spell handle too so a
        // scaling resolution (Everflowing Chalice) can read either reference.
        if (hasKickerPayment)
        {
            spell.WasKicked = true;
            if (card is Card concreteForKickCount && concreteForKickCount.TimesKicked > 0)
            {
                spell.TimesKicked = concreteForKickCount.TimesKicked;
            }
            else
            {
                // Plain Kicker (KickerAdditionalCost) stamps only the boolean;
                // a single kick = 1 (CR 702.33 — kicked at most once).
                spell.TimesKicked = 1;
            }
        }

        // CR 702.115 — Surge posture mirror onto the underlying card so
        // resolve-body branches (Reckless Bushwhacker) can read it even before
        // SurgeAlternativeCost.OnResolved fires.
        if (alternativeCost is SurgeAlternativeCost
            && card is Card concreteForSurge)
        {
            concreteForSurge.SetWasCastForSurge(true);
        }

        // CR 701.5b — Uncounterable keyword marker (card carries the ability).
        if (HasUncounterableMarker(card))
        {
            spell.CannotBeCountered = true;
        }

        // CR 701.5b / 106.4 — pay-time uncounterable rider (Boseiju, Who
        // Shelters All: "If that mana is spent on an instant or sorcery spell,
        // that spell can't be countered."). The mana ability's provenance
        // reaction stamped PendingCastUncounterable on the card when one of its
        // {C} units paid a pip on this (instant/sorcery) spell during the
        // CR 601.2h mana payment, which ran just before this spell object was
        // constructed. Copy the stamp onto the spell, then clear it so a later
        // non-cast battlefield entry (blink, copy) never reuses it.
        if (!spell.CannotBeCountered
            && card is Card concreteForUncounterable
            && concreteForUncounterable.PendingCastUncounterable)
        {
            spell.CannotBeCountered = true;
        }
        if (card is Card concreteToClearUncounterable)
        {
            concreteToClearUncounterable.ClearPendingCastUncounterable();
        }

        // CR 701.5b — one-shot "next spell can't be countered" rider from an
        // activated ability (e.g. Mistrise Village's {U}{T} activation). The
        // flag is consumed on the first cast so only that spell benefits.
        // ConsumeNextSpellUncounterableForTurn returns true exactly once per
        // activation and clears the entry; the OR preserves an existing stamp.
        if (!spell.CannotBeCountered
            && Majik.Core.Rules.CastingRestrictions.ConsumeNextSpellUncounterableForTurn(caster))
        {
            spell.CannotBeCountered = true;
        }

        // CR 701.5b — controller-scoped "spells you control can't be countered"
        // static (Destiny Spinner: creature + enchantment spells; the wider
        // can't-be-countered cluster). Scan the caster's battlefield for a live
        // UncounterableControllerStatic marker whose covered type set includes
        // one of this spell's card types. Battlefield gating is enforced here
        // (the marker only counts while its source permanent is on the caster's
        // battlefield, CR 603-style), so an LTB'd source contributes nothing.
        if (!spell.CannotBeCountered
            && CasterControlsUncounterableStaticFor(caster, card))
        {
            spell.CannotBeCountered = true;
        }

        // CR 701.59 — stamp Gift recipient + deliver the promised gift NOW
        // (v1 cast-time delivery — see IGiftClause xmldoc).
        if (giftRecipient != null && card is IGiftClause giftClauseForDelivery)
        {
            spell.GiftRecipient = giftRecipient;
            giftClauseForDelivery.DeliverTo(giftRecipient, spell);
        }

        // CR 113.5 / CR 400.7 — persistent "was cast" marker (survives Stack →
        // Battlefield for ETB triggers like The One Ring; cleared by
        // ZoneService on battlefield exit).
        if (card is Card concreteForCast)
        {
            concreteForCast.SetWasCast(true);
        }

        // CR 601.2 / CR 113.5 — strict "cast from hand" sentinel for ETB
        // intervening-if clauses (Bedlam Reveler).
        if (sourceZoneAtCast == ZoneType.Hand)
        {
            spell.WasCastFromHand = true;
            if (card is Card concreteForHandCast)
            {
                concreteForHandCast.SetWasCastFromHand(true);
            }
        }

        // CR 601.2 / CR 113.5 — strict "cast from library" sentinel for
        // ETB intervening-if clauses (Fblthp, the Lost's draw-2 rider).
        if (sourceZoneAtCast == ZoneType.Library)
        {
            spell.WasCastFromLibrary = true;
            if (card is Card concreteForLibraryCast)
            {
                concreteForLibraryCast.SetWasCastFromLibrary(true);
            }
        }

        // CR 601.2 / CR 113.5 — strict "cast from a graveyard" sentinel for
        // graveyard-cast punisher triggers (Ash Zealot's "whenever a player
        // casts a spell from a graveyard"). Flashback / Escape / Disturb and
        // any "you may cast this from your graveyard" permission all move the
        // card Graveyard → Stack, so this single source-zone check covers the
        // whole family. Read off the live spell at cast time (see
        // the publish of SpellCastEvent above), so no Card mirror is
        // needed — unlike the hand/library sentinels there is no
        // battlefield-side ETB consumer.
        if (sourceZoneAtCast == ZoneType.Graveyard)
        {
            spell.WasCastFromGraveyard = true;
        }
        // #3929 — and on the card, for "if you cast it from your graveyard"
        // enters triggers (Prized Amalgam): every cast restamps it.
        if (card is Card concreteForGraveyardCast)
        {
            concreteForGraveyardCast.SetWasCastFromGraveyard(sourceZoneAtCast == ZoneType.Graveyard);
        }
    }

    /// <summary>
    /// CR 701.5b helper — scan <paramref name="card"/>'s static abilities for
    /// a <see cref="KeywordAbility"/>("Uncounterable") marker. Matches the
    /// pattern used elsewhere in the engine for keyword discoverability
    /// (Annihilator, Indestructible, etc.) so future per-cast stamp sites
    /// (Vexing Shusher's "counter target spell that targets a green spell
    /// you control" trigger; deck-level riders) can reuse the same shape.
    /// Case-insensitive on the keyword string.
    /// </summary>
    private static bool HasUncounterableMarker(ICard card) =>
        card.Abilities
            .OfType<KeywordAbility>()
            .Any(k => string.Equals(k.Keyword, "Uncounterable", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// CR 701.5b helper — does <paramref name="caster"/> control a live
    /// <see cref="UncounterableControllerStatic"/> marker that covers one of
    /// the cast card's types? The marker is battlefield-gated: only permanents
    /// currently in the caster's Battlefield zone contribute, so a source that
    /// has since left the battlefield grants nothing. Mirrors
    /// <see cref="HasUncounterableMarker"/> (per-card self marker) but scans the
    /// controller's board rather than the spell itself, which is what makes
    /// "spells you control can't be countered" controller-scoped.
    /// </summary>
    private static bool CasterControlsUncounterableStaticFor(Player caster, ICard card)
    {
        var spellTypes = CurrentTypes.Types(card);
        foreach (var permanent in caster.Zones.Battlefield.GetCards())
        {
            foreach (var marker in permanent.Abilities.OfType<UncounterableControllerStatic>())
            {
                if (marker.Covers(spellTypes))
                {
                    return true;
                }
            }
        }
        return false;
    }
}
