using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Rules;

/// <summary>One way a permission lets a player cast a card that is not in
/// their hand. <see cref="Cost"/> is what the cast announces (CR 601.2b); null
/// when the card is cast as it would be from the hand.</summary>
/// <param name="Id">Names the way; unique among the card's ways and the same
/// in a replay.</param>
public sealed record PermittedCast(ICard Card, ZoneType Zone, string Id, IAlternativeCost? Cost);

/// <summary>
/// The one reading of what a player may play or cast from outside their hand
/// because an effect lets them (CR 601.3, 305.1): standing permissions
/// (<see cref="ZonePlayPermissions"/>) and permissions stamped on a card. The
/// priority offer is built from it, so a permission it does not read is one no
/// player can use. (Keywords of the card itself, such as flashback and escape,
/// are ways of casting the offer reads from the card.) Timing, the land drop,
/// costs, targets and "can't" effects are checked by the caller as for any
/// play: a permission changes where from, not when (CR 307.1).
/// </summary>
public static class PlayPermissions
{
    /// <summary>The way id of a library-top cast that pays the card's own costs.</summary>
    public const string TopWayId = "normal";
    public const string TopInsteadWayId = "library-life";
    public const string GraveyardWayId = "graveyard";
    public const string GraveyardGrantedWayId = "graveyard-granted";
    /// <summary>The way id of the card's own "cast this card from your
    /// graveyard by …".</summary>
    public const string GraveyardPrintedWayId = "graveyard-printed";
    public const string ExileWayId = "exile";
    /// <summary>The way id of a commander cast from the command zone, which
    /// pays the card's own costs.</summary>
    public const string CommandWayId = "normal";

    /// <summary>CR 305.1 — the lands outside their hand <paramref name="player"/>
    /// may play.</summary>
    public static IEnumerable<ICard> Lands(Player player, IReadOnlyList<Player> players, Player activePlayer)
    {
        ArgumentNullException.ThrowIfNull(player);
        var onTheirTurn = ReferenceEquals(player, activePlayer);

        if (TopOfLibrary(player) is { } top && IsLand(top) && Holding(player, ZoneType.Library, onTheirTurn)
                .Any(g => g.Permission.Lands?.Invoke(top) == true))
        {
            yield return top;
        }

        var fromGraveyard = Holding(player, ZoneType.Graveyard, onTheirTurn);
        foreach (var card in player.Zones.Graveyard.GetCards().ToList())
        {
            if (!IsLand(card)) continue;
            if (card is Card { MayPlayFromGraveyard: true }
                || fromGraveyard.Any(g => g.Permission.Lands?.Invoke(card) == true))
            {
                yield return card;
            }
        }

        foreach (var land in ExilePlayPermission.PlayableLandsFromExile(player, players).ToList())
        {
            yield return land;
        }
    }

    /// <summary>CR 601.3 — each way a permission lets <paramref name="player"/>
    /// cast a card outside their hand, on this turn.</summary>
    /// <param name="asCast">CR 601.3e — false (the offer): a card is listed when
    /// any face it could be cast as meets a permission's filter
    /// (<see cref="CastFaces.AnyFaceMeets"/>). True (the judge, <c>CastFrom</c>
    /// and <c>CastCosts</c>): the card is already read as the face proposed, and
    /// only that face is judged, so one permission's filter never lends its
    /// price to a face only another permission covers.</param>
    public static IEnumerable<PermittedCast> Casts(
        Player player, IReadOnlyList<Player> players, Player activePlayer, int turnNumber, bool asCast = false)
    {
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(players);
        var onTheirTurn = ReferenceEquals(player, activePlayer);
        return FromLibraryTop(player, onTheirTurn, asCast)
            .Concat(FromOwnGraveyard(player, onTheirTurn, turnNumber))
            .Concat(FromAnyGraveyard(player, players))
            .Concat(FromAnyExile(player, players))
            .Concat(FromCommandZone(player))
            .ToList();
    }

