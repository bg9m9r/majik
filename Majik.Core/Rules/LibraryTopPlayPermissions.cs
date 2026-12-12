using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Rules;

/// <summary>CR 401.2, 701.20. A private look and a public reveal grant different viewers.</summary>
public enum LibraryTopVisibility { Hidden, Controller, Public }

/// <summary>
/// Which top-of-library cards a "play from the top of your library" grant
/// (CR 601.3e / CR 305.6) lets its controller play.
/// </summary>
public enum TopPlayFilter
{
    /// <summary>Lands only — Courser of Kruphix, Oracle of Mul Daya, Augur of
    /// Autumn's land clause (CR 305.6).</summary>
    Lands,

    /// <summary>Creature cards only — Augur of Autumn's Coven clause,
    /// Vivien (Champion of the Wilds)-style creature top-play.</summary>
    Creatures,

    /// <summary>Artifact cards only — Mystic Forge's "you may cast artifact
    /// spells … from the top of your library" clause. A CAST filter (the card
    /// goes onto the stack via <see cref="Majik.Core.Game.SpellCastFlow"/>),
    /// distinct from the play-as-a-land filters above.</summary>
    Artifacts,

    /// <summary>Colorless cards only — Mystic Forge's "… and colorless spells"
    /// clause (CR 105.2c — a card with no colors). A CAST filter.</summary>
    Colorless,

    /// <summary>Any card — Bolas's Citadel / Vizier-of-the-Menagerie-adjacent
    /// "play the top card" effects. Covers both the land-play and the
    /// nonland-cast capabilities.</summary>
    Any,
}

/// <summary>
/// The "you may play [filter] from the top of your library" wording of
/// <see cref="ZonePlayPermissions"/> (CR 601.3, 305.1, 401.5): the grants live
/// in that registry; this names them by <see cref="TopPlayFilter"/> and answers
/// the questions about a library's top card.
/// </summary>
public static class LibraryTopPlayPermissions
{
    /// <summary>
    /// The permission a filter stands for. <paramref name="extraPredicate"/>
    /// narrows it (Conspicuous Snoop: a Goblin card);
    /// <paramref name="topCastAltCostFactory"/> is what a cast made this way
    /// pays instead of the mana cost (Bolas's Citadel, CR 118.9);
    /// <paramref name="activeWhile"/> is an "as long as" condition.
    /// </summary>
    public static ZonePlayPermission Permission(
        TopPlayFilter filter, bool revealsTop = true,
        Func<ICard, bool>? extraPredicate = null,
        Func<IAlternativeCost>? topCastAltCostFactory = null,
        Func<Player, bool>? activeWhile = null) =>
        Permission(filter, revealsTop ? LibraryTopVisibility.Controller : LibraryTopVisibility.Hidden,
            extraPredicate, topCastAltCostFactory, activeWhile);

    public static ZonePlayPermission Permission(
        TopPlayFilter filter, LibraryTopVisibility visibility,
        Func<ICard, bool>? extraPredicate = null,
        Func<IAlternativeCost>? topCastAltCostFactory = null,
        Func<Player, bool>? activeWhile = null)
    {
        var playsLands = filter is TopPlayFilter.Lands or TopPlayFilter.Any;
        var casts = filter != TopPlayFilter.Lands;
        return new ZonePlayPermission
        {
            From = ZoneType.Library,
            Lands = playsLands ? card => extraPredicate?.Invoke(card) != false : null,
            Spells = casts ? card => MatchesCast(filter, card) && extraPredicate?.Invoke(card) != false : null,
            TopVisibility = visibility,
            InsteadOfManaCost = topCastAltCostFactory,
            While = activeWhile,
        };
    }

    /// <summary>
    /// Register a grant on <paramref name="controller"/> keyed by
    /// <paramref name="token"/>. Idempotent for the same (token, controller,
    /// filter). A card uses <see cref="ZonePlayPermissions.WhileOnBattlefield"/>
    /// with <see cref="Permission"/> instead.
    /// </summary>
    public static void AddGrant(
        object token, Player controller, TopPlayFilter filter, bool revealsTop = true,
        Func<ICard, bool>? extraPredicate = null,
        Func<IAlternativeCost>? topCastAltCostFactory = null)
    {
        ZonePlayPermissions.Add(token, controller,
            Permission(filter, revealsTop, extraPredicate, topCastAltCostFactory), filter);
    }

    /// <summary>Remove every grant registered under <paramref name="token"/>.</summary>
    public static void RemoveGrant(object token) => ZonePlayPermissions.Remove(token);

    /// <summary>
    /// True if <paramref name="controller"/> has a grant whose filter covers
    /// <paramref name="filter"/>, whatever is on top.
    /// </summary>
    public static bool HasGrant(Player controller, TopPlayFilter filter)
    {
        if (controller == null) return false;
        return ZonePlayPermissions.AnyFor(controller, g => g.Filter is { } granted && Covers(granted, filter));
    }

