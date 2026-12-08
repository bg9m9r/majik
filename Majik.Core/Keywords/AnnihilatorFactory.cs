using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.Services;
using Majik.Core.Zones;

namespace Majik.Core.Keywords;

/// <summary>
/// CR 702.86 — Annihilator. "Annihilator N" means "Whenever this
/// creature attacks, defending player sacrifices N permanents."
/// CR 702.86b — multiple instances trigger separately.
///
/// Built atop the existing trigger framework as a parameterised
/// <see cref="TriggeredAbility"/> factory; the per-attacker trigger
/// fires on <see cref="CreatureAttacksEvent"/> (CR 508.1f), captures
/// the defending player off the live event, and routes the sacrifice
/// prompt through <see cref="IPlayerAgent.ChooseFromBattlefieldAsync"/>
/// — same agent-prompt shape as Liliana of the Veil's discard pick
/// (<see cref="IPlayerAgent.ChooseFromHandAsync"/>).
///
/// Sacrifices route through <see cref="Fx.Sacrifice"/> which calls
/// <see cref="OracleSpellBinder.MoveToGraveyard"/> with
/// <see cref="ZoneMoveReason.Sacrifice"/> — CR 701.16 / 702.12b /
/// 701.15c: sacrifice bypasses Indestructible and regeneration.
/// Tokens cease to exist as a state-based action after hitting the
/// graveyard (CR 110.7 / 704.5d).
///
/// ## Wiring
/// <see cref="Build(Creature, int, Func{Player, IPlayerAgent?}?)"/> is
/// the production entry point — pass the source creature, the
/// annihilator value <em>N</em>, and an optional per-player agent
/// selector. When the selector is null (or returns null for the
/// defender), the deterministic first-N-permanents fallback applies
/// (legacy pre-agent posture).
///
/// Cards that print Annihilator N should also stamp a
/// <c>KeywordAbility("Annihilator", source, controller, arg: N)</c>
/// marker on the card for discoverability (CombatAbilities-style
/// keyword scan). The factory consumes the marker via its constructor
/// parameter, not by re-reading the marker, so the marker is purely
/// observability.
/// </summary>
public static class AnnihilatorFactory
{
    /// <summary>
    /// Build the Annihilator trigger for <paramref name="source"/> with
    /// value <paramref name="n"/>. Active in <see cref="ZoneType.Battlefield"/>
    /// only (CR 702.86a — triggered ability on a creature).
    /// </summary>
    /// <param name="source">The Annihilator-carrying creature. Must have
    /// a controller set; the trigger's controller is the source's
    /// controller at trigger time.</param>
    /// <param name="n">The Annihilator value (1 or more). N ≤ 0 builds
    /// a structural no-op trigger — defending player chooses zero
    /// permanents to sacrifice.</param>
    /// <param name="agentSelector">Optional per-player agent lookup. When
    /// supplied, the defending player's agent is consulted via
    /// <see cref="IPlayerAgent.ChooseFromBattlefieldAsync"/> for each of
    /// the N sacrifice picks (<see cref="Cards.BotIntent.Removal"/>).
    /// Null falls back to deterministic first-N-permanents (legacy
    /// pre-agent behaviour).</param>
    public static TriggeredAbility Build(
        Creature source,
        int n,
        Func<Player, IPlayerAgent?>? agentSelector = null,
        Majik.Core.Events.IEventBus? eventBus = null)
    {
        if (source == null) throw new ArgumentNullException(nameof(source));
        if (source.Controller == null)
            throw new InvalidOperationException("Annihilator source must have a controller");

        // Capture defender across condition → effect (mirrors Ulamog's
        // capturedDefender closure pattern — the event is the
        // single source of truth for "defending player at attack time"
        // CR 506.2 / 506.3).
        // CR 508.1m — "whenever this creature attacks". Who the defending
        // player is, is the firing's (CR 508.5, 802.2a).
        var condition = Triggers.OnAttackSelf(source);

        var effect = new Effect(
            $"Annihilator {n}: defending player sacrifices {n} permanent{(n == 1 ? "" : "s")}",
            async ctx =>
            {
                var victim = ctx.DefendingPlayer;
                if (victim == null) return;
                if (n <= 0) return;

                var sacrificed = 0;
                while (sacrificed < n)
                {
                    // Re-read the battlefield each iteration — the
                    // previous sacrifice may have removed multiple
                    // permanents (LTB triggers, etc.) so a snapshot
                    // taken once would race.
                    var candidates = victim.Zones.Battlefield
                        .GetCards()
                        .ToList();
                    if (candidates.Count == 0) break;

                    // CR 608.2d — the defending player chooses which of theirs
                    // to sacrifice (CR 701.21a), as the ability resolves.
                    ICard? pick;
                    var agent = agentSelector?.Invoke(victim);
                    if (agent != null)
                    {
                        pick = (await agent.ChooseFromBattlefieldAsync(
                                victim,
                                candidates,
                                Cards.BotIntent.Removal).ConfigureAwait(false));
                        // CR 608.2b — illegal-on-resolution check. If
                        // the agent returns something not on the
                        // defender's battlefield anymore (or null),
                        // fall back to the first candidate.
                        if (pick == null
                            || pick.Zone != ZoneType.Battlefield
                            || !ReferenceEquals(pick.Controller, victim))
                        {
                            pick = candidates[0];
                        }
                    }
                    else
                    {
                        pick = await Primitives.SacrificeChoice.ChooseAsync(
                                ctx, victim, static _ => true, "Choose a permanent to sacrifice (annihilator)")
                            .ConfigureAwait(false);
                        if (pick == null) break;
                    }

                    // CR 701.16 / 702.12b / 701.15c — sacrifice
                    // bypasses Indestructible + regeneration. CR 110.7
                    // — token in graveyard ceases to exist next SBA
                    // pass. Fx.Sacrifice routes through the binder's
                    // reason-gated MoveToGraveyard.
                    //
                    // CR 701.16a — the defending player IS the sacrificing
                    // player. When an event bus is supplied, publish a
                    // PermanentSacrificedEvent so "whenever an opponent
                    // sacrifices …" payoffs (It That Betrays) observe the
                    // sacrifice with the correct sacrificing-player /
                    // nontoken context. Without a bus, fall back to the
                    // bare (publish-nothing) overload — legacy posture.
                    if (ResolvingGame.EventBus(ctx, eventBus) is { } busInPlay)
                    {
                        Fx.Sacrifice(pick, victim, busInPlay);
                    }
                    else
                    {
                        Fx.Sacrifice(pick);
                    }
                    sacrificed++;
                }
            });

        return new TriggeredAbility(
            source: source,
            controller: source.Controller,
            condition: condition,
            effects: new IEffect[] { effect },
            activeZones: new[] { ZoneType.Battlefield }) { KeywordName = "Annihilator" };
    }
}
