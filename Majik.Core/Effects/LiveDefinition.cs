using System.Collections.Immutable;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Combat;
using Majik.Core.Game;
using Majik.Core.Layers;
using Majik.Core.Players;
using Majik.Core.Targeting;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.Effects;

/// <summary>
/// #4588 — the data of a definition read from the live game, for the legacy
/// service, which applies a <see cref="ContinuousEffectDef"/> until the game's
/// reads switch to the layer engine (step 6.10, #4592); this file goes with the
/// service. The engine's own reading is on the kinds themselves and reads no
/// game. A kind with no case here, a function among them, is refused.
/// </summary>
internal static class LiveDefinition
{
    /// <summary>Whether <paramref name="selector"/> picks <paramref name="permanent"/>.</summary>
    public static bool Picks(Selector selector, in LiveScope scope, Permanent permanent) => selector switch
    {
        SourceSelector source => ReferenceEquals(permanent, scope.Source) && Matches(source.Filter, scope, permanent),
        AttachedToSelector attached =>
            ReferenceEquals(scope.HostOfSource, permanent) && Matches(attached.Filter, scope, permanent),
        ZoneSelector zone => permanent.Zone == zone.Zone && Matches(zone.Filter, scope, permanent),
        _ => throw Refused(selector),
    };

    /// <summary>Whether <see cref="Matches"/> can read this whole filter from the live game.</summary>
    public static bool Supports(ObjectFilter? filter) => filter switch
    {
        ObjectFilter.And f => Supports(f.A) && Supports(f.B),
        ObjectFilter.Or f => Supports(f.A) && Supports(f.B),
        ObjectFilter.Not f => Supports(f.A),
        ObjectFilter.WithAttached f => Supports(f.Attachment),
        ObjectFilter.YouControlOne f => Supports(f.Matching),
        ObjectFilter.AnyObject or ObjectFilter.HasCardType or ObjectFilter.HasCardSubtype or ObjectFilter.HasCardSupertype
            or ObjectFilter.SourceIsAttached or ObjectFilter.IsAttachedToTheSource or ObjectFilter.UnspentManaBelow
            or ObjectFilter.DevotionBelow or ObjectFilter.HasColor or ObjectFilter.WithKeyword or ObjectFilter.PowerCompared
            or ObjectFilter.ControlledByYou or ObjectFilter.NotTheSource or ObjectFilter.HasChosenCreatureType
            or ObjectFilter.IsAToken or ObjectFilter.IsTappedNow or ObjectFilter.IsMonstrous or ObjectFilter.IsAttackingNow or ObjectFilter.Blocking
            or ObjectFilter.IsBlockedNow or ObjectFilter.HasName or ObjectFilter.SharesTheSourcesName
            or ObjectFilter.IsAttackingAlone or ObjectFilter.BlocksSource or ObjectFilter.IsCommander or ObjectFilter.ExactPt
            or ObjectFilter.InYourTurn or ObjectFilter.NoSpellCastByYouThisTurn or ObjectFilter.OwnedByTheController
            or ObjectFilter.SourceCounters or ObjectFilter.WithCounters or ObjectFilter.IsTheAttachedHost
            or ObjectFilter.SharesTypeWithHost => true,
        _ => false,
    };

