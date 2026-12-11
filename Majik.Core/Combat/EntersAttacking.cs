using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.Services;
using Majik.Core.StateMachine;
using Majik.Core.Tokens;
using Majik.Core.Zones;

namespace Majik.Core.Combat;

/// <summary>
/// #4431 — the one way a permanent is put onto the battlefield attacking (CR
/// 508.4) or blocking (CR 509.4). Every card that says so goes through here:
/// the creature joins the game's own combat
/// (<see cref="CombatState"/>, which <see cref="CombatFlow"/> reads for
/// blocks and damage), so it can be blocked, deals combat damage and is an
/// attacking creature for other abilities.
/// <list type="bullet">
/// <item>It was never declared: no <see cref="CreatureAttacksEvent"/>, and
/// attack restrictions, requirements and costs do not apply (CR 508.4, 508.4c).</item>
/// <item>Its controller chooses the player or planeswalker it attacks, unless
/// the effect says what it attacks (CR 508.4): any defending player's, in a
/// game of more than two (CR 802.2a). The engine has no attackable battles
/// yet.</item>
/// <item>"Tapped" is a status it enters with, not a tap (CR 110.5b). A card
/// that says only "attacking" (Brimaz) leaves it untapped.</item>
/// <item>With no combat, under a player who is not attacking, or against a
/// defender that is gone, it enters but is not attacking (CR 506.3b, 508.4a-b).</item>
/// <item>It leaves combat with everything else (CR 506.4, 511.3).</item>
/// </list>
/// </summary>
public static class EntersAttacking
{
    /// <summary>Create <paramref name="count"/> tokens under
    /// <paramref name="controller"/> that are attacking (CR 111.1, 508.4).
    /// Token-creation replacements apply, and every token made attacks.</summary>
    /// <param name="against">"… attacking that player or a planeswalker they
    /// control": the controller chooses among that player's only.</param>
    public static async ValueTask<IReadOnlyList<Creature>> CreateTokensAsync(
        ResolutionContext ctx,
        Player controller,
        TokenFactory.TokenSpec spec,
        int count = 1,
        bool tapped = true,
        Player? against = null)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(controller);
        ArgumentNullException.ThrowIfNull(spec);

