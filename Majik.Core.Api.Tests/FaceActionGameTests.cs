using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

public sealed class FaceActionGameTests
{
    private const string Pathway = "Riverglide Pathway // Lavaglide Pathway";
    private const string Room = "Bottomless Pool // Locker Room";

    [Theory]
    [InlineData(false, "Riverglide Pathway", "U", 0)]
    [InlineData(true, "Lavaglide Pathway", "R", 1)]
    public async Task PlayEitherLandFromTheSameHandObject(bool back, string name, string mana, int ordinal)
    {
        var t = LiveTable.Create(new Seat(Hand: [Pathway]), new Seat());
        var id = t.Alice.Zones.Hand.GetCards().Single().InstanceId;
        bool played = false;
        await t.RunAsync(p =>
        {
            if (played || !t.IsMain || !t.AliceTurn) return null;
            var legal = p.LegalActions!;
            legal.PlayableLandIds.Should().Contain(id);
            var offered = legal.CastOptions!.Single(o => o.CardInstanceId == id);
            offered.FaceSelection.Should().Equal(1);
            played = true;
            return back ? new CastSpellCommand(id, [], null, null, offered.Id) : new PlayLandCommand(id);
        });
        t.Problems.Should().BeEmpty();
        var permanent = t.Facade.GetStateFor(t.Bob.Id)!.Players[0].Battlefield.Cards.Single(c => c.Name == name);
        var keys = t.Facade.SaveSnapshot().InstanceKeys!;
        keys[permanent.InstanceId].Should().Be(keys[id]);
        permanent.Name.Should().Be(name);
        permanent.ProducedManaColors.Should().Be(mana);
        permanent.FaceStatus!.UpFaceOrdinal.Should().Be(ordinal);
        permanent.FaceStatus.SelectedOrdinals.Should().Equal(ordinal);
        permanent.PrintedFaces!.Select(f => f.Name).Should().Equal("Riverglide Pathway", "Lavaglide Pathway");
    }

    [Theory]
    [InlineData(0, "Bottomless Pool")]
    [InlineData(1, "Locker Room")]
    public async Task CastingADoorKeepsTheSameSelectionThroughEntry(int ordinal, string name)
    {
        var t = LiveTable.Create(new Seat(Hand: [Room], Battlefield: [.. Enumerable.Repeat("Island", 6)]), new Seat());
        var id = t.Alice.Zones.Hand.GetCards().Single().InstanceId;
        bool cast = false, seenOnStack = false, copied = false;
        await t.RunAsync(p =>
        {
            var state = t.Facade.GetStateFor(t.Bob.Id)!;
            if (state.Stack.FirstOrDefault(s => s.Card?.InstanceId == id)?.Card is { } spell)
            {
                spell.Name.Should().Be(name);
                spell.FaceStatus!.SelectedOrdinals.Should().Equal(ordinal);
                seenOnStack = true;
            }
            if (cast || !t.IsMain || !t.AliceTurn) return null;
            var offers = p.LegalActions!.CastOptions!.Where(o => o.CardInstanceId == id).ToList();
            offers.Should().HaveCount(2);
            cast = true;
            return new CastSpellCommand(id, [], null, null, offers.Single(o => o.FaceSelection!.Single() == ordinal).Id);
        }, _ =>
        {
            var stack = t.Bob.Game!.Services.Stack;
            if (!copied && stack.GetAll().OfType<Majik.Core.Spells.Spell>().SingleOrDefault() is { } spell)
            {
                Majik.Core.Services.SpellCopier.PushCopyOfTopSpell(stack, spell, t.Bob);
                copied = true;
            }
            return null;
        });
        t.Problems.Should().BeEmpty();
        seenOnStack.Should().BeTrue();
        copied.Should().BeTrue();
        var tokenId = t.Bob.Zones.Battlefield.GetCards().OfType<Permanent>().Single(p => p.IsToken).InstanceId;
        var copiedRoom = t.Facade.GetStateFor(t.Bob.Id)!.Players[1].Battlefield.Cards.Single(c => c.InstanceId == tokenId);
        copiedRoom.FaceStatus!.UnlockedDoorOrdinals.Should().Equal(ordinal);
        copiedRoom.Name.Should().Be(name);
        var room = t.Facade.GetStateFor(t.Bob.Id)!.Players[0].Battlefield.Cards.Single(c => c.InstanceId == id);
        room.Name.Should().Be(name);
        room.FaceStatus!.UnlockedDoorOrdinals.Should().Equal(ordinal);
    }

