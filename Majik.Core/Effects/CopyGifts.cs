using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Layers;

namespace Majik.Core.Effects;

/// <summary>
/// Rule 613.2a, 707.2. The behaviour materialized from one snapshot of copiable values.
/// Covering the snapshot withdraws its registrations. Uncovering it registers the same objects,
/// including their timestamps, ability identities and linked choices.
/// </summary>
internal sealed class CopyGifts(Permanent target, ObjectTracking tracking)
{
    private readonly List<(Action Give, Action Take)> _registrations = [];
    private readonly List<ContinuousEffect> _effects = [];
    private readonly List<IAbility> _abilities = [];
    private List<IReplacementEffect>? _replacements;
    private bool _active;
    private bool _ownsTokenBuild;
    private bool _tokenLeftBattlefield;

    internal IReadOnlyList<IAbility> Abilities => _abilities;
    internal IReadOnlyList<ContinuousEffect> Effects => _effects;
    internal Timestamp Since { get; private set; }
    internal CopyEffects.Snapshot? Values { get; set; }
    internal (CopyEffects.Snapshot Values, ContinuousEffectDef Definition)? OtherFace { get; set; }
    private bool ShowingOtherFace => OtherFace.HasValue && Values!.BackFaceUp != target.MdfcState!.IsBackFace;
    internal CopyEffects.Snapshot? ActiveValues => ShowingOtherFace ? OtherFace!.Value.Values : Values;
    internal ContinuousEffectDef? OtherFaceDefinition => ShowingOtherFace ? OtherFace!.Value.Definition : null;

    internal void Add(Action give, Action take) => _registrations.Add((give, take));
    internal void Add(ContinuousEffect effect) => _effects.Add(effect);

    internal void RecordReplacement(IReplacementEffect effect) => (_replacements ??= []).Add(effect);

    internal bool Carries(IReplacementEffect replacement) => _replacements?.Contains(replacement) == true;

    internal void OwnBattlefieldEntry(Cards.BattlefieldRegistrations.Entry entry)
    {
        entry.FromCopy = this;
        Add(() => target.InstallBattlefieldRegistration(entry), () => target.RemoveBattlefieldRegistration(entry));
    }

    // Rule 111.4, 707.2: the token was built with these abilities already on it. Its normal
    // entry sees them, including its own enters triggers. Cover and restore those same objects.
    internal void OwnTokenBuild()
    {
        _ownsTokenBuild = true;
        _active = true;
        _abilities.AddRange(target.AbilitiesOfEveryFace);
        if (_abilities.Count == 0) return;
        var triggers = (target.Controller ?? target.Owner)?.Game?.Services.Triggers;
        Add(() => AbilityGrant.Attach(target, _abilities, triggers),
            () =>
            {
                if (!_tokenLeftBattlefield) AbilityGrant.Detach(target, _abilities, triggers);
            });
    }

    // Rules 111.3, 111.7, 707.2. The token's creation text is intrinsic until
    // it ceases to exist. An overlay can hide it only on the battlefield.
    internal static void RestoreTokenText(Permanent token)
    {
        if (token.ActiveEffects is not { HasRegisteredCopyEffect: true } service) return;
        foreach (var effect in On(service, token))
        {
            if (effect.Copy is not { _ownsTokenBuild: true } intrinsic) continue;
            intrinsic._tokenLeftBattlefield = true;
            if (!intrinsic._active)
                foreach (var ability in intrinsic._abilities) token.AddAbility(ability);
            return;
        }
    }

    internal void Stamp(Timestamp since)
    {
        Since = since;
        foreach (var ability in _abilities)
        {
            if (ability is TriggeredAbility trigger) trigger.CopyEffect = since;
            if (ability is ActivatedAbility activated) activated.CopyEffect = since;
            if (ability is ConditionalSelfGrant grant) grant.GainedAt = since;
        }
        foreach (var effect in _effects) StampStaticAbility(effect);
    }

    internal void StampStaticAbility(ContinuousEffect effect)
    {
        if (effect is StaticAbilityEffect own && ReferenceEquals(own.StaticSource, target))
            own.GainedAt = Since;
    }

    internal Action RegisterOnBattlefield(Func<Action> register) =>
        target.ActiveEffects!.RegisterFromCopy(this, register);