    /// <summary>CR 903.8 — whether <paramref name="player"/> may cast
    /// <paramref name="card"/>, in a command zone: it is their commander. The
    /// tax is part of the cost (<see cref="Majik.Core.Game.CommanderState.TaxOn"/>).</summary>
    public static bool MayCastFromCommandZone(ICard card, Player player)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(player);
        return player.Game?.Commanders.Of(card) is { } commander && commander.Owner == player.Id;
    }

    private static IEnumerable<PermittedCast> FromCommandZone(Player player)
    {
        foreach (var card in player.Zones.Command.GetCards().ToList())
        {
            if (IsLand(card) || !MayCastFromCommandZone(card, player)) continue;
            yield return new PermittedCast(card, ZoneType.Command, CommandWayId, Cost: null);
        }
    }

    private static IEnumerable<PermittedCast> FromLibraryTop(Player player, bool onTheirTurn, bool asCast)
    {
        if (TopOfLibrary(player) is not { } top || IsLand(top)) yield break;
        var covering = Holding(player, ZoneType.Library, onTheirTurn)
            .Where(g => asCast
                ? g.Permission.AllowsSpell(top)
                : CastFaces.AnyFaceMeets(top, player, face => g.Permission.AllowsSpell(face)))
            .ToList();
        // The player chooses which permission to cast under (CR 601.2b).
        if (covering.Any(g => g.Permission.InsteadOfManaCost is null))
        {
            yield return new PermittedCast(top, ZoneType.Library, TopWayId, Cost: null);
        }
        if (covering.Select(g => g.Permission.InsteadOfManaCost).FirstOrDefault(c => c is not null) is { } instead)
        {
            yield return new PermittedCast(top, ZoneType.Library, TopInsteadWayId, instead());
        }
    }

    private static IEnumerable<PermittedCast> FromOwnGraveyard(Player player, bool onTheirTurn, int turnNumber)
    {
        var standing = Holding(player, ZoneType.Graveyard, onTheirTurn)
            .Where(g => !g.Permission.OnceEachTurn || g.Use.OnTurn != turnNumber)
            .ToList();
        foreach (var card in player.Zones.Graveyard.GetCards().ToList())
        {
            // CR 118.6 — a card with no mana cost has nothing to pay.
            if (card is not Card concrete || IsLand(card) || string.IsNullOrWhiteSpace(concrete.ManaCost)) continue;

            var ways = new List<PermittedCast>();
            if (concrete.RuntimeGraveyardCastCost is { } stamped)
            {
                ways.Add(Way(GraveyardWayId, new GraveyardCastAlternativeCost(
                    $"Cast {card.Name} from your graveyard", stamped)));
            }
            else if (concrete.Abilities.Any(a => a is Definitions.GraveyardCastPermissionDef.GraveyardCastPermission))
            {
                ways.Add(Way(GraveyardWayId, new GraveyardCastAlternativeCost(
                    $"Cast {card.Name} from your graveyard", concrete.ManaCostValue, new PrintedPermissionUse())));
            }
            if (concrete.PrintedGraveyardCastCost is { } printed)
            {
                ways.Add(Way(GraveyardPrintedWayId, new GraveyardCastAlternativeCost(
                    $"Cast {card.Name} from your graveyard ({printed})", concrete.ManaCostValue)
                {
                    PaysPrintedCost = true,
                }));
            }
            foreach (var grant in standing.Where(g => g.Permission.AllowsSpell(card)))
            {
                var life = grant.Permission.AdditionalLife;
                var id = GraveyardWayId + (life > 0 ? $"-life{life}" : "") + (grant.Permission.OnceEachTurn ? "-once" : "");
                if (ways.Any(w => w.Id == id)) continue;
                ways.Add(Way(id, new GraveyardCastAlternativeCost(
                    $"Cast {card.Name} from your graveyard", concrete.ManaCostValue,
                    new StandingPermissionUse(grant, turnNumber), life)));
            }
            // A way with no life and no limit makes the limited ones pointless.
            var free = ways.Any(w => w.Id == GraveyardWayId);
            foreach (var way in ways)
            {
                if (!free || way.Id == GraveyardWayId) yield return way;
            }

            PermittedCast Way(string id, IAlternativeCost cost) => new(card, ZoneType.Graveyard, id, cost);
        }
    }

    // "You may cast that card" names a player, not a zone owner (Tinybones).
    private static IEnumerable<PermittedCast> FromAnyGraveyard(Player player, IReadOnlyList<Player> players)
    {
        foreach (var card in players.SelectMany(p => p.Zones.Graveyard.GetCards()).ToList())
        {
            if (card is not Card concrete || IsLand(card)) continue;
            if (!ReferenceEquals(concrete.RuntimeGraveyardNonOwnerCastAllowedCaster, player)) continue;
            if (concrete.RuntimeGraveyardNonOwnerCastCost is not { } cost) continue;
            yield return new PermittedCast(card, ZoneType.Graveyard, GraveyardGrantedWayId,
                new GraveyardNonOwnerCastAlternativeCost($"Cast {card.Name} from a graveyard", cost));
        }
    }

    // An impulse draw, Ragavan, a madness window, an adventurer card. The card
    // may be another player's, in their exile (#4940). Lands are played.
    private static IEnumerable<PermittedCast> FromAnyExile(Player player, IReadOnlyList<Player> players)
    {
        foreach (var card in players.SelectMany(p => p.Zones.Exile.GetCards()).ToList())
        {
            if (card is not Card concrete || IsLand(card)) continue;
            if (!ReferenceEquals(concrete.RuntimeExileCastAllowedCaster, player)) continue;
            if (concrete.RuntimeExileCastCost is not { } cost) continue;
            yield return new PermittedCast(card, ZoneType.Exile, ExileWayId,
                new ExileCastAlternativeCost($"Cast {card.Name} from exile", cost));
        }
    }

    private static IEnumerable<ZonePlayPermissions.Grant> Holding(Player player, ZoneType zone, bool onTheirTurn) =>
        ZonePlayPermissions.Holding(player, zone).Where(g => onTheirTurn || !g.Permission.DuringYourTurnOnly);

    private static ICard? TopOfLibrary(Player player) => player.Zones.Library.GetCards().FirstOrDefault();

    private static bool IsLand(ICard card) => CurrentTypes.HasType(card, CardType.Land);

    private sealed class PrintedPermissionUse : IGraveyardCastGate
    {
        public bool CanCast(ICard card, Player caster) => ReferenceEquals(card.Owner, caster)
            && card.Abilities.Any(a => a is Definitions.GraveyardCastPermissionDef.GraveyardCastPermission);

        public void NotePerformed(ICard card, Player caster) { }
    }

    /// <summary>A cast made under a standing graveyard permission: legal while
    /// it is still given, and it uses up a once-each-turn one (CR 601.2h).</summary>
    private sealed class StandingPermissionUse(ZonePlayPermissions.Grant grant, int turnNumber) : IGraveyardCastGate
    {
        // The permission's own test of the card is asked again here: a limit
        // on the mana value judges the spell with the X announced (CR 601.2e).
        public bool CanCast(ICard card, Player caster) => CanCast(card, caster, 0);

        public bool CanCast(ICard card, Player caster, int x) =>
            ZonePlayPermissions.StillGiven(grant)
            && grant.Permission.AllowsSpell(card, x)
            && (!grant.Permission.OnceEachTurn || grant.Use.OnTurn != turnNumber);

        public void NotePerformed(ICard card, Player caster) => grant.Use.OnTurn = turnNumber;
    }
}