    public static bool Matches(ObjectFilter filter, in LiveScope scope, Card obj) => filter switch
    {
        ObjectFilter.AnyObject => true,
        ObjectFilter.HasCardType f => scope.BeforeTypeLayer
            ? ContinuousEffectsService.SeedHasType(obj, f.Type)
            : LiveRead.HasType(obj, f.Type),
        ObjectFilter.HasCardSubtype f => scope.BeforeTypeLayer
            ? ContinuousEffectsService.SeedHasSubtype(obj, f.Subtype)
            : CurrentTypes.HasSubtype(obj, f.Subtype),
        ObjectFilter.HasCardSupertype f => scope.BeforeTypeLayer
            ? ContinuousEffectsService.SeedHasSupertype(obj, f.Supertype)
            : LiveRead.HasSupertype(obj, f.Supertype),
        ObjectFilter.SourceIsAttached => scope.Source?.AttachedTo is not null,
        ObjectFilter.YouControlOne f => YouControl(f.Matching, scope),
        ObjectFilter.IsAttachedToTheSource => obj is Permanent { AttachedTo: { } host } && ReferenceEquals(host, scope.Source),
        ObjectFilter.UnspentManaBelow f => (long)Evaluate(f.Amount, scope) - (f.Relative == null ? 0 : Evaluate(f.Relative, scope)) < f.Threshold,
        ObjectFilter.DevotionBelow f => Devotion.To(scope.You, f.Colors.AsSpan()) < f.Threshold,
        ObjectFilter.HasColor f => LiveRead.Colors(obj).Contains(f.Color),
        ObjectFilter.WithKeyword f => obj is Permanent permanent && permanent.HasEffectiveKeyword(f.Keyword),
        ObjectFilter.PowerCompared f => obj is Permanent strong && strong.IsEffectivelyCreature() // a noncreature has no power (CR 208.3)
            && (f.AtLeast ? strong.GetEffectivePower() >= f.Value : strong.GetEffectivePower() <= f.Value),
        ObjectFilter.ControlledByYou => ReferenceEquals(obj.Controller, scope.You),
        // CR 400.7: a source that left and came back is another object than the one the ability is from.
        ObjectFilter.NotTheSource => scope.SourceHasLeft || !ReferenceEquals(obj, scope.CostSource ?? scope.Source),
        ObjectFilter.IsSuspected => throw ObjectFilter.IsSuspected.Unsupported(),
        ObjectFilter.HasChosenCreatureType => (scope.CostSource ?? scope.Source) is { } source
            && CreatureTypes.ChosenSubtypeFor(source) is { } type && CurrentTypes.HasSubtype(obj, type),
        ObjectFilter.And f => Matches(f.A, scope, obj) && Matches(f.B, scope, obj),
        ObjectFilter.Or f => Matches(f.A, scope, obj) || Matches(f.B, scope, obj),
        ObjectFilter.Not f => !Matches(f.A, scope, obj),
        ObjectFilter.IsAToken => obj is Permanent { IsToken: true },
        ObjectFilter.IsTappedNow => obj is Permanent { IsTapped: true },
        ObjectFilter.IsMonstrous => obj is Permanent { Zone: ZoneType.Battlefield, IsMonstrous: true },
        ObjectFilter.IsAttackingNow => obj is Permanent permanent && permanent.IsAttacking(),
        ObjectFilter.Blocking => obj is Permanent blocker && blocker.IsBlocking(),
        ObjectFilter.IsBlockedNow => obj is Permanent blocked && blocked.IsBlocked(),
        ObjectFilter.HasName f => CardNames.Has(obj, f.Name),
        ObjectFilter.SharesTheSourcesName => CardNames.Current(obj).Shares(scope.NamesOfSource),
        ObjectFilter.WithAttached f => obj is Permanent bearer && AnyMatches(bearer.Attachments, f.Attachment, scope),
        ObjectFilter.IsAttackingAlone => obj is Permanent attacker && CombatStatus.Of(attacker)?.IsAttackingAlone(attacker) == true,
        ObjectFilter.BlocksSource => obj is Permanent blocker && (scope.TargetSource ?? scope.Source?.Ref) is { } source
            && CombatStatus.Of(blocker)?.AttackerRefsBlockedBy(blocker).Contains(source) == true,
        ObjectFilter.IsCommander => (obj.Controller ?? obj.Owner)?.Game?.Commanders.IsCommander(obj) == true,
        ObjectFilter.ExactPt f => obj is Permanent creature && creature.IsEffectivelyCreature()
            && creature.GetEffectivePower() == f.Power && creature.GetEffectiveToughness() == f.Toughness,
        ObjectFilter.InYourTurn => scope.Effects?.ActivePlayer is { } active && ReferenceEquals(active, scope.You),
        ObjectFilter.NoSpellCastByYouThisTurn => scope.You is { SpellsCastThisTurn: 0 },
        ObjectFilter.OwnedByTheController => ReferenceEquals(obj.Owner, scope.You),
        ObjectFilter.SourceCounters f => Within(scope.Source?.Counters.Count(f.Kind) ?? 0, f.Min, f.Max),
        ObjectFilter.WithCounters f => obj is Permanent counted
            && (f.Kind is { } kind ? counted.Counters.Count(kind) > 0 : counted.Counters.HasAny),
        ObjectFilter.IsTheAttachedHost => ReferenceEquals(scope.HostOfSource, obj),
        ObjectFilter.SharesTypeWithHost => SharesCreatureType(scope.HostOfSource, obj),
        _ => throw Refused(filter),
    };

