using Majik.Core.Cards;
using Majik.Core.Decisions;
using Majik.Core.Definitions;
using Majik.Core.Events;
using Majik.Core.Mana;
using Majik.Core.Payments;
using Majik.Core.Players.Agents;
using Majik.Core.Rules;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.Game;

/// <summary>Rules 116.2m, 709.5e. The same query offers and rechecks the special action.</summary>
internal sealed record RoomDoor(Permanent Room, ObjectRef Object, CardDefinition Definition, int Ordinal)
{
    internal PrintedFace Printed => Definition.Faces[Ordinal].Printed;
    private ManaCost Cost => ManaCost.Parse(Printed.ManaCost);

    internal static IEnumerable<RoomDoor> Offered(Permanent room, GameContext game, ManaAvailability mana)
    {
        if (room.Zone != ZoneType.Battlefield || room.IsFaceDown || (room.Controller ?? room.Owner) != game.Self
            || !ActivationLegality.SorceryWindow(game, game.Self)) yield break;
        var copy = SelectedFaces.CopyOn(room);
        var faces = copy is null ? SelectedFaces.Physical(room) : copy.Faces;
        if (faces is not { IsRoom: true }) yield break;
        for (int ordinal = 0; ordinal < faces.Definition.Faces.Count; ordinal++)
        {
            if (room.IsDoorUnlocked(ordinal)) continue;
            var door = new RoomDoor(room, room.Ref, faces.Definition, ordinal);
            if (mana.CanPayWithAnySource(door.Cost, ManaSpendContext.None, room)) yield return door;
        }
    }

    internal static RoomDoor? Current(Permanent room, int ordinal, GameContext game) =>
        Offered(room, game, new ManaAvailability(PaymentContext.For(game.Self)))
            .SingleOrDefault(d => d.Ordinal == ordinal);

    internal async Task<bool> PayAndUnlock(GameContext game, IPlayerAgent agent, CancellationToken ct)
    {
        var payer = PaymentContext.For(game.Self);
        var total = TotalCost.OfMana(Cost, ManaSpendContext.None, what: Printed.Name);
        var receipt = await Payment.PayAsync(total, payer, Room, AgentDecisions.Of(agent), game, ct)
            .ConfigureAwait(false);
        if (receipt is not { Paid: true } || Room.Ref != Object) return false;
        Room.SetDoor(Ordinal, true);
        game.Self.Bus?.Publish(new RoomDoorUnlocked(Room, Ordinal, Room.UnlockedDoors == FaceSelection.Both));
        return true;
    }
}