    [Fact]
    public async Task CancellingARoomCastRestoresItsTwoDoorOffer()
    {
        var t = LiveTable.Create(new Seat(Hand: [Room], Battlefield: [.. Enumerable.Repeat("Island", 6)]), new Seat());
        var card = (Card)t.Alice.Zones.Hand.GetCards().Single();
        bool began = false, cancelled = false, offeredAgain = false;
        t.ManaAnswer = p =>
        {
            cancelled = true;
            return new CancelCastCommand();
        };
        await t.RunAsync(p =>
        {
            if (!t.IsMain || !t.AliceTurn) return null;
            var doors = (p.LegalActions?.CastOptions ?? []).Where(o => o.CardInstanceId == card.InstanceId).ToArray();
            if (began)
            {
                offeredAgain |= doors.Length == 2;
                return null;
            }
            began = true;
            var back = doors.Single(o => o.FaceSelection!.Single() == 1);
            return new CastSpellCommand(card.InstanceId, [], null, null, back.Id);
        });
        t.Problems.Should().BeEmpty();
        cancelled.Should().BeTrue();
        offeredAgain.Should().BeTrue();
        card.Zone.Should().Be(ZoneType.Hand);
        card.CastFace.Should().BeNull();
        CardNames.Of(card).Should().Equal("Bottomless Pool", "Locker Room");
    }

    [Theory]
    [InlineData("both")]
    [InlineData("opposite")]
    [InlineData("locked")]
    public async Task LegendaryRoomsKeepCompatiblePermanentsAndAccountForEveryDeparture(string keep)
    {
        var table = LiveTable.Create(new Seat(Battlefield: keep == "locked" ? [Room, Room] : [Room, Room, Room]), new Seat());
        var rooms = table.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().ToArray();
        if (keep != "locked")
        {
            rooms[0].SetDoor(0, true);
            rooms[1].SetDoor(0, true);
            rooms[1].SetDoor(1, true);
            rooms[2].SetDoor(1, true);
        }
        foreach (var room in rooms)
            table.Facade.ContinuousEffects.Register(TypeEffects.GrantSupertype(room, CardSupertype.Legendary));
        Permanent[] expected = keep switch
        {
            "both" => [rooms[1]],
            "opposite" => [rooms[0], rooms[2]],
            _ => rooms,
        };
        table.ChoiceAnswer = prompt =>
        {
            if (prompt.ChoiceView?.Conflicts is not { } pairs) return null;
            pairs.Should().HaveCount(2);
            prompt.Candidates!.Select(card => card.InstanceId).Should().BeEquivalentTo(rooms.Select(room => room.InstanceId));
            return new ChoiceCommand(prompt.ChoiceView.Kind, expected.Select(room => room.InstanceId).ToArray());
        };
        await table.RunAsync(_ => null);
        table.Problems.Should().BeEmpty();
        table.Prompts.Count(p => p.ChoiceView?.Conflicts is not null).Should().Be(keep == "locked" ? 0 : 1);
        rooms.Where(r => r.Zone == ZoneType.Battlefield).Should().BeEquivalentTo(expected);
        rooms.Where(r => r.Zone == ZoneType.Graveyard).Should().BeEquivalentTo(rooms.Except(expected));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task PayForBothRoomDoorsFromTheirPriorityOffers(int first)
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: [Room, "Memnite", "Memnite", .. Enumerable.Repeat("Island", 6)]),
            new Seat(Battlefield: ["Ornithopter"]));
        var target = t.In(t.Bob, ZoneType.Battlefield, "Ornithopter");
        t.PreferTargets.Add(target.InstanceId);
        t.Attack.AddRange(t.Alice.Zones.Battlefield.GetCards().Where(card => card.Name == "Memnite").Select(card => card.InstanceId));
        int? handBeforeCombat = null;
        var id = t.Alice.Zones.Battlefield.GetCards().Single(c => c is Card { PrintedDefinition.Name: Room }).InstanceId;
        var accepted = new List<UnlockDoorOptionDto>();
        await t.RunAsync(p =>
        {
            if (!t.IsMain || !t.AliceTurn || t.StackCount != 0) return null;
            if (accepted.Count == 2)
            {
                handBeforeCombat ??= t.Alice.Zones.Hand.Count;
                return null;
            }
            var doors = p.LegalActions?.UnlockDoorOptions?.Where(o => o.PermanentInstanceId == id).ToList() ?? [];
            var ordinal = accepted.Count == 0 ? first : 1 - first;
            doors.Select(d => d.DoorOrdinal).Should().BeEquivalentTo(accepted.Count == 0 ? new[] { 0, 1 } : [ordinal]);
            var choice = doors.Single(d => d.DoorOrdinal == ordinal);
            accepted.Add(choice);
            return new UnlockDoorCommand(id, choice.Id);
        });
        t.Problems.Should().BeEmpty();
        accepted.Should().HaveCount(2);
        target.Zone.Should().Be(ZoneType.Hand);
        t.Bob.LifeTotal.Should().Be(18);
        handBeforeCombat.Should().NotBeNull();
        t.Alice.Zones.Hand.Count.Should().Be(handBeforeCombat!.Value + 1);
        var shown = t.Facade.GetStateFor(t.Bob.Id)!.Players[0].Battlefield.Cards.Single(c => c.InstanceId == id);
        shown.FaceStatus!.UnlockedDoorOrdinals.Should().Equal(0, 1);
        shown.FaceStatus.ActiveNames.Should().Equal("Bottomless Pool", "Locker Room");
        shown.Abilities.Should().Contain(a => a.Kind == "Triggered");
        t.Facade.Log.Actions.Where(a => a.Command is UnlockDoorCommand)
            .Select(a => a.OfferedChoice!.Ordinal).Should().Equal(first, 1 - first);
    }
}
