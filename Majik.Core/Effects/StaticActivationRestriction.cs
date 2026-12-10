using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Events;
using Majik.Core.Rules;
using Majik.Core.Zones;

namespace Majik.Core.Effects;

/// <summary>
/// The class of static "activated abilities of [filter] can't be activated"
/// (#3844, #3761): Cursed Totem (creatures), Karn, the Great Creator
/// (artifacts your opponents control), Stony Silence / Null Rod / Collector
/// Ouphe (artifacts). One parameterised effect: a source filter, plus whether
/// mana abilities are stopped too.
///
/// CR 605.1a: a mana ability is an activated ability, so a text that does not
/// say "unless they're mana abilities" stops them as well; only Pithing
/// Needle and Damping Matrix print that exemption
/// (<c>includeManaAbilities: false</c>). CR 602.5: an ability that can't be
/// activated is not offered and can't be used, which for a mana ability means
/// it makes no mana and is not used to pay (<see cref="ManaAbility.CanActivate"/>
/// consults the mana rail, so every path that offers, pays with or activates
/// one sees it).
///
/// The filter reads the object's current characteristics (CR 613: an artifact
/// animated into a creature is a creature, so Cursed Totem stops it), and is
/// handed the restricting permanent so "your opponents control" follows its
/// current controller (CR 108.4, 110.2).
/// </summary>
public class StaticActivationRestriction
{
    private readonly Permanent? _source;
    private readonly IEventBus? _eventBus;
    private readonly Func<ICard, Permanent?, bool> _matches;
    private readonly bool _includeManaAbilities;
    private readonly object _token = new();
    private readonly Action<CardMovedEvent> _handler;
    private readonly Predicate<IActivatedAbility> _predicate;
    private readonly Predicate<IManaAbility> _manaPredicate;
    private readonly Predicate<LoyaltyAbility> _loyaltyPredicate;
    private bool _attached;
    private bool _registered;

    /// <param name="source">The permanent whose static this is; the effect holds only while it is on the battlefield.</param>
    /// <param name="eventBus">Zone-move events for the legacy lifecycle (<see cref="Attach"/>); null for registration through the card build context.</param>
    /// <param name="matches">Whether an ability's source is stopped: (the object, the restricting permanent).</param>
    /// <param name="includeManaAbilities">CR 605.1a: true when the text has no mana-ability exemption.</param>
    public StaticActivationRestriction(
        Permanent? source, IEventBus? eventBus, Func<ICard, Permanent?, bool> matches, bool includeManaAbilities)
    {
        _source = source;
        _eventBus = eventBus;
        _matches = matches ?? throw new ArgumentNullException(nameof(matches));
        _includeManaAbilities = includeManaAbilities;
        _handler = OnEvent;
        _predicate = a => IsBlockedSource(a.Source);
        _manaPredicate = m => IsBlockedSource(m.Source);
        _loyaltyPredicate = l => IsBlockedSource(l.Source);
    }

    /// <summary>Whether the restriction is currently registered.</summary>
    public bool IsActive => _registered;

    /// <summary>
    /// Register for as long as <paramref name="source"/> is on the battlefield;
    /// returns the action that undoes it (<c>CardBuildContext.WhileOnBattlefield</c>).
    /// </summary>
    public static Action Register(
        Permanent source, Func<ICard, Permanent?, bool> matches, bool includeManaAbilities)
    {
        var effect = new StaticActivationRestriction(source, null, matches, includeManaAbilities);
        effect.Add();
        return effect.Remove;
    }

    /// <summary>Subscribe to zone-move events and register while the source is on the battlefield. Idempotent.</summary>
    public void Attach()
    {
        if (_attached) return;
        _attached = true;
        _eventBus?.Subscribe(_handler);
        Sync();
    }

    /// <summary>Unsubscribe and remove the registration. Idempotent.</summary>
    public void Detach()
    {
        if (!_attached) return;
        _attached = false;
        _eventBus?.Unsubscribe(_handler);
        Remove();
    }

    private void OnEvent(CardMovedEvent e)
    {
        if (_source != null && !ReferenceEquals(e.Card, _source)) return;
        Sync();
    }

    private void Sync()
    {
        if (_source == null || _source.Zone == ZoneType.Battlefield) Add();
        else Remove();
    }

    private void Add()
    {
        if (_registered) return;
        ActivatedAbilityRestrictions.AddPredicateRestriction(_token, _predicate);
        // CR 606.3: a loyalty ability is an activated ability (and never a mana ability).
        ActivatedAbilityRestrictions.AddLoyaltyAbilityRestriction(_token, _loyaltyPredicate);
        if (_includeManaAbilities)
            ActivatedAbilityRestrictions.AddManaAbilityRestriction(_token, _manaPredicate);
        _registered = true;
    }

    private void Remove()
    {
        if (!_registered) return;
        ActivatedAbilityRestrictions.RemovePredicateRestriction(_token);
        ActivatedAbilityRestrictions.RemoveManaAbilityRestriction(_token);
        ActivatedAbilityRestrictions.RemoveLoyaltyAbilityRestriction(_token);
        _registered = false;
    }

    private bool IsBlockedSource(object? source)
    {
        // CR 604.2: the static applies only while its source is on the battlefield.
        if (_source != null && _source.Zone != ZoneType.Battlefield) return false;
        if (source is not ICard card) return false;
        // Only permanents on the battlefield: the text is about permanents, not cards in other zones.
        if (card is Permanent perm && perm.Zone != ZoneType.Battlefield) return false;
        return _matches(card, _source);
    }

    /// <summary>"…of creatures" (Cursed Totem): by current type (CR 613.1d), so an animated artifact counts.</summary>
    public static bool IsCreature(ICard card, Permanent? _) =>
        card is Permanent p ? p.IsEffectivelyCreature() : CurrentTypes.HasType(card, CardType.Creature);

    /// <summary>"…of artifacts" (Stony Silence, Null Rod): by current type.</summary>
    public static bool IsArtifact(ICard card, Permanent? _) =>
        card is Permanent p && p.ActiveEffects != null
            ? p.ActiveEffects.EffectiveTypes(p).Contains(CardType.Artifact)
            : CurrentTypes.HasType(card, CardType.Artifact);

    /// <summary>"…of artifacts your opponents control" (Karn): the restricting permanent's current opponents.</summary>
    public static bool IsOpponentsArtifact(ICard card, Permanent? restrictor)
    {
        if (!IsArtifact(card, restrictor)) return false;
        var mine = restrictor?.Controller;
        var theirs = card.Controller;
        return theirs is not null && !ReferenceEquals(theirs, mine);
    }
}
