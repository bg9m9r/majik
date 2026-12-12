using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Layers;
using Majik.Core.Targeting;

namespace Majik.Core.Effects;

/// <summary>
/// CR 613.1f — an ability a layer 6 effect gives: what the view holds
/// (<see cref="Def"/>) and how the ability object on the bearer is made. The
/// object is needed until activation, triggers and static abilities read the
/// view (structural step 9.1); it is made for each bearer, so its source and
/// controller are the bearer and the bearer's controller (CR 113.7, 113.8).
/// </summary>
public sealed record GrantedAbility(AbilityDef Def, Func<Permanent, IReadOnlyList<IAbility>> Build)
{
    /// <summary>"Has [keyword]", with its number when it has one ("ward {1}").</summary>
    public static GrantedAbility Keyword(string name, int? value = null)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Keyword required", nameof(name));
        return new(new AbilityDef.Keyword(name) { Value = value },
            bearer => [new KeywordAbility(name, bearer, bearer.Controller ?? bearer.Owner!, arg: value)]);
    }

    /// <summary>"Has protection from [quality]" (CR 702.16).</summary>
    public static GrantedAbility Protection(string quality) =>
        new(new AbilityDef.Other($"protection from {quality}"), _ => [new ProtectionAbility(quality)]);

    /// <summary>An activated ability, a mana ability included (CR 602, 605).</summary>
    public static GrantedAbility Activated(string text, Func<Permanent, IAbility> build) =>
        new(new AbilityDef.Activated(text), bearer => [build(bearer)]);

    /// <summary>"Has ward [cost]" (CR 702.21a): the keyword and the triggered
    /// ability it stands for (CR 702.21b), each the bearer's own (CR 113.8): a
    /// ward that is only the keyword counters nothing.</summary>
    public static GrantedAbility Ward(int amount)
    {
        if (amount < 1) throw new ArgumentOutOfRangeException(nameof(amount));
        return new(new AbilityDef.Keyword("Ward") { Value = amount },
            bearer =>
            [
                new KeywordAbility("Ward", bearer, bearer.Controller ?? bearer.Owner!, arg: amount),
                Majik.Core.Keywords.WardTriggerWiring.Build(
                    new Majik.Core.Keywords.WardEffect(bearer, Majik.Core.ValueObjects.ManaCost.Parse($"{{{amount}}}")),
                    bearer.Controller ?? bearer.Owner!),
            ]);
    }

    /// <summary>Several activated abilities one clause gives ("add one mana of any color").</summary>
    public static GrantedAbility ActivatedSet(string text, Func<Permanent, IReadOnlyList<IAbility>> build) =>
        new(new AbilityDef.Activated(text), build);

    /// <summary>A triggered ability (CR 603).</summary>
    public static GrantedAbility Triggered(string text, Func<Permanent, IAbility> build) =>
        new(new AbilityDef.Triggered(text), bearer => [build(bearer)]);

    /// <summary>An ability object made before the grant (a copy's, CR 707.2; a
    /// resolving effect's), named by <paramref name="text"/>.</summary>
    public static GrantedAbility Of(IAbility ability, string text)
    {
        ArgumentNullException.ThrowIfNull(ability);
        AbilityDef def = ability switch
        {
            KeywordAbility keyword => new AbilityDef.Keyword(keyword.Keyword) { Value = keyword.Arg },
            ITriggeredAbility => new AbilityDef.Triggered(text),
            IActivatedAbility or IManaAbility or LoyaltyAbility => new AbilityDef.Activated(text),
            _ => new AbilityDef.Other(text),
        };
        return new(def, _ => [ability]);
    }

    /// <summary>Any other ability, as it is built.</summary>
    public static GrantedAbility Other(string text, Func<Permanent, IAbility> build) =>
        new(new AbilityDef.Other(text), bearer => [build(bearer)]);
}

/// <summary>
/// The ability objects one grant has put on its bearers (until step 9.1). It
/// holds no layer behaviour: what the grant does to characteristics is the
/// definition of the effect that carries it, and which objects should have the
/// abilities is that definition's selector, asked by
/// <see cref="ContinuousEffectsService.SyncAbilityGrants()"/>.
/// </summary>
internal sealed class AbilityGrant
{
    private sealed record Held(IReadOnlyList<IAbility> Abilities, TriggerManager? RegisteredWith);

    private readonly Dictionary<Permanent, Held> _bearers = new(ReferenceEqualityComparer.Instance);
    private IReadOnlyList<object> _lastBuiltFrom = [];

    public AbilityGrant(GrantedAbility ability) => Ability = ability ?? throw new ArgumentNullException(nameof(ability));

    public GrantedAbility Ability { get; }

    /// <summary>The permanents a group grant looks at; null for every permanent of the game.</summary>
    public Func<IEnumerable<Permanent>>? Candidates { get; init; }

    /// <summary>Where a granted triggered ability is registered; null for the bearer's game's.</summary>
    public TriggerManager? Triggers { get; init; }

    /// <summary>The objects the abilities are read from ("all activated abilities
    /// of the cards exiled with it", CR 607.2a). A change makes them again.</summary>
    public Func<IReadOnlyList<object>>? BuiltFrom { get; init; }

    /// <summary>A condition of the ability, asked of the permanent that has the
    /// static ability, that is no fact of the board (a Class's level, CR 716).</summary>
    public Func<Permanent, bool>? While { get; init; }

