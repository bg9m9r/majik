using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.Zones;

namespace Majik.Core.Keywords;

/// <summary>
/// CR 702.43 — Modular N. Promoted to a shared primitive from
/// <see cref="Majik.Core.CardData.Factories.ArcboundRavagerFactory"/> after a
/// second + third Modular card (Arcbound Worker, Arcbound Stinger) joined the
/// roadmap.
///
/// Three pieces of wiring are produced by <see cref="Build"/>:
///
/// 1. A <see cref="KeywordAbility"/> marker (e.g. <c>"Modular 1"</c>) so card
///    inspectors / tooltips / future Layer-system scanners can see the keyword.
///    The numeric N is embedded in the keyword string (same convention as
///    reminder-text-style markers — mirrors the existing "First strike",
///    "Lifelink" patterns). The ability is value-only; counters are wired via
///    the two effects below.
///
/// 2. CR 702.43a / CR 614.1d — "this creature enters the battlefield with N
///    +1/+1 counters on it." Registered against the supplied
///    <see cref="ReplacementBus"/> via <see cref="EntersWithCountersReplacement"/>
///    so the ZoneService's ETB pipeline reads the rewritten
///    <see cref="ZoneMoveIntent.PlusOneCountersOnEnter"/> and routes through
///    <see cref="CountersService.Add"/> on landing. Hardened Scales /
///    Doubling Season bumps therefore apply (PR #494).
///    When <paramref name="replacements"/> is null no replacement is
///    registered; callers can stamp the counters manually via
///    <see cref="MarkEntersWithCounters"/> (shape-only-test fallback —
///    mirrors the Arcbound Ravager v1 posture).
///
/// 3. CR 702.43a — "When this creature dies, you may put a +1/+1 counter on
///    target artifact creature for each +1/+1 counter on this creature."
///    A <see cref="TriggeredAbility"/> firing on the source's death
///    (<see cref="Triggers.OnDies"/>):
///    <list type="bullet">
///    <item>"target artifact creature" (any player's) is a target request,
///    chosen as the ability is put on the stack (CR 603.3d). With no legal
///    target CR 603.3d removes the ability from the stack; the engine does
///    not do that for every trigger yet (a class item is filed).</item>
///    <item>"you may" is the ability's <see cref="OptionalTriggerPrompt"/>
///    (CR 603.5): its controller is asked as it resolves; no does
///    nothing.</item>
///    <item>The counters are read off the dying card (the bag survives the
///    move to the graveyard), taken off it, and put on the target through the
///    resolving game's replacements and event bus (#4187), so Hardened Scales
///    applies and "whenever counters are put on" triggers see it.</item>
///    </list>
///
/// Activated abilities like Arcbound Ravager's "Sacrifice an artifact: +1/+1
/// counter" are NOT part of Modular — those stay on the per-card factory.
/// </summary>
public static class ModularFactory
{
    /// <summary>The "you may" question of the death trigger (CR 603.5).</summary>
    public const string MayQuestion = "Put its +1/+1 counters on target artifact creature?";

    /// <summary>
    /// Wire Modular N on <paramref name="source"/>: attach the keyword marker,
    /// register the ETB +1/+1-counter replacement against
    /// <paramref name="replacements"/>, and register the death-trigger against
    /// <paramref name="triggers"/>. Returns the created
    /// <see cref="TriggeredAbility"/> so callers can introspect or further
    /// configure it (e.g. attach additional intervening-if checks).
    /// </summary>
    /// <param name="source">The Modular permanent (must be an artifact
    /// creature per CR 702.43a — not enforced here; the per-card factory is
    /// responsible for the printed type line).</param>
    /// <param name="n">Modular N — the printed value.</param>
    /// <param name="effects">Optional ContinuousEffectsService; reserved for
    /// future Modular-layer wiring. Currently unused.</param>
    /// <param name="replacements">ReplacementBus to register the ETB
    /// +1/+1-counter replacement against (CR 614.1d). May be null — no
    /// replacement is registered; callers can stamp counters manually via
    /// <see cref="MarkEntersWithCounters"/>. The death trigger uses the
    /// resolving game's bus, this one only outside a game.</param>
    /// <param name="triggers">TriggerManager for the death trigger. May be
    /// null — the trigger is still attached to the card, and a game binds it
    /// on the card's first zone move.</param>
    public static TriggeredAbility Build(
        Permanent source,
        int n,
        ContinuousEffectsService? effects,
        ReplacementBus? replacements,
        TriggerManager? triggers)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (n < 0) throw new ArgumentOutOfRangeException(nameof(n), "Modular N must be non-negative.");

