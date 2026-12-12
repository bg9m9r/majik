using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Layers;
using Majik.Core.Zones;

namespace Majik.Core.Effects;

/// <summary>
/// What a permanent has lost of its abilities (CR 613.1f, 305.7, 708.2). This is the one place that is
/// worked out; everything else reads the permanent's ability list (<see cref="Card.Abilities"/>,
/// <see cref="Card.IsOnUpFace"/>), which asks here. A new mechanism that needs to know whether a
/// permanent still has an ability asks the list for the ability object, never this.
/// </summary>
public sealed partial class ContinuousEffectsService
{
    // The registered effects that can take an ability away. Nearly always empty, which is what keeps
    // reading a permanent's abilities cheap.
    private readonly List<ContinuousEffect> _abilityTakers = new();

    /// <summary>False when no registered effect can take any permanent's abilities.</summary>
    internal bool CanTakeAbilities => _abilityTakers.Count > 0;

    private void NoteAbilityTaker(ContinuousEffect effect)
    {
        if (DefinedEffects.RemovesAllAbilities(effect)
            || effect is IDefinedEffect data && SetsLandTypes(data.Def))
            _abilityTakers.Add(effect);
    }

    /// <summary>What <paramref name="permanent"/> has lost now; null for nothing.</summary>
    internal AbilityLoss? LossOf(Permanent permanent)
    {
        var removed = LatestRemovalOf(permanent);
        var retyped = CanTakeAbilities && permanent.Zone == ZoneType.Battlefield && LosesRulesTextAbilities(permanent);
        if (removed is null && !retyped && !permanent.IsFaceDown) return null;

        var kept = permanent.FaceDownAbilitiesKept(removed is not null);
        foreach (var effect in _effects)
        {
            // CR 707.2 — an ability a copy effect gives is a copiable value: it goes with the printed ones.
            if (DefinedEffects.GrantOf(effect) is not { IsCopiedValue: false } grant) continue;
            // CR 613.7 — what a later effect gives stays, and so does what the removing effect itself
            // gives ("loses all other abilities"). CR 305.7 takes no granted ability.
            if (removed is { } began && began.CompareTo(effect.Timestamp) > 0) continue;
            if (grant.On(permanent) is { Count: > 0 } given)
                (kept ??= new(ReferenceEqualityComparer.Instance)).UnionWith(given);
        }
        return new AbilityLoss(removed is not null, kept);
    }

    /// <summary>When the latest "loses all abilities" that applies to <paramref name="permanent"/> began.</summary>
    private Timestamp? LatestRemovalOf(Permanent permanent)
    {
        if (!CanTakeAbilities || permanent.Zone != ZoneType.Battlefield) return null;
        Timestamp? latest = null;
        foreach (var effect in _abilityTakers)
        {
            if (!DefinedEffects.RemovesAllAbilities(effect) || !effect.IsLive() || !effect.AppliesTo(permanent)) continue;
            if (latest is { } seen && effect.Timestamp.CompareTo(seen) <= 0) continue;
            if (!IsStopped(effect)) latest = effect.Timestamp;
        }
        return latest;
    }

    /// <summary>CR 613.8a: a removal that is a static ability's effect does not exist once another removal,
    /// applied first, has taken that ability.</summary>
    private bool IsStopped(ContinuousEffect removal) => CanBeStopped(removal) && !RemovalsThatApply().Contains(removal);

    // CR 613.6: an effect that began in an earlier layer goes on, and one a spell or ability made is its own.
    private static bool CanBeStopped(ContinuousEffect removal) =>
        removal.Layer >= Layer.Abilities && removal.StaticAbilityOf is not null;

    /// <summary>
    /// The "loses all abilities" effects that apply, in the order of CR 613.8: one waits for every other that
    /// could take the ability it comes from, unless the two are in a loop (613.8b), and otherwise the
    /// timestamps decide. One that takes its own source's ability has begun to apply and goes on (613.6).
    /// </summary>
    private List<ContinuousEffect> RemovalsThatApply()
    {
        var waiting = _abilityTakers.Where(e => DefinedEffects.RemovesAllAbilities(e) && e.IsLive())
            .OrderBy(e => e.Timestamp).ToList();
        var applied = new List<ContinuousEffect>();
        while (waiting.Count > 0)
        {
            var next = waiting.First(e => waiting.All(other => !Stops(other, e) || DependsOn(other, e, [])));
            applied.Add(next);
            waiting.RemoveAll(e => ReferenceEquals(e, next) || Stops(next, e));
        }
        return applied;

        static bool Stops(ContinuousEffect by, ContinuousEffect effect) =>
            !ReferenceEquals(by, effect) && CanBeStopped(effect) && by.AppliesTo(effect.StaticAbilityOf!);

        bool DependsOn(ContinuousEffect effect, ContinuousEffect on, HashSet<ContinuousEffect> seen) =>
            seen.Add(effect) && (Stops(on, effect) || waiting.Any(by => Stops(by, effect) && DependsOn(by, on, seen)));
    }

    /// <summary>
    /// CR 613.6, 611.3 — the one answer to "does this effect stop because an
    /// object lost all abilities". Only the effect of that object's own static
    /// ability does (<see cref="ContinuousEffect.StaticAbilityOf"/>): one a
    /// spell or ability created exists on its own (CR 611.2), whatever its
    /// <see cref="ContinuousEffect.Source"/> says. And only one that starts in
    /// layer 6 or later: an effect that already applied in layers 1-5 goes on
    /// applying after its ability is removed (Magus of the Moon under Dress
    /// Down). A "loses all abilities" may take its own source's ability and
    /// goes on; another that is applied first stops it (<see cref="RemovalsThatApply"/>).
    /// </summary>
    private bool IsLost(ContinuousEffect effect) =>
        CanTakeAbilities
        && effect.Layer >= Layer.Abilities
        && effect.StaticAbilityOf is Permanent bearer
        && (DefinedEffects.RemovesAllAbilities(effect) ? IsStopped(effect) : LatestRemovalOf(bearer) is not null
            || effect is DefinedStaticEffect { SelfGrant: not null } && LosesRulesTextAbilities(bearer));
}
