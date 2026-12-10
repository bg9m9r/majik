using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Targeting;
using Majik.Core.Zones;

namespace Majik.Core.Effects;

/// <summary>
/// Registers a group grant (<see cref="AbilityEffects.PermanentsHave"/>, CR
/// 613.1f) while its source is on the battlefield, and reconciles the bearers
/// as permanents move (CR 611.3a). It holds no layer behaviour: what the grant
/// does is the registered effect's definition.
/// </summary>
public sealed class GrantAbilityToGroupLifecycle
{
    private readonly Permanent _source;
    private readonly ContinuousEffectsService _effects;
    private readonly IEventBus? _eventBus;
    private readonly ObjectFilter _affected;
    private readonly GrantedAbility _ability;
    private readonly Func<IEnumerable<Permanent>>? _membershipProvider;
    private readonly TriggerManager? _triggers;
    private readonly Func<IReadOnlyList<object>>? _grantedFrom;
    private readonly Func<bool>? _onlyWhile;
    private readonly Action<CardMovedEvent> _handler;
    private readonly Action<ZoneType, ZoneType> _zoneHandler;
    private DefinedStaticEffect? _registered;
    private bool _attached;

    /// <param name="source">The permanent whose presence on the battlefield gates the effect.</param>
    /// <param name="layers">The continuous-effects service the grant registers with.</param>
    /// <param name="eventBus">Bus to follow moves on. May be null.</param>
    /// <param name="affected">Which permanents have the ability, as data.</param>
    /// <param name="ability">What they have.</param>
    /// <param name="membershipProvider">The permanents to look at; null for every one of the game.</param>
    /// <param name="triggers">Where a granted triggered ability is registered; null for the bearer's game's.</param>
    /// <param name="grantedFrom">The objects the abilities are read from (CR 607.2a); a change makes them again.</param>
    /// <param name="onlyWhile">A condition that is no fact of the board (a Class's level).</param>
    public GrantAbilityToGroupLifecycle(
        Permanent source,
        ContinuousEffectsService layers,
        IEventBus? eventBus,
        ObjectFilter affected,
        GrantedAbility ability,
        Func<IEnumerable<Permanent>>? membershipProvider = null,
        TriggerManager? triggers = null,
        Func<IReadOnlyList<object>>? grantedFrom = null,
        Func<bool>? onlyWhile = null)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _effects = layers ?? throw new ArgumentNullException(nameof(layers));
        _eventBus = eventBus;
        _affected = affected ?? throw new ArgumentNullException(nameof(affected));
        _ability = ability ?? throw new ArgumentNullException(nameof(ability));
        _membershipProvider = membershipProvider;
        _triggers = triggers;
        _grantedFrom = grantedFrom;
        _onlyWhile = onlyWhile;
        _handler = OnEvent;
        _zoneHandler = (_, _) => Sync();
    }

    /// <summary>Whether the Layer-6 group grant is currently registered.</summary>
    public bool IsActive => _registered != null;

    /// <summary>
    /// Subscribe to zone-move events and register the group grant if the
    /// source is already on the battlefield. Idempotent.
    /// </summary>
    public void Attach()
    {
        if (_attached) return;
        _attached = true;
        _eventBus?.Subscribe(_handler);
        // CR 611.3a — the source's own zone change is the one funnel every move
        // goes through, including a permanent that is simply put onto the
        // battlefield with no CardMovedEvent (a position a game starts from, a
        // card placed rather than entered). Watching the bus alone left such a
        // source's grant never registered (#4302).
        if (_source is Card sourceCard) sourceCard.ZoneChanged += _zoneHandler;
        Sync();
    }

    /// <summary>
    /// Force a full re-grant of the registered group static (revoke every
    /// bearer, then re-run the ability factory for all current members). Use
    /// when the abilities the factory would PRODUCE have changed independently
    /// of membership — e.g. Agatha's Soul Cauldron imprinting a new creature
    /// card. No-op when the grant is not currently registered.
    /// </summary>
    public void Refresh() => _registered?.Refresh();

    /// <summary>Unsubscribe and unregister (revoking every bearer). Idempotent.</summary>
    public void Detach()
    {
        if (!_attached) return;
        _attached = false;
        _eventBus?.Unsubscribe(_handler);
        if (_source is Card sourceCard) sourceCard.ZoneChanged -= _zoneHandler;
        Unregister();
    }

    private void OnEvent(CardMovedEvent e)
    {
        // React to the SOURCE entering/leaving (register/unregister), and to
        // ANY battlefield move (a group member entering/leaving) by re-syncing
        // the live membership while registered (CR 611.2c).
        if (ReferenceEquals(e.Card, _source))
        {
            Sync();
            // The source's own zone change may already have registered the grant
            // while the move was still being committed (see Attach), before the
            // source was in its list: reconcile membership now that it is.
            _registered?.Sync();
            return;
        }
        _registered?.Sync();
    }

    private void Sync()
    {
        var shouldBeActive = _source.Zone == ZoneType.Battlefield;
        if (shouldBeActive && _registered == null)
        {
            _registered = AbilityEffects.PermanentsHave(
                _source, _affected, _ability, _membershipProvider, _triggers, _grantedFrom,
                _onlyWhile is { } whileTrue ? _ => whileTrue() : null);
            _effects.Register(_registered);
            _registered.Sync();
        }
        else if (!shouldBeActive && _registered != null)
        {
            // The source just LEFT the battlefield (was active, now isn't).
            Unregister();
        }
    }

    private void Unregister()
    {
        if (_registered == null) return;
        _effects.Unregister(_registered);
        _registered = null;
    }
}