    /// <summary>
    /// True if <paramref name="card"/> is the top card of
    /// <paramref name="controller"/>'s library and a grant covers it (as a land
    /// to play or, for a creature or any-card grant, a card to play).
    /// </summary>
    public static bool MayPlayTopCard(Player controller, ICard card)
    {
        if (controller == null || card == null) return false;
        if (!ReferenceEquals(TopOfLibrary(controller), card)) return false;
        return ZonePlayPermissions.Holding(controller, ZoneType.Library).Any(g =>
            CurrentTypes.HasType(card, CardType.Land)
                ? g.Permission.Lands?.Invoke(card) == true
                : g.Permission.AllowsSpell(card)
                    && g.Filter is TopPlayFilter.Creatures or TopPlayFilter.Any);
    }

    /// <summary>The top card, when it is a land the player may play.</summary>
    public static ICard? PlayableLandFromTop(Player controller)
    {
        if (controller == null) return null;
        var top = TopOfLibrary(controller);
        if (top == null) return null;
        return MayPlayTopCard(controller, top) && CurrentTypes.HasType(top, CardType.Land) ? top : null;
    }

    /// <summary>
    /// CR 601.3 — true if <paramref name="card"/> is the top card of
    /// <paramref name="controller"/>'s library and a grant lets them cast it.
    /// A land is played, never cast (CR 305.1).
    /// </summary>
    public static bool MayCastTopCard(Player controller, ICard card)
    {
        if (controller == null || card == null) return false;
        if (CurrentTypes.HasType(card, CardType.Land)) return false;
        if (!ReferenceEquals(TopOfLibrary(controller), card)) return false;
        return ZonePlayPermissions.Holding(controller, ZoneType.Library)
            .Any(g => g.Permission.AllowsSpell(card));
    }

    /// <summary>
    /// CR 118.9 — the replacing cost of a grant that covers the top card
    /// (Bolas's Citadel), or null. The heuristic bot casts for it; the priority
    /// offer lists each way (<see cref="PlayPermissions.Casts"/>).
    /// </summary>
    public static IAlternativeCost? MandatoryTopCastAltCostFor(Player controller, ICard card)
    {
        if (!MayCastTopCard(controller, card)) return null;
        return ZonePlayPermissions.Holding(controller, ZoneType.Library)
            .Where(g => g.Permission.AllowsSpell(card))
            .Select(g => g.Permission.InsteadOfManaCost)
            .FirstOrDefault(c => c is not null)?.Invoke();
    }

    /// <summary>The top card, when it is a spell the player may cast.</summary>
    public static ICard? CastableSpellFromTop(Player controller)
    {
        if (controller == null) return null;
        var top = TopOfLibrary(controller);
        if (top == null) return null;
        return MayCastTopCard(controller, top) ? top : null;
    }

    /// <summary>Who can see this library's top card under its standing permissions.</summary>
    public static LibraryTopVisibility VisibilityOfTop(Player controller) =>
        controller is null ? LibraryTopVisibility.Hidden : ZonePlayPermissions.TopVisibility(controller);

    /// <summary>Whether its controller can see the top card. Use <see cref="VisibilityOfTop"/>
    /// to distinguish a public reveal from a private look.</summary>
    public static bool IsTopRevealed(Player controller) => VisibilityOfTop(controller) != LibraryTopVisibility.Hidden;

    internal static LibraryTopVisibility VisibilityOf(ICard card, Player owner)
    {
        var library = owner.Zones.Library;
        // Direct placement can provisionally remove the top card before ZoneService sees it.
        var wasTop = card is Card { HeldBy: null, RemovedFrom: { Index: 0 } removed } && removed.Zone == library;
        if (!wasTop && !ReferenceEquals(TopOfLibrary(owner), card)) return LibraryTopVisibility.Hidden;
        return VisibilityOfTop(owner);
    }

    /// <summary>Install a fresh per-game store.</summary>
    public static IDisposable PushScope() => ZonePlayPermissions.PushScope();

    /// <summary>Reset the active store. Test-only.</summary>
    public static void Clear() => ZonePlayPermissions.Clear();

    private static ICard? TopOfLibrary(Player controller) =>
        controller.Zones.Library.CardsView is { Count: > 0 } cards ? cards[0] : null;

    // A grant with `granted` filter covers a `wanted` capability when the
    // granted filter is at least as permissive.
    private static bool Covers(TopPlayFilter granted, TopPlayFilter wanted) =>
        granted == TopPlayFilter.Any || granted == wanted;

    // Which cards a filter casts. Artifacts and colorless are read from the
    // card's types and colours (CR 105.2c).
    private static bool MatchesCast(TopPlayFilter filter, ICard card) => filter switch
    {
        TopPlayFilter.Artifacts => CurrentTypes.HasType(card, CardType.Artifact),
        TopPlayFilter.Colorless => Cards.CardColors.GetColors(card).Count == 0,
        TopPlayFilter.Creatures => CurrentTypes.HasType(card, CardType.Creature),
        TopPlayFilter.Any => true,
        _ => false,
    };
}
