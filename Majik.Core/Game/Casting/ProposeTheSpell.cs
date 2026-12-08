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
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.Game.Casting;

/// <summary>
/// CR 601.2a — "To propose the casting of a spell, a player first moves that
/// card from where it is to the stack." Whether the player may begin to cast it
/// (CR 601.3) is asked first, before anything moves.
/// <para>A card cast from the hand moves now. One cast from another zone is
/// shown on the stack from now but changes zone at CR 601.2i: its alternative
/// cost, its permissions and escape's "other cards" read the zone it is in
/// until it is paid for.</para>
/// </summary>
internal sealed class ProposeTheSpell : ICastStage
{
    public string Rule => "601.2a";

    public Task<CastProposal> RunAsync(CastProposal proposal, CastStageContext context, CancellationToken ct)
    {
        var (card, caster) = (proposal.Card, proposal.Caster);
        ValidateCastingPermissionAndAltCost(card, caster, context, proposal.Alternative);

        var from = card.Zone;
        var checkpoint = CastCheckpoint.Of(card);
        var triggers = caster.Game?.Services.Triggers;
        IReadOnlyList<ITriggeredAbility> fired = Array.Empty<ITriggeredAbility>();
        // Registered before the move, so the move's CardMovedEvent can name the
        // stack entry the card becomes.
        context.Stack.BeginCast(card, caster, context.NextId());
        context.Journal.Record(() =>
        {
            context.Stack.EndCast(card);
            var before = triggers?.PendingCount ?? 0;
            if (card.Zone == ZoneType.Stack) context.Zones.PutBackReversed(card, ZoneType.Stack, from, controller: caster);
            checkpoint.Reverse();
            // CR 732.1 — "No abilities trigger ... as a result of an undone action."
            triggers?.Withdraw(triggers.QueuedSince(before));
            triggers?.Withdraw(fired);
        });
        if (from == ZoneType.Hand)
        {
            var queued = triggers?.PendingCount ?? 0;
            context.Zones.MoveCard(card, from, ZoneType.Stack, controller: caster);
            fired = triggers?.QueuedSince(queued) ?? fired;
        }
        return Task.FromResult(proposal with { From = from });
    }

