using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Game;

namespace Majik.Core.Rules;

/// <summary>
/// CR 602.5c — process-level registry for activated-ability suppression
/// imposed by other game objects (Pithing Needle, Phyrexian Revoker,
/// Sorcerous Spyglass, Karn the Great Creator, …).
///
/// Two registration shapes are supported:
/// <list type="bullet">
///   <item><b>Name-targeted</b> (Pithing Needle, Phyrexian Revoker) —
///         <see cref="AddNameRestriction"/>. The chosen name is compared
///         against the ability's source card name.</item>
///   <item><b>Predicate-driven</b> (Karn the Great Creator, Drannith
///         Magistrate, etc.) — <see cref="AddPredicateRestriction"/>.
///         A user-supplied <see cref="Predicate{IActivatedAbility}"/>
///         decides per ability whether it is suppressed. Use this for
///         "all opponent artifact activated abilities" / "creature
///         abilities" / source-properties-based filters.</item>
/// </list>
///
/// Entries are tracked per suppressor-token so multiple sources stack
/// without trampling each other; reference equality on the token keeps
/// source lifecycles independent. Each lifecycle binder (e.g.
/// <see cref="Majik.Core.Effects.PithingNeedleStaticEffect"/>,
/// <see cref="Majik.Core.Effects.OpponentArtifactActivatedSuppressionEffect"/>)
/// registers as its source enters the battlefield and unregisters as it
/// leaves via <see cref="Majik.Core.Events.CardMovedEvent"/>.
///
/// <see cref="ActionValidator"/> consults
/// <see cref="IsActivatedAbilityRestricted(IActivatedAbility)"/> during
/// <c>ValidateActivateAbility</c>. The check pulls the source name from
/// the ability's <c>Source</c> when it implements <see cref="ICard"/>; if
/// the source is not a card (custom test fixtures, emblem-style sources),
/// only predicate restrictions can apply — name-targeting requires a
/// named source object.
///
/// Mana abilities (CR 605) are exempt from the name and predicate rails —
/// both short-circuit for <see cref="IManaAbility"/>, which is right for a
/// text that says "unless they're mana abilities" (Pithing Needle). A text
/// with no such exemption (Stony Silence) also registers on the mana rail,
/// <see cref="AddManaAbilityRestriction"/>, which
/// <see cref="ManaAbility.CanActivate"/> consults (CR 605.1a).
///
/// Tests that mutate the registry should call <see cref="Clear"/> in a
/// fixture/dispose path to avoid leakage across cases.
/// </summary>
public static class ActivatedAbilityRestrictions
{
    /// <summary>Per-game store: the name + predicate restriction rails and lock.</summary>
    public sealed class Store
    {
        // Each entry: (token, chosen-name). The same token may register only
        // one chosen name in practice (one Needle = one chosen name) but the
        // structure tolerates re-registration without enforcing uniqueness.
        internal readonly List<(object Token, string Name)> ByName = new();
        // Each entry: (token, predicate). Predicate returns true when the
        // ability should be suppressed. Mana-ability exemption applies before
        // predicates are consulted (see IsActivatedAbilityRestricted).
        internal readonly List<(object Token, Predicate<IActivatedAbility> Match)> ByPredicate = new();
        // Each entry: (token, predicate) over MANA abilities, for a source
        // whose text also stops mana abilities (CR 605.1a: a mana ability is
        // an activated ability; Stony Silence prints no exemption).
        internal readonly List<(object Token, Predicate<IManaAbility> Match)> ManaByPredicate = new();
        // Each entry: (token, predicate) over LOYALTY abilities (CR 606.3: a
        // loyalty ability is an activated ability, so "activated abilities of
        // [filter] can't be activated" stops it when the planeswalker matches).
        internal readonly List<(object Token, Predicate<LoyaltyAbility> Match)> LoyaltyByPredicate = new();
        internal readonly object Gate = new();
    }

    private static readonly AmbientRegistryStore<Store> _ambient = new();

    private static Store Current => _ambient.Current;

    /// <summary>Install a fresh per-game store. See <see cref="Majik.Core.Game.GameRegistries"/>.</summary>
    public static IDisposable PushScope() => _ambient.Push(new Store());

    /// <summary>Install a game's own store (<see cref="Majik.Core.Game.GameRegistries"/>).</summary>
    internal static IDisposable PushScope(Store store) => _ambient.Push(store);

