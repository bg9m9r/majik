using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Effects;

/// <summary>
/// CR 613.1b — a control-changing effect (layer 2): the one mechanism by which a
/// player gains control of a permanent. While it is registered it sets the
/// permanent's real <see cref="Permanent.Controller"/>, which combat, costs,
/// targeting, triggers and the battlefield lists all read.
///
/// <para>The controller is that of the latest control effect on the permanent
/// (CR 613.7); with none, the player who controlled it before the first of them
/// (CR 110.2). So when one of several ends, control goes to the one that is
/// left, in whatever order they end.</para>
///
/// <para>A player who has left the game is given nothing (CR 800.4b), and an
/// object that would go back to one is exiled (CR 800.4c).</para>
/// </summary>
public abstract class ControlEffect : ContinuousEffect
{
    private ContinuousEffectsService? _service;
    private Player? _withoutControlEffects;
    private bool _ended;

    private protected ControlEffect(Permanent target, Player newController)
    {
        Target = target ?? throw new ArgumentNullException(nameof(target));
        Tracks(Target);
        NewController = newController ?? throw new ArgumentNullException(nameof(newController));
    }

    /// <summary>The permanent whose control is gained.</summary>
    public Permanent Target { get; }

    /// <summary>The player who gains control of it.</summary>
    public Player NewController { get; }

    public sealed override Layer Layer => Layer.Control;

    public sealed override bool AppliesTo(Creature c) => false; // not P/T-mutating

    public sealed override void Apply(CreatureCharacteristics chars) { /* control is not computed */ }

    public override bool IsActive() => Target.Zone == ZoneType.Battlefield;

    internal sealed override void OnRegistered(ContinuousEffectsService service)
    {
        _service = service;
        _ended = false;
        if (!IsLive()) return;
        _withoutControlEffects =
            OnTarget().FirstOrDefault(e => !ReferenceEquals(e, this))?._withoutControlEffects
            ?? Target.Controller
            ?? Target.Owner;
        Settle();
    }

    public sealed override void OnExpired()
    {
        if (_ended) return;
        _ended = true;
        Settle();
    }

    private IEnumerable<ControlEffect> OnTarget() =>
        _service!.RegisteredEffects.OfType<ControlEffect>()
            .Where(e => !e._ended && ReferenceEquals(e.Target, Target) && e.IsLive());

    /// <summary>Give the permanent the controller its effects say.</summary>
    private void Settle()
    {
        // CR 400.7 — an object that left is not the one this effect was about.
        if (_withoutControlEffects is null || Target.Zone != ZoneType.Battlefield || TrackedObjectGone()) return;
        // CR 800.4a-b — an effect naming a player who has left gives nothing.
        var next = OnTarget().Where(e => !e.NewController.HasLost).MaxBy(e => e.Timestamp)?.NewController
            ?? _withoutControlEffects;
        // CR 800.4c — no effect gives it to a player in the game, and the player
        // it entered under has left: it is exiled as the effect ends. (What that
        // player owns left the game with them.)
        if (next.HasLost && Target.Controller is { HasLost: false } && !ReferenceEquals(Target.Owner, next)
            && Target.Owner?.Game?.Services.Zones is { } zones)
        {
            zones.MoveCard(Target, ZoneType.Battlefield, ZoneType.Exile);
            return;
        }
        Target.ChangeController(next);
    }
}