        var tokens = TokenFactory.CreateOnBattlefield(
            spec, controller, count, ResolvingGame.Zones(ctx, null), ResolvingGame.Replacements(ctx),
            entersTapped: tapped);
        foreach (var token in tokens)
            await JoinAsync(ctx, token, against, defender: null).ConfigureAwait(false);
        return tokens;
    }

    /// <summary>Put a card onto the battlefield attacking: a return from a
    /// graveyard (Phoenix Chick) or ninjutsu (CR 702.49c).
    /// <paramref name="move"/> performs the zone change.</summary>
    /// <param name="defender">The player or planeswalker the effect says it
    /// attacks; null leaves the choice to its controller.</param>
    public static async ValueTask PutAsync(
        ResolutionContext ctx,
        Permanent permanent,
        Action move,
        bool tapped = true,
        object? defender = null)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(permanent);
        ArgumentNullException.ThrowIfNull(move);

        if (tapped) ZoneService.MoveEnteringTapped(permanent, move);
        else move();
        if (permanent.Zone != ZoneType.Battlefield) return;
        await JoinAsync(ctx, permanent, against: null, defender).ConfigureAwait(false);
    }

    /// <summary>CR 509.4 — <paramref name="blocker"/>, just put onto the
    /// battlefield, is blocking <paramref name="attacker"/>. It was never
    /// declared as a blocker. The attacker can still become blocked by it (CR 509.3d).</summary>
    public static void Block(Permanent blocker, Permanent attacker)
    {
        ArgumentNullException.ThrowIfNull(blocker);
        ArgumentNullException.ThrowIfNull(attacker);

        // CR 506.3a, 506.3d — only a creature, blocking a creature that is
        // still attacking its controller, a planeswalker they control or a
        // battle they protect.
        if (CombatStatus.Of(blocker) is not { } combat
            || blocker.Zone != ZoneType.Battlefield
            || blocker.IsBattle || !blocker.IsEffectivelyCreature()
            || !combat.IsAttacking(attacker)
            || !ReferenceEquals(combat.DefendingPlayerOf(attacker), blocker.Controller))
        {
            return;
        }
        combat.PutBlocking(blocker, attacker);
    }

    /// <summary>"Exile that token at end of combat" (CR 511.2, 603.7).</summary>
    /// <param name="built">The trigger manager the card was built with, for a
    /// resolution outside a game (<see cref="ResolvingGame"/>).</param>
    public static void ExileAtEndOfCombat(
        ResolutionContext ctx,
        ICard source,
        Player controller,
        IReadOnlyList<Creature> tokens,
        TriggerManager? built = null)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        if (tokens.Count == 0 || ResolvingGame.Triggers(ctx, built) is not { } triggers) return;
        // CR 603.7c / 400.7 — "those tokens" are these objects.
        var created = About.Objects(tokens);
        triggers.RegisterDelayed(new DelayedTriggeredAbility(
            source: source,
            controller: controller,
            about: created,
            condition: new EventTriggerCondition<StepStartedEvent>(
                (e, _) => e.StepType == StepStateType.EndOfCombat),
            effects: new IEffect[]
            {
                new Effect($"{source.Name}: exile the token at end of combat", async rc =>
                {
                    await Fx.MoveToExileAsync(tokens.Where(token => created.Names(token) && token.Zone == ZoneType.Battlefield).ToList<ICard>(), rc).ConfigureAwait(false);
                }),
            }));
    }

    private static async ValueTask JoinAsync(
        ResolutionContext ctx, Permanent permanent, Player? against, object? defender)
    {
        // CR 506.3a-b — only a creature, and only an attacking player's.
        if (CombatStatus.Of(permanent) is not { } combat
            || permanent.Zone != ZoneType.Battlefield
            || permanent.IsBattle || !permanent.IsEffectivelyCreature()
            || permanent.Controller?.Id != combat.AttackingPlayerId)
        {
            return;
        }
        var attackingPlayer = combat.AttackingPlayer;

        // CR 508.4, 802.2a — any player the attacking player could attack, or
        // a planeswalker of theirs; the first in turn order is the default
        // answer.
        var legal = CombatDeclarationRules.LegalDefenders(attackingPlayer, combat.Game.Players)
            .Where(d => against is null || ReferenceEquals(DefendingPlayerOf(d), against))
            .ToList();
        if (defender is not null)
        {
            // CR 508.4a-b — the named defender is gone: not attacking.
            if (!legal.Contains(defender)) return;
        }
        else if (legal.Count > 0)
        {
            defender = await ChooseDefenderAsync(ctx, attackingPlayer, permanent, legal)
                .ConfigureAwait(false);
        }
        if (AttackTarget.From(defender) is not { } target) return;
        combat.PutAttacking(permanent, target);
    }

    private static Player? DefendingPlayerOf(object defender) =>
        CreatureAttacksEvent.DefendingPlayerOf(defender);

    private static async ValueTask<object> ChooseDefenderAsync(
        ResolutionContext ctx, Player controller, Permanent permanent, IReadOnlyList<object> legal)
    {
        if (legal.Count == 1 || ctx.DecisionsOf(controller) is not { } decisions) return legal[0];
        var chosen = await decisions.Ask(
            Majik.Core.Decisions.DeclarativeChoice.Of(
                controller,
                ctx.Game,
                new ChoiceRequest(
                    ChoiceKind.PickOne,
                    $"{permanent.Name} enters attacking: choose what it attacks",
                    Min: 1, Max: 1, Candidates: legal)),
            ctx.Ct).ConfigureAwait(false);
        return chosen[0];
    }
}