    /// <summary>
    /// Register a name-targeted activated-ability suppression under
    /// <paramref name="token"/>. Idempotent for the same (token, name)
    /// pair — re-registering does not add a second entry. Names are
    /// matched case-sensitively (Magic card names are canonical).
    /// </summary>
    public static void AddNameRestriction(object token, string name)
    {
        ArgumentNullException.ThrowIfNull(token);
        if (string.IsNullOrEmpty(name))
        {
            throw new ArgumentException("Name required", nameof(name));
        }
        var store = Current;
        lock (store.Gate)
        {
            foreach (var entry in store.ByName)
            {
                if (ReferenceEquals(entry.Token, token)
                    && string.Equals(entry.Name, name, StringComparison.Ordinal))
                {
                    return;
                }
            }
            store.ByName.Add((token, name));
        }
    }

    /// <summary>
    /// Remove every name-restriction registered under <paramref name="token"/>.
    /// Used when the suppressing source leaves the battlefield.
    /// </summary>
    public static void RemoveNameRestriction(object token)
    {
        ArgumentNullException.ThrowIfNull(token);
        var store = Current;
        lock (store.Gate)
        {
            store.ByName.RemoveAll(e => ReferenceEquals(e.Token, token));
        }
    }

    /// <summary>
    /// True if a registered entry targets the supplied card name. Used
    /// internally by <see cref="IsActivatedAbilityRestricted(IActivatedAbility)"/>
    /// and exposed for diagnostic / test assertions.
    /// </summary>
    public static bool IsNameRestricted(string name) => IsNameRestricted(new ObjectNames(name));

    private static bool IsNameRestricted(ObjectNames names)
    {
        var store = Current;
        lock (store.Gate)
        {
            foreach (var entry in store.ByName)
            {
                if (names.Has(entry.Name))
                {
                    return true;
                }
            }
            return false;
        }
    }

    /// <summary>Restrictions registered in this game (guard tests).</summary>
    internal static int RestrictionCount
    {
        get { var store = Current; lock (store.Gate) return store.ByName.Count + store.ByPredicate.Count + store.ManaByPredicate.Count + store.LoyaltyByPredicate.Count; }
    }

