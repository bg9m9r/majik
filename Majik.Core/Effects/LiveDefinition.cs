using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Layers;
using Majik.Core.Players;
using Majik.Core.Targeting;
using Majik.Core.ValueObjects;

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
            ReferenceEquals(scope.Source?.AttachedTo, permanent) && Matches(attached.Filter, scope, permanent),
        ZoneSelector zone => permanent.Zone == zone.Zone && Matches(zone.Filter, scope, permanent),
        _ => throw Refused(selector),
    };

    public static bool Matches(ObjectFilter filter, in LiveScope scope, Card obj) => filter switch
    {
        ObjectFilter.AnyObject => true,
        ObjectFilter.HasCardType f => LiveRead.HasType(obj, f.Type),
        ObjectFilter.HasCardSubtype f => CurrentTypes.HasSubtype(obj, f.Subtype),
        ObjectFilter.HasCardSupertype f => LiveRead.HasSupertype(obj, f.Supertype),
        ObjectFilter.HasColor f => LiveRead.Colors(obj).Contains(f.Color),
        ObjectFilter.WithKeyword f => obj is Permanent permanent && permanent.HasEffectiveKeyword(f.Keyword),
        ObjectFilter.ControlledByYou => ReferenceEquals(obj.Controller, scope.You),
        ObjectFilter.NotTheSource => !ReferenceEquals(obj, scope.Source),
        ObjectFilter.And f => Matches(f.A, scope, obj) && Matches(f.B, scope, obj),
        ObjectFilter.Or f => Matches(f.A, scope, obj) || Matches(f.B, scope, obj),
        ObjectFilter.Not f => !Matches(f.A, scope, obj),
        ObjectFilter.IsAToken => obj is Permanent { IsToken: true },
        ObjectFilter.IsTappedNow => obj is Permanent { IsTapped: true },
        ObjectFilter.IsAttackingNow => obj is Permanent permanent && permanent.IsAttacking(),
        ObjectFilter.InYourTurn => scope.Effects?.ActivePlayer is { } active && ReferenceEquals(active, scope.You),
        ObjectFilter.OwnedByTheController => ReferenceEquals(obj.Owner, scope.You),
        ObjectFilter.SourceCounters f => Within(scope.Source?.Counters.Count(f.Kind) ?? 0, f.Min, f.Max),
        ObjectFilter.IsTheAttachedHost => ReferenceEquals(scope.Source?.AttachedTo, obj),
        ObjectFilter.SharesTypeWithHost => SharesCreatureType(scope.Source?.AttachedTo, obj),
        _ => throw Refused(filter),
    };

    public static int Evaluate(Quantity quantity, in LiveScope scope) => quantity switch
    {
        Quantity.Constant q => q.Value,
        Quantity.CountOf { Selector: ZoneSelector zone } => Count(zone, scope),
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

    /// <summary>The keywords of an ability change, the part of it the legacy working set holds.</summary>
    public static void Apply(AbilityChange change, PermanentCharacteristics chars)
    {
        if (change is not AbilityChange.AddAbilities add) throw Refused(change);
        foreach (var added in add.Added)
            if (added is AbilityDef.Keyword keyword) chars.Keywords.Add(keyword.Name);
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