    /// <summary>The ability is one a copy effect gives (CR 707.2): a copiable
    /// value, which every "loses all abilities" removes, whenever it began.</summary>
    public bool IsCopiedValue { get; init; }

    public IReadOnlyCollection<Permanent> Bearers => _bearers.Keys;

    public IReadOnlyList<IAbility> On(Permanent bearer) =>
        _bearers.TryGetValue(bearer, out var held) ? held.Abilities : [];

    // These mutations can be ruled out by a declarative selector. A new selector,
    // custom candidate source or ability builder input takes the conservative path.
    internal GrantMutation Reads(Selector selector) =>
        Candidates is not null || While is not null || BuiltFrom is not null ? GrantMutation.All : selector switch
        {
            ZoneSelector zone => Reads(zone.Filter),
            SourceSelector source => Reads(source.Filter),
            AttachedToSelector attached => Reads(attached.Filter),
            _ => GrantMutation.All,
        };

    private static GrantMutation Reads(ObjectFilter filter) => filter switch
    {
        ObjectFilter.And both => Reads(both.A) | Reads(both.B),
        ObjectFilter.Or either => Reads(either.A) | Reads(either.B),
        ObjectFilter.Not negated => Reads(negated.A),
        ObjectFilter.YouControlOne any => Reads(any.Matching),
        ObjectFilter.WithAttached attached => Reads(attached.Attachment),
        ObjectFilter.SourceCounters or ObjectFilter.WithCounters => GrantMutation.Counters,
        ObjectFilter.WithKeyword => GrantMutation.Keywords,
        ObjectFilter.IsTappedNow => GrantMutation.Tapped,
        ObjectFilter.NoSpellCastByYouThisTurn => GrantMutation.SpellsCast,
        ObjectFilter.AnyObject or ObjectFilter.HasCardType or ObjectFilter.HasCardSubtype
            or ObjectFilter.HasCardSupertype or ObjectFilter.HasColor or ObjectFilter.ControlledByYou
            or ObjectFilter.OwnedByTheController or ObjectFilter.NotTheSource or ObjectFilter.HasName
            or ObjectFilter.SharesTheSourcesName => GrantMutation.None,
        _ => GrantMutation.All,
    };

    /// <summary>Makes the bearers exactly <paramref name="desired"/> (CR 611.3a).</summary>
    public void Reconcile(HashSet<Permanent> desired)
    {
        if (_refresh)
        {
            _refresh = false;
            RevokeAll();
        }
        if (BuiltFrom is not null)
        {
            var from = BuiltFrom();
            if (!from.SequenceEqual(_lastBuiltFrom, ReferenceEqualityComparer.Instance))
            {
                RevokeAll();
                _lastBuiltFrom = from.ToList();
            }
        }

        // Dictionary supports removing the current entry during enumeration.
        foreach (var bearer in _bearers.Keys)
            if (!desired.Contains(bearer)) RevokeFrom(bearer);

        foreach (var bearer in desired)
            if (!_bearers.ContainsKey(bearer)) GiveTo(bearer);
    }

    private bool _refresh;
    internal void RequestRefresh() => _refresh = true;

    public void RevokeAll()
    {
        if (_bearers.Count == 0) return;
        foreach (var bearer in _bearers.Keys.ToList()) RevokeFrom(bearer);
    }

    private void GiveTo(Permanent bearer)
    {
        var abilities = Ability.Build(bearer);
        // CR 113.7, 113.8 — a granted ability is the bearer's. A triggered or
        // mana ability reads "you" off its source as it is used, so any other
        // source would leave it with that object's controller (#5204).
        foreach (var ability in abilities)
        {
            var source = ability switch
            {
                ITriggeredAbility t => t.Source,
                IActivatedAbility a => a.Source,
                IManaAbility m => m.Source,
                _ => bearer,
            };
            if (!ReferenceEquals(source, bearer))
                throw new InvalidOperationException(
                    $"An ability granted to {bearer.Name} must have it as its source: {Ability.Def}");
        }
        _bearers[bearer] = new Held(abilities, Attach(bearer, abilities, Triggers));
    }

    internal static TriggerManager? Attach(Permanent bearer, IReadOnlyList<IAbility> abilities, TriggerManager? manager)
    {
        TriggerManager? registeredWith = null;
        foreach (var ability in abilities)
        {
            bearer.AddAbility(ability);
            // CR 603.2 — a granted triggered ability triggers like any other: the
            // bearer changes no zone as it gains it, so the trigger manager's
            // binding by zone never sees it (#4942).
            if (ability is ITriggeredAbility triggered
                && triggered.ActiveZones.Contains(bearer.Zone)
                && (manager ?? (bearer.Controller ?? bearer.Owner)?.Game?.Services.Triggers ?? TriggerManagerRegistry.Get())
                    is { } triggers)
            {
                triggers.RegisterTriggeredAbility(triggered);
                registeredWith = triggers;
            }
        }
        return registeredWith;
    }

    private void RevokeFrom(Permanent bearer)
    {
        if (!_bearers.Remove(bearer, out var held)) return;
        Detach(bearer, held.Abilities, held.RegisteredWith);
    }

    internal static void Detach(Permanent bearer, IReadOnlyList<IAbility> abilities, TriggerManager? manager)
    {
        foreach (var ability in abilities)
        {
            bearer.RemoveAbility(ability);
            // CR 113.7a, 603.10a. Retirement preserves both earlier pending firings
            // and the matches already recorded on the departing event.
            if (ability is ITriggeredAbility triggered) manager?.RetireTriggeredAbility(triggered);
        }
    }
}