    private static bool AnyMatches(IReadOnlyList<Permanent> attachments, ObjectFilter filter, in LiveScope scope)
    {
        foreach (var attached in attachments)
            if (Matches(filter, scope, attached)) return true;
        return false;
    }

    public static int Evaluate(Quantity quantity, in LiveScope scope) => quantity switch
    {
        Quantity.Constant q => q.Value,
        Quantity.CountOf { Selector: ZoneSelector zone } => Count(zone, scope),
        Quantity.UnspentMana q => q.Count(scope.You?.ManaPool.Counts ?? default),
        Quantity.LifeOfYou => LifeOf(scope.You),
        Quantity.Sum q => Evaluate(q.A, scope) + Evaluate(q.B, scope),
        Quantity.Negated q => -Evaluate(q.A, scope),
        Quantity.SourceCounterCount q => scope.Source?.Counters.Count(q.Kind) ?? 0,
        Quantity.BandedByCounters q => q.At(scope.Source?.Counters.Count(q.Kind) ?? 0),
        _ => throw Refused(quantity),
    };

    /// <summary><see cref="Evaluate"/> for an effect of <paramref name="source"/>.</summary>
    public static int In(this Quantity quantity, Permanent source) =>
        Evaluate(quantity, new LiveScope(source, source.Controller ?? source.Owner, source.ActiveEffects));

    /// <summary>An ability change to what the legacy working set holds of an
    /// object's abilities (CR 613.1f): its keywords and, for a removal of all of
    /// them, the power and toughness abilities that would apply in layers 7a and
    /// 7c (613.4a, 613.4c).</summary>
    public static void Apply(AbilityChange change, PermanentCharacteristics chars)
    {
        switch (change)
        {
            case AbilityChange.AddAbilities add:
                foreach (var added in add.Added)
                {
                    // The view's other kinds have no place in the working set:
                    // their ability objects are on the permanent (step 9.1).
                    if (added is not AbilityDef.Keyword keyword) continue;
                    // A grant with an attached ability object can already be in the seed.
                    if (keyword.Name.Equals(Combat.Flanking.Keyword, StringComparison.OrdinalIgnoreCase))
                        chars.Keywords.AddInstance(keyword.Name);
                    else
                        chars.Keywords.Add(keyword.Name);
                    // The seed has the number already while the granted object is on the permanent.
                    if (keyword.Value is { } value && !chars.KeywordValues.Contains((keyword.Name, value)))
                        chars.KeywordValues.Add((keyword.Name, value));
                }
                break;
            case AbilityChange.RemoveKeywordAbility remove:
                chars.Keywords.Remove(remove.Keyword);
                break;
            case AbilityChange.RemoveAllAbilities:
                chars.ClearKeywords();
                if (chars is not CreatureCharacteristics creature) break;
                creature.CharacteristicPowerToughness = null;
                creature.PowerToughnessModifier = null;
                break;
            default:
                throw Refused(change);
        }
    }