        var owner = source.Owner
            ?? throw new InvalidOperationException("Modular source must have an owner.");
        var controller = source.Controller ?? owner;

        // 1. Keyword marker.
        source.AddAbility(new KeywordAbility($"Modular {n}", source, controller));

        // 2. ETB +N +1/+1 counters (CR 702.43a / CR 614.1d), through the
        //    replacement bus so Hardened Scales etc. apply (PR #494).
        if (replacements != null && n > 0)
        {
            replacements.Register<ZoneMoveIntent>(
                new EntersWithCountersReplacement(source, n));
        }

        // 3. Death trigger (CR 702.43a): target chosen as it is put on the
        //    stack, "you may" asked as it resolves.
        var deathEffect = new Effect(
            $"Modular {n}: put its +1/+1 counters on target artifact creature",
            ctx =>
            {
                var counters = source.Counters.Count(CounterType.PlusOnePlusOne);
                if (counters <= 0) return ValueTask.CompletedTask;

                // CR 608.2b — the target must still be an artifact creature on
                // the battlefield.
                if (ctx.ChosenTargets.Count == 0 || ctx.ChosenTargets[0].Count == 0) return ValueTask.CompletedTask;
                if (ctx.ChosenTargets[0][0] is not Permanent target || !IsArtifactCreatureOnTheBattlefield(target, source))
                    return ValueTask.CompletedTask;

                // CR 121.2 — the counters are still recorded on the card in the
                // graveyard: take them off it (so a later return does not
                // double-count) and put them on the target, in the game the
                // ability resolves in (#4187).
                source.Counters.Remove(CounterType.PlusOnePlusOne, counters);
                CountersService.Add(target, CounterType.PlusOnePlusOne, counters,
                    ResolvingGame.Replacements(ctx, replacements),
                    ResolvingGame.EventBus(ctx, null));
                return ValueTask.CompletedTask;
            });

        var deathTrigger = new TriggeredAbility(
            source: source,
            controller: controller,
            condition: Triggers.OnDies(source),
            effects: new IEffect[] { deathEffect },
            activeZones: new[] { ZoneType.Battlefield, ZoneType.Graveyard },
            targetRequests: new[]
            {
                new TargetRequest(
                    Description: "target artifact creature",
                    MinTargets: 1,
                    MaxTargets: 1,
                    LegalCandidates: Array.Empty<object>(),
                    Intent: BotIntent.Buff,
                    CandidateGatherer: g => g.AllPlayers
                        .SelectMany(p => p.Zones.Battlefield.GetCards())
                        .Creatures() // CR 205.1b / 613.1d — by current type (#4348)
                        .Where(c => IsArtifactCreatureOnTheBattlefield(c, source))
                        .Cast<object>()
                        .ToList()),
            },
            optionalPrompt: new OptionalTriggerPrompt(MayQuestion, BotIntent.CardAdvantage)) { KeywordName = "Modular" };

        source.AddAbility(deathTrigger);
        triggers?.RegisterTriggeredAbility(deathTrigger);

        return deathTrigger;
    }

    /// <summary>
    /// Shape-only fallback for tests that put a Modular creature on the
    /// battlefield without funnelling through <see cref="Services.ZoneService"/>
    /// + <see cref="ReplacementBus"/>. Manually stamps N +1/+1 counters
    /// (CR 702.43a) on <paramref name="card"/>. Idempotent per call; callers
    /// should invoke at ETB time exactly once.
    /// </summary>
    public static void MarkEntersWithCounters(Permanent card, int n)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (n <= 0) return;
        card.Counters.Add(CounterType.PlusOnePlusOne, n);
    }

    private static bool IsArtifactCreatureOnTheBattlefield(Permanent c, Permanent self) =>
        !ReferenceEquals(c, self)
        && c.Zone == ZoneType.Battlefield
        && c.IsEffectivelyCreature()
        && c.HasType(CardType.Artifact);
}
