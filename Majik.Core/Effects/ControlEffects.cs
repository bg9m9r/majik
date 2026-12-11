using Majik.Core.Cards;
using Majik.Core.Layers;
using Majik.Core.Players;
using Majik.Core.Targeting;
using Majik.Core.Zones;

namespace Majik.Core.Effects;

/// <summary>
/// CR 613.1b — the engine's control-changing effects (layer 2), each a
/// <see cref="ContinuousEffectDef"/> with a <see cref="LayerPart.Control"/> part
/// (#5158): the one way a player gains control of a permanent. Each names the
/// permanent, the player and the duration.
///
/// <para>While one is registered the permanent's real
/// <see cref="Permanent.Controller"/> is set, which combat, costs, targeting,
/// triggers and the battlefield lists read until the reads switch (step 6.10,
/// #4592): <see cref="ControlGrant"/>.</para>
/// </summary>
public static class ControlEffects
{
    /// <summary>"Gain control of [permanent]", with no duration: for as long as
    /// it stays on the battlefield (CR 611.2a, 400.7).</summary>
    public static DefinedEffect Gain(Permanent target, Player newController) =>
        Make(target, newController, DurationDef.Indefinite, new ControlGrant(whileOnBattlefield: null));

    /// <summary>"Gain control of [permanent] until end of turn" (CR 514.2).</summary>
    public static DefinedEffect GainUntilEndOfTurn(Permanent target, Player newController) =>
        Make(target, newController, DurationDef.UntilEndOfTurn, new ControlGrant(whileOnBattlefield: null));

    /// <summary>"… for as long as <paramref name="keeper"/> remains on the
    /// battlefield" (CR 611.2b: Sower of Temptation): the object the keeper is
    /// now, so one that left and came back keeps nothing (CR 400.7).</summary>
    public static DefinedEffect GainWhileOnBattlefield(Permanent target, Player newController, ICard keeper)
    {
        ArgumentNullException.ThrowIfNull(keeper);
        return Make(target, newController, DurationDef.Indefinite, new ControlGrant(TrackedObject.Of(keeper)));
    }

    private static DefinedEffect Make(Permanent target, Player newController, DurationDef duration, ControlGrant grant)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(newController);
        var def = new ContinuousEffectDef(
            Selector.Source, [new LayerPart.Control(PlayerSelector.Player(newController.Ref))], duration);
        return new DefinedEffect(def, Layer.Control, target, newController, whileOnBattlefield: true)
        {
            Control = grant,
        };
    }
}

/// <summary>
/// What a registered control effect does to the game's real state. The
/// controller is that of the latest control effect on the permanent (CR 613.7);
/// with none, the player who controlled it before the first of them (CR 110.2).
/// So when one of several ends, control goes to the one that is left, in
/// whatever order they end. A player who has left the game is given nothing
/// (CR 800.4b), and an object that would go back to one is exiled (CR 800.4c).
/// </summary>
internal sealed class ControlGrant
{
    private readonly TrackedObject? _whileOnBattlefield;
    private ContinuousEffectsService? _service;
    private Player? _withoutControlEffects;
    private bool _ended;
    // A simulated copy's permanent already has the controller the effects give.
    private bool _alreadyApplied;

    public ControlGrant(TrackedObject? whileOnBattlefield) => _whileOnBattlefield = whileOnBattlefield;

    /// <summary>CR 611.2b — the "for as long as" duration has not lapsed.</summary>
    public bool Holds() => _whileOnBattlefield is null || _whileOnBattlefield.Current is { Zone: ZoneType.Battlefield };

    /// <summary>The same state for a simulated copy of the game, which rebinds
    /// the objects and players in it. Registering it there changes nothing.</summary>
    public ControlGrant ForCopy() => new(_whileOnBattlefield)
    {
        _withoutControlEffects = _withoutControlEffects,
        _alreadyApplied = true,
    };

    public void Begin(DefinedEffect effect, ContinuousEffectsService service)
    {
        _service = service;
        _ended = false;
        if (_alreadyApplied || !effect.IsLive()) return;
        var target = effect.Anchor!;
        _withoutControlEffects =
            OnTarget(target).FirstOrDefault(e => !ReferenceEquals(e, effect))?.Control!._withoutControlEffects
            ?? target.Controller
            ?? target.Owner;
        Settle(effect);
    }

    /// <summary>CR 732.1 — what ended it is undone: control is as this effect gave it.</summary>
    public void Resume(DefinedEffect effect)
    {
        _ended = false;
        Settle(effect);
    }

    public void End(DefinedEffect effect)
    {
        if (_ended) return;
        _ended = true;
        Settle(effect);
    }

    private IEnumerable<DefinedEffect> OnTarget(Permanent target) =>
        _service!.RegisteredEffects.OfType<DefinedEffect>()
            .Where(e => e.Control is { _ended: false } && ReferenceEquals(e.Anchor, target) && e.IsLive());

    /// <summary>Give the permanent the controller its effects say.</summary>
    private void Settle(DefinedEffect effect)
    {
        var target = effect.Anchor!;
        // CR 400.7 — an object that left is not the one this effect was about.
        if (_withoutControlEffects is null || target.Zone != ZoneType.Battlefield || effect.TrackedObjectGone()) return;
        // CR 800.4a-b — an effect naming a player who has left gives nothing.
        var next = OnTarget(target).Where(e => !e.NamedPlayer!.HasLost).MaxBy(e => e.Timestamp)?.NamedPlayer
            ?? _withoutControlEffects;
        // CR 800.4c — no effect gives it to a player in the game, and the player
        // it entered under has left: it is exiled as the effect ends. (What that
        // player owns left the game with them.)
        if (next.HasLost && target.Controller is { HasLost: false } && !ReferenceEquals(target.Owner, next)
            && target.Owner?.Game?.Services.Zones is { } zones)
        {
            zones.MoveCard(target, ZoneType.Battlefield, ZoneType.Exile);
            return;
        }
        target.ChangeController(next);
    }
}
