using Majik.Core.Decisions;
using Majik.Core.Abilities;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Spells;
using Majik.Core.Stack;
using Majik.Core.Targeting;

namespace Majik.Core.Services;

/// <summary>
/// Primitive for "copy a spell" effects (CR 707.10).
///
/// CR 706.10a — A copy of a spell is itself a spell, placed on the stack
/// above the original. CR 707.10 — mana isn't paid for a copy. The
/// controller of the copy may choose new targets (CR 707.10a "you may
/// choose new targets for the copy").
///
/// ## What this does (distinct copy stack object)
///
/// <see cref="PushCopyOfTopSpell"/> constructs a distinct, independent copy
/// <see cref="Spell"/> from an existing spell and <see cref="Majik.Core.Stack.Stack.Push">
/// pushes</see> it onto the stack as a new <see cref="IStackObject"/>
/// (CR 706.10a — placed above the original). The copy:
///   - is its own <see cref="IStackObject"/> with its own <see cref="Spell.Id"/>
///     (observable via <see cref="Majik.Core.Domain.DomainEvents.StackObjectAddedEvent"/>
///     and <see cref="Majik.Core.Stack.Stack.Count"/>);
///   - snapshots the original's copiable characteristics — it shares the
///     original's <see cref="ICard"/> (the card's printed characteristics are
///     the snapshot, CR 707.2) and copies its choices and targets
///     (CR 707.10), and is controlled by the copying effect's controller;
///   - has its OWN effects, built by the original cast's effect pipeline for
///     the copy's targets and controller (#4435): new targets are acted on
///     (CR 707.10c) and a target illegal as the copy resolves is skipped
///     (CR 608.2b);
///   - resolves FIRST (LIFO, on top), then CEASES TO EXIST without moving any
///     card to a zone (CR 707.10c / CR 110.5g — a copy on the stack ceases to
///     exist as a state-based action). <see cref="Majik.Core.Services.StackResolver"/>
///     reads <see cref="Spell.IsCopy"/> to skip the post-resolution zone move,
///     so the original card is left exactly where it was.
///
/// Binds the Galvanic Iteration / Doublecast / Howl of the Horde / Storm /
/// Pyromancer Ascension family. Snapcaster Mage / Bloodthirsty Adversary use
/// the separate cast-from-graveyard path (CR 702.34 flashback grant), not this
/// copier — they cast the real card, they don't copy a spell.
///
/// ## Choosing new targets for the copy (CR 707.10c)
/// Every copy source goes through <see cref="PushCopyAsync"/> (guarded by
/// <c>SpellCopyEffectsTests</c>): the copy's controller is asked, per target
/// position, for new targets from the live pool a cast would offer
/// (<see cref="TargetCollection"/>, including requests read from their
/// description); choosing none keeps that position when possible.
/// <see cref="PushCopyOfTopSpell"/> (no agent) keeps the targets and is for
/// tests only.
/// </summary>
public static class SpellCopier
{
    /// <summary>
    /// Construct a distinct copy of <paramref name="originalSpell"/> and push
    /// it onto <paramref name="stack"/> as a new <see cref="IStackObject"/>
    /// above the original (CR 706.10a / 707.10). The copy resolves first and
    /// then ceases to exist (CR 707.10c) — see class-level remarks.
    /// </summary>
    /// <param name="stack">The stack to push the copy onto (above the original).</param>
    /// <param name="originalSpell">
    /// The spell to copy. Must implement <see cref="ISpell"/>; non-spell
    /// stack objects (activated/triggered abilities) are silently ignored.
    /// </param>
    /// <param name="copyController">
    /// CR 707.10 — the controller of the copy is the player who controls the
    /// effect that created it. For Storm / Galvanic Iteration / Pyromancer
    /// Ascension that player IS the original spell's controller, so this
    /// defaults to <c>null</c> ⇒ the original's controller. For "copy target
    /// spell" effects (Twincast / Reverberate) the copier and the targeted
    /// spell's controller can differ — the caster passes themselves here.
    /// </param>
    public static void PushCopyOfTopSpell(
        Majik.Core.Stack.Stack stack,
        IStackObject originalSpell,
        Player? copyController = null)
    {
        ArgumentNullException.ThrowIfNull(stack);
        ArgumentNullException.ThrowIfNull(originalSpell);

        // Only spells can be copied here. (CR 707.10 is spell-copy; ability
        // copies route through a different surface.)
        if (originalSpell is not Spell spell) return;

        var copy = BuildCopy(spell, copyController);

        // Push as a new, distinct stack object above the original (CR 706.10a).
        // It is now the top of the stack and resolves first; what it targets
        // becomes the target of the copy (CR 707.10, 601.2c).
        OntoTheStack.PutSpellCopy(stack, copy, EventsOf(copy));
    }

