using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Api;

/// <summary>A shallow inspection of one endpoint, frozen before reset or after entry.</summary>
internal sealed record CardObservation(CardSnapshotDto Full, IReadOnlyDictionary<Guid, CardSnapshotDto?> Seats) : ICardObservation
{
    internal CardSnapshotDto? For(Player? viewer) => viewer is null ? Full : Seats.GetValueOrDefault(viewer.Id);

    internal static CardObservation? Capture(Core.Game.Game game, ICard card, ZoneType zone)
    {
        if (zone == ZoneType.None) return null;
        CardSnapshotDto Show(Player? viewer) =>
            StateSnapshotter.SnapshotCard(card, includeImprints: false, viewer) with { Zone = zone.ToString() };
        var full = Show(null);
        var views = new Dictionary<Guid, CardSnapshotDto?>();
        foreach (var seat in game.Players.Append(game.Spectator!))
        {
            if (zone == ZoneType.Library || zone == ZoneType.Hand && seat != card.Owner && !HandReveals.IsVisibleTo(card, seat))
                views.Add(seat.Id, null);
            else views.Add(seat.Id, Show(seat));
        }
        return new(full, views);
    }
}
