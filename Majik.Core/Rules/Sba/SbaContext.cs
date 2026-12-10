using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Zones;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Services;

namespace Majik.Core.Rules.Sba;

/// <summary>
/// Per-pass state passed to every <see cref="IStateBasedActionCheck"/>.
/// The card list is refreshed by the coordinator between passes (via
/// <see cref="SetCards"/>) so each check observes the post-mutation world.
///
/// The materialized <see cref="Cards"/> list and the
/// <see cref="Permanents"/> projection is
/// computed ONCE per pass and shared across every check, replacing the
/// old per-check <c>OfType&lt;…&gt;().ToList()</c> re-materializations
/// (O(permanents) per check → O(permanents) per pass). Re-materialization
/// only happens when the coordinator hands a check a moved card (i.e. when
/// the fixed-point loop is still making progress).
/// </summary>
public sealed class SbaContext
{
    private IReadOnlyList<ICard> _cards;
    private IReadOnlyList<Permanent>? _permanents;

    public IReadOnlyList<Player> Players { get; }

    /// <summary>
    /// All cards in scope for this pass. Reassigning (via
    /// <see cref="SetCards"/>) invalidates the cached
    /// <see cref="Permanents"/> projection.
    /// </summary>
    public IReadOnlyList<ICard> Cards => _cards;

    /// <summary>
    /// The <see cref="Permanent"/> subset of <see cref="Cards"/>, materialized
    /// once per pass and shared by every check that needs it.
    /// </summary>
    public IReadOnlyList<Permanent> Permanents => _permanents ??= BuildPermanents();

    public IEventBus? EventBus { get; }
    public ZoneService? ZoneService { get; }
    public TriggerManager? TriggerManager { get; }
    public ReplacementBus? Replacements { get; }

    public SbaContext(
        IReadOnlyList<Player> players,
        IReadOnlyList<ICard> cards,
        IEventBus? eventBus,
        ZoneService? zoneService,
        TriggerManager? triggerManager,
        ReplacementBus? replacements)
    {
        Players = players;
        _cards = cards;
        EventBus = eventBus;
        ZoneService = zoneService;
        TriggerManager = triggerManager;
        Replacements = replacements;
    }

    /// <summary>
    /// Replace the per-pass card list and invalidate the cached projections.
    /// Called by the coordinator between fixed-point passes.
    /// </summary>
    internal void SetCards(IReadOnlyList<ICard> cards)
    {
        _cards = cards;
        _permanents = null;
    }

    /// <summary>
    /// CR 704.3 — put <paramref name="card"/> into its owner's graveyard as
    /// one of this pass's state-based actions. In a game the move waits for the
    /// pass's other actions and they are performed together
    /// (<see cref="StateBasedActions"/> opens <see cref="ZoneService.Simultaneously"/>
    /// around the pass): replacements are offered now, the move is made with the
    /// others. <paramref name="report"/> is announced after it.
    /// </summary>
    internal void PutIntoGraveyard(Permanent card, string report, bool sacrificed = false)
    {
        if (ZoneService != null)
        {
            // CR 714.4 — a Saga's controller sacrifices it: the sacrifice is
            // announced with the move, like every sacrifice (#5315).
            if (sacrificed) ZoneService.Sacrifice(card);
            else ZoneService.MoveCardTo(card, ZoneType.Graveyard);
        }
        else card.SetZone(ZoneType.Graveyard);
        Report(report);
    }

    /// <summary>Announce a state-based action, after the moves of the pass.</summary>
    internal void Report(string report)
    {
        if (EventBus is not { } bus) return;
        void Publish() => bus.Publish(new StateBasedActionExecutedEvent(report));
        if (ZoneService != null) ZoneService.AfterTheseMoves(Publish);
        else Publish();
    }

    private List<Permanent> BuildPermanents()
    {
        var result = new List<Permanent>();
        foreach (var card in _cards)
        {
            if (card is Permanent p) result.Add(p);
        }
        return result;
    }
}
