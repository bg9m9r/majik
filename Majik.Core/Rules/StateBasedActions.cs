using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Rules.Sba;
using Majik.Core.Rules.Sba.Checks;
using Majik.Core.Services;

namespace Majik.Core.Rules;

/// <summary>
/// Coordinator for state-based actions (CR 704).
///
/// Runs a registered list of <see cref="IStateBasedActionCheck"/> in a
/// fixed-point loop (CR 704.4) until a pass produces no changes. The
/// check set defaults to the standard rule-704.5 ordering; callers may
/// supply a custom list for tests or to insert format-specific checks.
/// After SBAs settle, state-change triggers are evaluated (CR 603.2c).
/// </summary>
public class StateBasedActions
{
    private readonly IEventBus? _eventBus;
    private readonly ZoneService? _zoneService;
    private readonly TriggerManager? _triggerManager;
    private readonly ReplacementBus? _replacements;
    private readonly IReadOnlyList<IStateBasedActionCheck> _checks;

    /// <summary>The check list active for this coordinator (read-only).</summary>
    public IReadOnlyList<IStateBasedActionCheck> Checks => _checks;

    public StateBasedActions(
        IEventBus? eventBus = null,
        ZoneService? zoneService = null,
        TriggerManager? triggerManager = null,
        ReplacementBus? replacements = null,
        IEnumerable<IStateBasedActionCheck>? checks = null)
    {
        _eventBus = eventBus;
        _zoneService = zoneService;
        _triggerManager = triggerManager;
        _replacements = replacements;
        _checks = (checks ?? DefaultChecks()).ToList();
    }

    /// <summary>
    /// The standard CR 704.5 ordering used when no custom list is passed.
    /// Order matters: e.g. counter cancellation must precede creature
    /// death so a -1/-1 + +1/+1 pair clears before lethal-damage check.
    /// </summary>
    public static IEnumerable<IStateBasedActionCheck> DefaultChecks()
    {
        yield return new PlayerLifeCheck();
        yield return new CommanderDamageCheck();
        // CR 704.6d — a commander put into a graveyard or exile by an earlier
        // check of this loop is its owner's to move at the next one.
        yield return new CommanderReturnCheck();
        yield return new CounterCancellationCheck();
        yield return new TokensCeaseToExistCheck();
        yield return new AttachmentLegalityCheck();
        yield return new RoleCheck();
        yield return new BattleDestroyedCheck();
        yield return new SagaSacrificedCheck();
        yield return new SpellWithNoCardCheck();
        yield return new CreatureDeathCheck();
        yield return new PlaneswalkerDeathCheck();
        // CR 704.5j covers legendary planeswalkers too: the planeswalker
        // uniqueness rule is no longer part of the rules.
        yield return new LegendRuleCheck();
        yield return new StartYourEnginesCheck();
    }

    /// <summary>
    /// Run the SBA loop until quiescent (CR 704.4), then evaluate
    /// state-change triggers (CR 603.2c). Returns true when at least one
    /// state-based action was performed (CR 514.3a reads this at cleanup).
    /// </summary>
    /// <para>CR 704.3 - each pass looks at the battlefield as it is when the pass starts, so
    /// this reads it itself: no caller hands in the cards to check.</para>
    public async ValueTask<bool> CheckStateBasedActionsAsync(IEnumerable<Player> players, CancellationToken ct = default)
    {
        if (players == null) return false;

        // CR 104.3a — a player may concede at any time; one who did since the
        // last check leaves the game now, before anything is checked. Not a
        // state-based action (CR 800.4a): it is only taken up here, between
        // two game actions.
        var seated = players.ToList();
        foreach (var game in seated.Select(p => p.Game).Distinct())
        {
            if (game is null) continue;
            await game.TakeUpConcessionsAsync(Game.DepartureBoundary.StateCheck, ct).ConfigureAwait(false);
            Keywords.DayboundNightbound.Reconcile(game);
            game.Combat?.ReconcileBattleTypes();
        }

        if (_triggerManager is not null)
            await _triggerManager.SettleReturnsAsync("a pass of state-based actions", ct).ConfigureAwait(false);

        // CR 101.4, 616.1 — state-based actions are performed at once (CR
        // 704.3): where that leaves several players something to choose (the
        // order of two replacement effects on their own creature, which of two
        // legends to keep), they choose in APNAP order. So the checks see the
        // players, and each player's cards, in that order.
        var active = ApnapOrdering.ActiveAmong(seated);
        var playerList = ApnapOrdering.Players(seated, active);
        IReadOnlyList<ICard> Snapshot() =>
            // Where APNAP order is the seating as it stands (the first seat's
            // turn, or before the first turn), a list made seat by seat is
            // already in it.
            ReferenceEquals(playerList, seated)
                ? Battlefield().ToList()
                : ApnapOrdering.By(Battlefield().ToList(), static c => c.Controller, seated, active);
        IEnumerable<ICard> Battlefield() => seated.SelectMany(p => p.Zones.Battlefield.GetCards());

        var ctx = new SbaContext(
            playerList,
            Snapshot(),
            _eventBus,
            _zoneService,
            _triggerManager,
            _replacements);

        bool anyExecuted;
        var performed = false;
        do
        {
            anyExecuted = false;
            // CR 704.3 — one pass: every check looks at the game as it is, then
            // what they found is performed at once, as one event (#5293). The
            // cards they move move together when the scope ends: each is
            // offered to the replacement effects first, all move, and every
            // leaves-the-battlefield ability looks back at the game before the
            // pass (CR 603.10a). Then the checks are made again (CR 704.3).
            using (_zoneService?.Simultaneously())
            {
                foreach (var check in _checks)
                {
                    if (await check.ExecuteAsync(ctx).ConfigureAwait(false)) anyExecuted = true;
                }
            }
            if (_triggerManager is not null)
                await _triggerManager.DrainReturnsAsync(ct: ct).ConfigureAwait(false);
            performed |= anyExecuted;
            // Only re-materialize the world (and invalidate the shared
            // Permanents/Creatures projections) when a check actually moved a
            // card this pass — i.e. when the fixed-point loop is still making
            // progress. A quiescent pass changes nothing, so the snapshot is
            // already current and the rebuild is skipped.
            if (anyExecuted)
            {
                ctx.SetCards(Snapshot());
            }
        } while (anyExecuted);

        _triggerManager?.EvaluateStateChangeTriggers();
        return performed;
    }
}