    /// <summary>
    /// CR 707.10 / 706.10a + CR 707.10a — like <see cref="PushCopyOfTopSpell"/>,
    /// but the copier's controller MAY choose new targets for the copy. If the
    /// original spell carries retained per-slot <see cref="Players.Agents.TargetRequest"/>s
    /// (<see cref="Spell.RetargetRequests"/>) and
    /// <paramref name="decisions"/> + <paramref name="game"/> are supplied, the
    /// player is asked per position ("you may choose new targets for the copy").
    /// Falls back to verbatim reuse when there are no requests, nobody to ask, or
    /// no game context.
    /// </summary>
    public static async System.Threading.Tasks.ValueTask PushCopyOfTopSpellAsync(
        Majik.Core.Stack.Stack stack,
        IStackObject originalSpell,
        IDecisions? decisions,
        GameContext? game,
        Player? copyController = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(stack);
        ArgumentNullException.ThrowIfNull(originalSpell);

        if (originalSpell is not Spell spell) return;

        var copy = BuildCopy(spell, copyController);

        // CR 707.10a — "you may choose new targets for the copy". Only when the
        // original retained its per-slot requests and we have a live decision
        // surface; otherwise the copy keeps the original's targets verbatim.
        if (decisions is not null && game is not null && spell.RetargetRequests is { Count: > 0 })
            await new TargetChange(copy, game).ChooseAsync(copy.Controller, decisions, isCopy: true, ct)
                .ConfigureAwait(false);

        // CR 707.10c — put on the stack with the targets decided for it, which
        // become the copy's targets, kept or new (CR 601.2c).
        OntoTheStack.PutSpellCopy(stack, copy, EventsOf(copy));
    }

    // The bus of the game the copy is in (a simulated copy of the game has its own).
    private static Majik.Core.Events.IEventBus? EventsOf(Spell copy) => copy.Controller?.Game?.Services.EventBus;

    /// <summary>
    /// Build the distinct copy spell (CR 706.10a). It shares the original's
    /// physical card, retains the copied face's mana-value basis, rebuilds the
    /// cast effects for its targets, is controlled by the copying effect's controller (CR 707.10 —
    /// defaults to the original's controller), is flagged <see cref="Spell.IsCopy"/>
    /// so it ceases to exist on resolution instead of moving the shared card to
    /// a zone (CR 707.10c / 110.5g), and reuses the original's chosen targets
    /// (CR 707.10a — the caller may override them on the retarget path).
    /// </summary>
    private static Spell BuildCopy(Spell spell, Player? copyController)
    {
        var copy = new Spell(
            card: spell.Card,
            controller: copyController ?? spell.Controller,
            effects: spell.Effects)
        {
            IsCopy = true,
            ChosenX = spell.ChosenX,
            // CR 202.3b — a copy of a spell cast transformed has no mana cost: mana value 0,
            // while the spell itself counts its front face's.
            CopiedManaValueBasis = !spell.IsCopy && IsTransformed(spell.Card)
                ? ValueObjects.ManaCost.Zero
                : Rules.SpellManaValue.BasisOf(spell),
            CopiedAppearance = spell.CopiedAppearance ?? spell.Controller.Game?.ObserveCard?.Invoke(spell.Card, Zones.ZoneType.Stack),
            PermanentCopy = spell.IsCopy ? spell.PermanentCopy : (spell.Card is Cards.Permanent permanent
                && !Cards.CurrentTypes.HasType(permanent, Cards.Types.CardType.Instant)
                && !Cards.CurrentTypes.HasType(permanent, Cards.Types.CardType.Sorcery)
                ? Effects.CopyEffects.CopiableValuesOf(permanent) : null),
            SourceObject = spell.SourceObject,
            PaidObjects = spell.PaidObjects,
        };
        copy.CopyTargetsFrom(spell);
        return copy;
    }

    private static bool IsTransformed(Cards.ICard card) => card is Cards.Card
        { PrintedDefinition.Layout: Definitions.Layout.Transform, CastFace.Selection: Definitions.FaceSelection.Back };

    /// <summary>
    /// CR 707.10 / 707.10c — the one entry point for an effect that copies a
    /// spell while resolving (Twincast / Reverberate, storm, Galvanic
    /// Iteration, Doublecast, Pyromancer Ascension, Sea Gate Stormcaller,
    /// Leyline of Resonance, Mirrorpool …). The copy is controlled by
    /// <paramref name="copyController"/> (default: the original's controller),
    /// whose own seat (<see cref="ResolutionContext.DecisionsOf"/>) may choose new
    /// targets for it.
    /// </summary>
    public static System.Threading.Tasks.ValueTask PushCopyAsync(
        ResolutionContext rc,
        Majik.Core.Stack.Stack stack,
        IStackObject originalSpell,
        Player? copyController = null)
    {
        ArgumentNullException.ThrowIfNull(rc);
        var controller = copyController ?? (originalSpell as Spell)?.Controller;
        var decisions = controller is null ? null : rc.DecisionsOf(controller);
        return PushCopyOfTopSpellAsync(stack, originalSpell, decisions, rc.Game, copyController, rc.Ct);
    }

}