    /// <summary>CR 117.1 / 118.9 / 702.117a / 715.3 — sorcery-speed
    /// gate + alternative-cost legality + per-alt context predicates
    /// (Pitch / Surge / Adventure). Throws when any precondition fails.
    /// </summary>
    private static void ValidateCastingPermissionAndAltCost(
        ICard card, Player caster, CastStageContext context, IAlternativeCost? alternativeCost)
    {
        var ctx = context.Game;
        // CR 117.1 — sorcery-speed gating (skipped when the alternative cost
        // specifies its own casting permission, e.g. Flashback from graveyard).
        if (alternativeCost == null
            && ctx.CurrentPhase.HasValue
            && !CastingPermission.CanCast(card, caster, ctx.ActivePlayer,
                ctx.CurrentPhase.Value, context.Stack.IsEmpty, out var reason))
        {
            throw new InvalidOperationException($"Cannot cast {card.Name}: {reason}");
        }

        // CR 601.3 — SELF-imposed cast-timing restriction baked onto the card
        // ("Cast this spell only before the combat damage step." — Berserk).
        // The predicate is consulted against the live step regardless of the
        // alt-cost path (a self-timing clause restricts EVERY way the card is
        // cast, CR 601.3 — it is part of the card, not the cost). A context with
        // no known step (CurrentPhase null — some test / mulligan harnesses)
        // leaves the gate unenforced, matching the sorcery-speed gate's
        // HasValue guard above.
        if (card is Card cardWithTiming
            && cardWithTiming.CastTimingRestriction is { } timingAllows
            && ctx.CurrentPhase.HasValue
            && !timingAllows(ctx.CurrentPhase.Value))
        {
            throw new InvalidOperationException(
                $"Cannot cast {card.Name}: its cast-timing restriction does not "
                + $"allow casting during the {ctx.CurrentPhase.Value} step (CR 601.3).");
        }

        // CR 903.8 / 601.3 — from a command zone a player casts only their own
        // commander; no alternative cost gives that permission.
        if (card.Zone == ZoneType.Command
            && !Majik.Core.Rules.PlayPermissions.MayCastFromCommandZone(card, caster))
        {
            throw new InvalidOperationException(
                $"Cannot cast {card.Name}: only your own commander is cast from the command zone (CR 903.8).");
        }

        // CR 601.3e — cast-from-top-of-library authorization. A spell is being
        // cast from the library ONLY because a continuous effect granted that
        // permission (Mystic Forge, Bolas's Citadel, Conspicuous Snoop, the
        // Augur of Autumn Coven clause, Oracle of Mul Daya, …). Verify the live
        // grant authorizes THIS card BEFORE any zone mutation, so an arbitrary
        // library card can never be moved to the stack. This check applies even
        // when an alternative cost is supplied: Bolas's Citadel's pay-life-equal-
        // to-mana-value (CR 118.9) is the cast-from-top cost itself, so a
        // library-zone alt-cost cast must STILL be backed by a registered grant
        // — the alt cost does not grant zone permission on its own. Other
        // alt-cost casts (Suspend / Foretell) move the card from Exile, not the
        // library, so they never reach this branch.
        if (card.Zone == ZoneType.Library
            && !Majik.Core.Rules.LibraryTopPlayPermissions.MayCastTopCard(caster, card))
        {
            throw new InvalidOperationException(
                $"Cannot cast {card.Name}: no effect lets you cast it from the "
                + "top of your library (CR 601.3e).");
        }

        // Alternative cost legality check (CR 118.9 — zone restriction etc.).
        if (alternativeCost != null && !alternativeCost.CanCastFor(card, caster))
        {
            throw new InvalidOperationException(
                $"Cannot use alternative cost {alternativeCost.Description} for {card.Name}");
        }

        // CR 118.9 — Pitch alt-cost imposes an additional context check:
        // "If it's not your turn …". Force-of-Will-cycle spells embed this
        // timing predicate in the alt cost itself.
        if (alternativeCost is PitchAlternativeCost pitch
            && !pitch.IsLegalInContext(ctx.ActivePlayer))
        {
            throw new InvalidOperationException(
                $"Cannot cast {card.Name} via pitch: it is the caster's own turn (CR 118.9 timing gate).");
        }

        // CR 118.9 — a printed alternative cost's own turn condition ("If
        // it's not your turn", "If it's your turn").
        if (alternativeCost is PrintedAlternativeCost printed
            && !printed.IsLegalOnTurnOf(ctx.ActivePlayer, caster))
        {
            throw new InvalidOperationException(
                $"Cannot cast {card.Name}: {printed.Description} is not allowed on this turn (CR 118.9).");
        }

        // CR 702.115a — Surge alt-cost. Gated on "you or a teammate has
        // cast another spell this turn".
        if (alternativeCost is SurgeAlternativeCost surge
            && !surge.IsLegalInContext(caster))
        {
            throw new InvalidOperationException(
                $"Cannot cast {card.Name} via surge: caster has not cast another spell this turn (CR 702.115a).");
        }

        // CR 117.1 + CR 715.3b — Adventure alt-cost. A sorcery-typed
        // Adventure must be cast at sorcery speed.
        // The same for a split card's half (CR 709.3).
        if (alternativeCost is IFaceCastCost face
            && !face.IsLegalInContext(ctx.ActivePlayer, ctx.CurrentPhase, context.Stack.IsEmpty, caster))
        {
            throw new InvalidOperationException(alternativeCost is AdventureAlternativeCost
                ? $"Cannot cast {card.Name} as Adventure: sorcery-speed restriction (CR 117.1 / 715.3b)."
                : $"Cannot cast {face.FaceName}: a sorcery is cast only in its caster's main phase with an empty stack (CR 117.1 / 307.1).");
        }

        // CR 601.2a / 113.6 / 601.3 — from-zone cast-restriction enforcement.
        // This is the cast-from-zone-provenance-stamping seam: every cast path
        // (hand, flashback / jump-start / aftermath from the graveyard,
        // cascade / suspend's last counter / foretell from exile, Bolas's
        // Citadel from the top of the library) funnels through CastAsync, and
        // ValidateCastingPermissionAndAltCost runs BEFORE any zone move — so
        // card.Zone here is the spell's TRUE origin zone (CR 601.2a captures it
        // before "the player moves the spell from where it is to the stack").
        // Reading it live and enforcing the from-zone gates here is exactly the
        // provenance the ActionValidator's CheckCastZoneGates needs: previously
        // the validator's from-zone axis only fired for callers that hand-built
        // a CastSpellAction.FromZone, which no production caster did, so the
        // restriction no-opped on this axis in live games. These three gates
        // mirror ActionValidator.CheckCastZoneGates one-for-one.
        EnforceFromZoneRestrictions(card, caster);

        // CR 601.3 — "can't cast" effects (a named spell, Void Winnower, ...)
        // bind every way of casting: an offered cast, a command naming no
        // option, a free cast while an effect resolves (cascade, suspend).
        // The card reads as the spell being cast here (CR 601.3e). X is not
        // announced yet: one that could allow the spell lets it begin
        // (CR 601.3a); it is judged again once announced.
        if (Majik.Core.Rules.ActionValidator.WhyCantBeginToCast(card, caster, alternative: alternativeCost) is { } why)
        {
            throw new InvalidOperationException(why);
        }
    }