    /// <summary>CR 613.2a, 707.2 — the copiable values replace the object's own,
    /// on the legacy working set.</summary>
    public static void Apply(CopySpec copy, PermanentCharacteristics chars, AbilityOrigin? exceptionsFrom = null)
    {
        var values = copy.Values;
        chars.Names = values.Names;
        chars.ManaCost = values.ManaCost;
        Replace(chars.Types, values.Types);
        Replace(chars.Subtypes, values.Subtypes);
        Replace(chars.Supertypes, values.Supertypes);
        Replace(chars.Colors, values.Colors);
        chars.ClearKeywords();
        // CR 707.2, 707.9a — the copied keywords are the object's own; what the copy
        // effect's exceptions add is added, by the object the effect came from.
        foreach (var keyword in values.Keywords)
            if (!copy.ExceptionKeywords.Contains(keyword, StringComparer.OrdinalIgnoreCase)) chars.Keywords.AddInstance(keyword);
        chars.Keywords.Applying = exceptionsFrom;
        foreach (var keyword in copy.ExceptionKeywords) chars.Keywords.Add(keyword);
        chars.Keywords.Applying = null;
        chars.KeywordValues.AddRange(copy.KeywordValues);
        if (chars is not CreatureCharacteristics creature) return;
        creature.Power = values.Power ?? 0;
        creature.Toughness = values.Toughness ?? 0;
        creature.CharacteristicPowerToughness = copy.DefinedPowerToughness;
        creature.PowerToughnessModifier = copy.PowerToughnessModifier;
    }

    private static void Replace<T>(ISet<T> set, IEnumerable<T> values)
    {
        set.Clear();
        set.UnionWith(values);
    }

    /// <summary>A change to the type line (CR 613.1d), on the legacy working set.
    /// A new land type takes the land's abilities too (CR 305.7): its keywords leave the set here,
    /// and a later grant adds its own again; the ability objects are the permanent's list's business.</summary>
    public static void Apply(TypeChange change, PermanentCharacteristics chars)
    {
        switch (change)
        {
            case TypeChange.AddTypes add:
                chars.Types.UnionWith(add.Types);
                chars.Subtypes.UnionWith(add.Subtypes);
                chars.Supertypes.UnionWith(add.Supertypes);
                break;
            case TypeChange.RemoveTypes remove:
                chars.Types.ExceptWith(remove.Types);
                chars.Subtypes.ExceptWith(remove.Subtypes);
                chars.Supertypes.ExceptWith(remove.Supertypes);
                break;
            case TypeChange.SetLandSubtypes land:
                chars.Subtypes.RemoveWhere(LandSubtypes.All.Contains);
                chars.Subtypes.UnionWith(land.LandTypes);
                chars.ClearKeywords();
                break;
            default:
                throw Refused(change);
        }
    }

    /// <summary>A change of colours (CR 613.1e, 105.3), on the legacy working set.</summary>
    public static void Apply(ColorChange change, PermanentCharacteristics chars)
    {
        switch (change)
        {
            case ColorChange.SetColors set:
                chars.Colors.Clear();
                chars.Colors.UnionWith(set.Colors);
                break;
            case ColorChange.AddColors add:
                chars.Colors.UnionWith(add.Colors);
                break;
            default:
                throw Refused(change);
        }
    }

    /// <summary>The number of objects of the live game <paramref name="selector"/> picks.</summary>
    private static int Count(ZoneSelector selector, in LiveScope scope)
    {
        var count = 0;
        foreach (var player in scope.Players)
        {
            var cards = player.Zones.GetZone(selector.Zone).CardsView;
            for (var i = 0; i < cards.Count; i++)
                if (cards[i] is Card card && Matches(selector.Filter, scope, card)) count++;
        }
        return count;
    }

    private static bool YouControl(ObjectFilter matching, in LiveScope scope)
    {
        if (scope.You is not { } you) return false;
        var cards = you.Zones.Battlefield.CardsView;
        for (var i = 0; i < cards.Count; i++)
            if (cards[i] is Card card && Matches(matching, scope, card)) return true;
        return false;
    }

    private static bool SharesCreatureType(Permanent? host, Card obj)
    {
        if (host is null) return false;
        foreach (var subtype in CurrentTypes.Subtypes(host))
            if (CreatureTypes.IsCreatureType(subtype) && CurrentTypes.HasSubtype(obj, subtype)) return true;
        return false;
    }

    private static bool Within(int count, int min, int max) => count >= min && count <= max;

    private static int LifeOf(Player? you)
    {
        return you?.LifeTotal ?? 0;
    }

    private static NotSupportedException Refused(object kind) =>
        new($"The legacy service does not read {kind.GetType().Name} from the game.");
}