    internal void Add(IAbility ability)
    {
        _abilities.Add(ability);
        // This is itself a static ability in the copy's copiable values. Adding it also
        // registers its separate layer-six effect, which grants its child conditionally.
        if (ability is ConditionalSelfGrant)
            Add(() => target.AddAbility(ability), () => target.RemoveAbility(ability));
        else Add(AbilityEffects.Copied(target, GrantedAbility.Of(ability, "a copied ability"), false, tracking));
    }

    internal static DefinedEffect? Latest(ContinuousEffectsService service, Permanent permanent, bool asEntering = false) =>
        service.HasRegisteredCopyEffect
            ? On(service, permanent)
                // Rule 614.12: the entering object's replacements must already participate in its move.
                .Where(e => asEntering ? e.IsActive() && !e.TrackedObjectGone() : e.IsLive())
                .MaxBy(e => e.Timestamp)
            : null;

    private static IEnumerable<DefinedEffect> On(ContinuousEffectsService service, Permanent permanent) =>
        service.RegisteredEffects.OfType<DefinedEffect>()
            .Where(e => e.Layer == Layer.Copy && ReferenceEquals(e.Anchor, permanent));

    // An earlier enter-as-copy replacement may already have taken effect before a
    // one-shot replacement. The copy is the snapshot chosen then (CR 707.2).
    internal static Action? RestoreEntryOnRetry(Permanent entrant)
    {
        if (entrant.ActiveEffects is not { HasRegisteredCopyEffect: true } service) return null;
        var copies = On(service, entrant).Where(effect => effect.Copy?.AwaitsEntry == true).ToArray();
        if (copies.Length == 0) return null;
        return () =>
        {
            using var change = service.ChangeTogether();
            foreach (var effect in copies)
                if (!service.RegisteredEffects.Contains(effect)) service.Register(effect);
        };
    }

    internal static void AbandonEntry(Permanent permanent, bool keepTokenBuild = false)
    {
        if (permanent.ActiveEffects is not { } service) return;
        using var change = Majik.Core.Primitives.Fx.ChangeTogether(service);
        foreach (var effect in On(service, permanent).Where(e => e.Copy is { AwaitsEntry: true } copy && !(keepTokenBuild && copy._ownsTokenBuild)).ToArray())
            service.Unregister(effect);
    }

    private bool AwaitsEntry => tracking == ObjectTracking.NextBattlefieldObject && target.Zone != Zones.ZoneType.Battlefield;

    internal void Begin(ContinuousEffectsService service)
    {
        var winner = Latest(service, target, asEntering: true)?.Copy;
        var previous = On(service, target).Select(e => e.Copy).FirstOrDefault(copy => copy is { _active: true });
        if (ReferenceEquals(previous, winner)) return;
        previous?.Withdraw(service);
        winner?.Give(service);
    }

    internal void End(ContinuousEffectsService service)
    {
        if (!_active) return;
        Withdraw(service);
        // A cleanup or a zone change removes all ended effects before it calls their teardown.
        Latest(service, target, asEntering: true)?.Copy?.Give(service);
    }

    private void Give(ContinuousEffectsService service)
    {
        _active = true;
        foreach (var registration in _registrations) registration.Give();
        using (Majik.Core.Primitives.Fx.ChangeTogether(service))
        {
            foreach (var effect in _effects) service.Register(effect);
        }
        // Rule 603.2: a restored trigger must see the next event, even before a characteristic read.
        foreach (var effect in _effects)
            if (DefinedEffects.GrantOf(effect) is not null) service.SyncAbilityGrant(effect);
        service.SyncSelfAbilityGrants(target);
    }

    private void Withdraw(ContinuousEffectsService service)
    {
        _active = false;
        using (Majik.Core.Primitives.Fx.ChangeTogether(service))
        {
            foreach (var effect in _effects) service.Unregister(effect);
        }
        foreach (var registration in _registrations) registration.Take();
    }

    internal void RestoreInGameCopy(ContinuousEffectsService service)
    {
        if (!_active) return;
        // The game copy already carries some registrations (e.g. life and casting restrictions).
        // Replace those with this bundle's registrations exactly once, on the copy's own services.
        foreach (var registration in _registrations) registration.Take();
        foreach (var effect in _effects) DefinedEffects.GrantOf(effect)?.RevokeAll();
        Give(service);
    }
}