    /// <summary>
    /// CR 601.2a / 113.6 / 601.3 — reject a cast whose live origin zone
    /// (<see cref="ICard.Zone"/>, read before the CR 601.2a move to the stack)
    /// is blocked on the from-zone axis. Mirrors
    /// <see cref="Majik.Core.Rules.ActionValidator"/>'s
    /// <c>CheckCastZoneGates</c>:
    /// <list type="bullet">
    /// <item>card-baked restricted zones — CR 601.2a / 117.6 (Hogaak);</item>
    /// <item>cast-from-hand-only player restriction — CR 113.6 / 601.3
    ///       (Drannith Magistrate);</item>
    /// <item>global cast-from-zone block — CR 601.3 (Grafdigger's Cage).</item>
    /// </list>
    /// Throws before any zone move.
    /// </summary>
    private static void EnforceFromZoneRestrictions(ICard card, Player caster)
    {
        var fromZone = card.Zone;

        // CR 601.2a / 117.6 — card-baked restricted zones (Hogaak).
        if (card is Card concreteCard
            && concreteCard.RestrictedCastZones.Contains(fromZone))
        {
            throw new InvalidOperationException(
                $"Cannot cast {card.Name}: it can't be cast from {fromZone} (CR 601.2a).");
        }

        // CR 113.6 / 601.3 — cast-from-hand-only player restriction
        // (Drannith Magistrate: opponents can only cast from their hands).
        if (fromZone != ZoneType.Hand
            && Majik.Core.Rules.CastingRestrictions.MustCastFromHand(caster))
        {
            throw new InvalidOperationException(
                $"Cannot cast {card.Name}: {caster.Name} can't cast spells from {fromZone} "
                + "(CR 113.6 — cast-from-hand-only restriction).");
        }

        // CR 601.3 — global cast-from-zone block (Grafdigger's Cage).
        if (Majik.Core.Rules.CastingRestrictions.IsCastFromZoneGloballyBlocked(fromZone))
        {
            throw new InvalidOperationException(
                $"Cannot cast {card.Name}: players can't cast spells from {fromZone} "
                + "(CR 601.3 — global cast-from-zone block).");
        }
    }
}