    /// <summary>
    /// CR 605.1a — register a suppression of MANA abilities under
    /// <paramref name="token"/>, for a source whose text does not exempt them
    /// ("Activated abilities of artifacts can't be activated": Stony Silence,
    /// Null Rod, Collector Ouphe). A mana ability is an activated ability; only
    /// a text that says "unless they're mana abilities" (Pithing Needle,
    /// Damping Matrix) leaves them alone. Consulted by
    /// <see cref="IsManaAbilityRestricted"/> from <see cref="ManaAbility.CanActivate"/>,
    /// so every path that activates or offers a mana ability sees it.
    /// </summary>
    public static void AddManaAbilityRestriction(object token, Predicate<IManaAbility> match)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(match);
        var store = Current;
        lock (store.Gate)
        {
            foreach (var entry in store.ManaByPredicate)
            {
                if (ReferenceEquals(entry.Token, token) && ReferenceEquals(entry.Match, match)) return;
            }
            store.ManaByPredicate.Add((token, match));
        }
    }

    /// <summary>Remove every mana-ability restriction registered under <paramref name="token"/>.</summary>
    public static void RemoveManaAbilityRestriction(object token)
    {
        ArgumentNullException.ThrowIfNull(token);
        var store = Current;
        lock (store.Gate)
        {
            store.ManaByPredicate.RemoveAll(e => ReferenceEquals(e.Token, token));
        }
    }

    /// <summary>CR 605.1a — whether a registered restriction stops
    /// <paramref name="ability"/>, a mana ability.</summary>
    public static bool IsManaAbilityRestricted(IManaAbility ability)
    {
        if (ability == null) return false;
        // CR 712.8d-f. A retained reference to a hidden ability cannot activate it.
        if (ability.Source is Card source && !source.IsOnUpFace(ability)) return true;
        var store = Current;
        lock (store.Gate)
        {
            if (store.ManaByPredicate.Count == 0) return false;
            foreach (var entry in store.ManaByPredicate)
            {
                if (entry.Match(ability)) return true;
            }
            return false;
        }
    }

    /// <summary>
    /// CR 606.3, 602.5 — register a suppression of LOYALTY abilities under
    /// <paramref name="token"/>. A loyalty ability is an activated ability, so a
    /// static "activated abilities of [filter] can't be activated" stops it when
    /// its planeswalker matches the filter (Karn's opponents' artifacts, Cursed
    /// Totem's creatures). Consulted by <see cref="IsLoyaltyAbilityRestricted"/>
    /// from <see cref="LoyaltyAbility.CanActivate"/>.
    /// </summary>
    public static void AddLoyaltyAbilityRestriction(object token, Predicate<LoyaltyAbility> match)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(match);
        var store = Current;
        lock (store.Gate)
        {
            foreach (var entry in store.LoyaltyByPredicate)
            {
                if (ReferenceEquals(entry.Token, token) && ReferenceEquals(entry.Match, match)) return;
            }
            store.LoyaltyByPredicate.Add((token, match));
        }
    }

    /// <summary>Remove every loyalty-ability restriction registered under <paramref name="token"/>.</summary>
    public static void RemoveLoyaltyAbilityRestriction(object token)
    {
        ArgumentNullException.ThrowIfNull(token);
        var store = Current;
        lock (store.Gate)
        {
            store.LoyaltyByPredicate.RemoveAll(e => ReferenceEquals(e.Token, token));
        }
    }

    /// <summary>
    /// CR 606.3, 602.5 — whether a registered restriction stops
    /// <paramref name="ability"/>, a loyalty ability: a name restriction on its
    /// planeswalker (Pithing Needle: a loyalty ability is not a mana ability)
    /// or a loyalty predicate.
    /// </summary>
    public static bool IsLoyaltyAbilityRestricted(LoyaltyAbility ability)
    {
        if (ability == null) return false;
        // CR 712.8d-f. A retained reference to a hidden ability cannot activate it.
        if (ability.Source is Card source && !source.IsOnUpFace(ability)) return true;
        if (ability.Source is ICard card && IsNameRestricted(CardNames.Current(card))) return true;
        var store = Current;
        lock (store.Gate)
        {
            foreach (var entry in store.LoyaltyByPredicate)
            {
                if (entry.Match(ability)) return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Register a predicate-driven activated-ability suppression under
    /// <paramref name="token"/>. <paramref name="match"/> is invoked at
    /// validation time with each candidate <see cref="IActivatedAbility"/>;
    /// returning true rejects the activation (subject to the CR 605 mana-
    /// ability exemption applied by
    /// <see cref="IsActivatedAbilityRestricted(IActivatedAbility)"/>).
    ///
    /// Idempotent for the same (token, match) pair — re-registering does
    /// not add a duplicate entry. Multiple predicates may share a token.
    /// Used by Karn the Great Creator's "activated abilities of artifacts
    /// your opponents control can't be activated" static.
    /// </summary>
    public static void AddPredicateRestriction(object token, Predicate<IActivatedAbility> match)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(match);
        var store = Current;
        lock (store.Gate)
        {
            foreach (var entry in store.ByPredicate)
            {
                if (ReferenceEquals(entry.Token, token) && ReferenceEquals(entry.Match, match))
                {
                    return;
                }
            }
            store.ByPredicate.Add((token, match));
        }
    }

    /// <summary>
    /// Remove every predicate-restriction registered under
    /// <paramref name="token"/>. Used when the suppressing source leaves
    /// the battlefield.
    /// </summary>
    public static void RemovePredicateRestriction(object token)
    {
        ArgumentNullException.ThrowIfNull(token);
        var store = Current;
        lock (store.Gate)
        {
            store.ByPredicate.RemoveAll(e => ReferenceEquals(e.Token, token));
        }
    }

    /// <summary>
    /// Decide whether activation of <paramref name="ability"/> should be
    /// rejected by any registered suppression (name or predicate). Returns
    /// true iff:
    /// <list type="bullet">
    ///   <item>The ability is not a mana ability (CR 605 exemption —
    ///         applied first so it short-circuits both lookup paths), AND</item>
    ///   <item>Either (a) the ability's <c>Source</c> is an
    ///         <see cref="ICard"/> whose name matches a registered name
    ///         restriction, OR (b) at least one registered predicate
    ///         returns true for the ability.</item>
    /// </list>
    /// </summary>
    public static bool IsActivatedAbilityRestricted(IActivatedAbility ability)
    {
        if (ability == null) return false;
        // CR 712.8d-f. A retained reference to a hidden ability cannot activate it.
        if (ability.Source is Card source && !source.IsOnUpFace(ability)) return true;
        // CR 605 — mana abilities are exempt from Pithing-Needle-style
        // suppression. Mana abilities take ManaAbilityActivator path and
        // don't reach ActionValidator.ValidateActivateAbility, but defend
        // in depth in case a caller routes one through here. A text with
        // no "unless they're mana abilities" (Karn, Stony Silence, Cursed
        // Totem) also stops mana abilities, on the mana rail
        // (IsManaAbilityRestricted, CR 605.1a).
        if (ability is IManaAbility) return false;

        if (ability.Source is ICard card && IsNameRestricted(CardNames.Current(card)))
        {
            return true;
        }

        var store = Current;
        lock (store.Gate)
        {
            foreach (var entry in store.ByPredicate)
            {
                if (entry.Match(ability)) return true;
            }
            return false;
        }
    }

    /// <summary>Reset the active store. Test-only.</summary>
    public static void Clear()
    {
        var store = Current;
        lock (store.Gate)
        {
            store.ByName.Clear();
            store.ByPredicate.Clear();
            store.ManaByPredicate.Clear();
            store.LoyaltyByPredicate.Clear();
        }
    }
}
