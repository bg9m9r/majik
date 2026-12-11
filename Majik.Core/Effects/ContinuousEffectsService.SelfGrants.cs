using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Targeting;

namespace Majik.Core.Effects;

public sealed partial class ContinuousEffectsService
{
    private readonly Dictionary<Permanent, List<DefinedStaticEffect>> _selfAbilityGrants =
        new(ReferenceEqualityComparer.Instance);
    private bool _syncingAbilityGrants;

    private void TrackSelfAbilityGrant(ContinuousEffect effect)
    {
        if (effect is not DefinedStaticEffect { Grant: not null, Def.Affects: SourceSelector } self) return;
        if (!_selfAbilityGrants.TryGetValue(self.Anchor, out var grants))
            _selfAbilityGrants.Add(self.Anchor, grants = []);
        grants.Add(self);
    }

    private void UntrackSelfAbilityGrant(ContinuousEffect effect)
    {
        if (effect is not DefinedStaticEffect self || !_selfAbilityGrants.TryGetValue(self.Anchor, out var grants)) return;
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
            foreach (var effect in effects) Sync(effect, effect.Grant!);
        }
        finally { _syncingAbilityGrants = false; }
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
