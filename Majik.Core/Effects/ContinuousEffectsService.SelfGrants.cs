using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Targeting;

namespace Majik.Core.Effects;

public sealed partial class ContinuousEffectsService
{
    private readonly Dictionary<Permanent, List<DefinedStaticEffect>> _selfAbilityGrants =
        new(ReferenceEqualityComparer.Instance);
    private List<DefinedStaticEffect>? _conditionalTriggers;
    private bool _syncingAbilityGrants;

    // CR 603.2. A granted trigger can become available between two instructions of
    // a resolving spell. Discover it before taking the trigger manager's snapshot.
    internal void SyncConditionalTriggers(TriggerManager manager)
    {
        if (_conditionalTriggers is not { Count: > 0 } || _observing || _syncingAbilityGrants) return;
        _syncingAbilityGrants = true;
        try
        {
            Layers.CharacteristicsView? view = null;
            foreach (var effect in _conditionalTriggers)
            {
                Sync(effect, effect.Grant!, ref view);
                // A fork can already hold the granted object when its new manager is wired.
                if (effect.SelfGrant!.Ability is ITriggeredAbility trigger && effect.GrantedTo(effect.Anchor).Count != 0)
                    manager.RegisterTriggeredAbility(trigger);
            }
        }
        finally { _desiredBearers?.Clear(); _syncingAbilityGrants = false; }
    }

    private void TrackSelfAbilityGrant(ContinuousEffect effect)
    {
        if (effect is not DefinedStaticEffect { Grant: not null, Def.Affects: SourceSelector } self) return;
        if (!_selfAbilityGrants.TryGetValue(self.Anchor, out var grants))
            _selfAbilityGrants.Add(self.Anchor, grants = []);
        grants.Add(self);
        if (self.SelfGrant?.Ability is ITriggeredAbility) (_conditionalTriggers ??= []).Add(self);
    }

    private void UntrackSelfAbilityGrant(ContinuousEffect effect)
    {
        if (effect is not DefinedStaticEffect self || !_selfAbilityGrants.TryGetValue(self.Anchor, out var grants)) return;
        if (self.SelfGrant?.Ability is ITriggeredAbility) _conditionalTriggers?.Remove(self);
        if (grants.Remove(self) && grants.Count == 0) _selfAbilityGrants.Remove(self.Anchor);
    }

    internal void UpdateSelfGrant(Permanent source, ConditionalSelfGrant ability, bool removing = false)
    {
        var current = _selfAbilityGrants.GetValueOrDefault(source)?.Find(effect => ReferenceEquals(effect.SelfGrant, ability));
        if (!removing && ability.WorksFrom(source.Zone))
        {
            if (current is null) Register(ability.EffectOn(source));
        }
        else if (current is not null) Unregister(current);
    }

    // CR 611.3a. Reading an ability before the next characteristic pass must
    // see the same conditional grant as that pass, even within the same step.
    internal void SyncSelfAbilityGrants(Permanent source)
    {
        if (_observing || _syncingAbilityGrants || _selfAbilityGrants.Count == 0
            || !_selfAbilityGrants.TryGetValue(source, out var effects)) return;

        _syncingAbilityGrants = true;
        try
        {
            Layers.CharacteristicsView? view = null;
            foreach (var effect in effects) Sync(effect, effect.Grant!, ref view);
        }
        finally { _desiredBearers?.Clear(); _syncingAbilityGrants = false; }
    }

    internal IReadOnlyList<IAbility> ApplySelfGrantedKeywordChanges(Permanent source, IReadOnlyList<IAbility> abilities)
    {
        if (_observing || _syncingAbilityGrants || SelfGrantedKeywords(source) is not { } granted) return abilities;
        var effective = EffectiveKeywords(source);
        return granted.OfType<KeywordAbility>().All(kw => effective.Contains(kw.Keyword)) ? abilities
            : abilities.Where(a => a is not KeywordAbility kw || !granted.Contains(a) || effective.Contains(kw.Keyword))
                .ToList().AsReadOnly();
    }

    private HashSet<IAbility>? SelfGrantedKeywords(Permanent source)
    {
        if (_selfAbilityGrants.Count == 0 || !_selfAbilityGrants.TryGetValue(source, out var effects)) return null;
        HashSet<IAbility>? granted = null;
        foreach (var effect in effects)
            foreach (var ability in effect.GrantedTo(source))
                if (ability is KeywordAbility)
                    (granted ??= new(ReferenceEqualityComparer.Instance)).Add(ability);
        return granted;
    }
}
