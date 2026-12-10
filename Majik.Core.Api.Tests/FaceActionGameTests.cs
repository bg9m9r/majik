using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Cards;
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
        var permanent = t.Facade.GetStateFor(t.Bob.Id)!.Players[0].Battlefield.Cards.Single(c => c.InstanceId == id);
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
        bool cast = false, seenOnStack = false;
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
        });
        t.Problems.Should().BeEmpty();
        seenOnStack.Should().BeTrue();
        var room = t.Facade.GetStateFor(t.Bob.Id)!.Players[0].Battlefield.Cards.Single(c => c.InstanceId == id);
        room.Name.Should().Be(name);
        room.FaceStatus!.UnlockedDoorOrdinals.Should().Equal(ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task PayForBothRoomDoorsFromTheirPriorityOffers(int first)
    {
        var t = LiveTable.Create(new Seat(Battlefield: [Room, .. Enumerable.Repeat("Island", 6)]), new Seat());
        var id = t.Alice.Zones.Battlefield.GetCards().Single(c => c is Card { PrintedDefinition.Name: Room }).InstanceId;
        var accepted = new List<UnlockDoorOptionDto>();
        await t.RunAsync(p =>
        {
            if (!t.IsMain || !t.AliceTurn || t.StackCount != 0 || accepted.Count == 2) return null;
            var doors = p.LegalActions?.UnlockDoorOptions?.Where(o => o.PermanentInstanceId == id).ToList() ?? [];
            var ordinal = accepted.Count == 0 ? first : 1 - first;
            doors.Select(d => d.DoorOrdinal).Should().BeEquivalentTo(accepted.Count == 0 ? new[] { 0, 1 } : [ordinal]);
            var choice = doors.Single(d => d.DoorOrdinal == ordinal);
            accepted.Add(choice);
            return new UnlockDoorCommand(id, choice.Id);
        });
        t.Problems.Should().BeEmpty();
        accepted.Should().HaveCount(2);
        var shown = t.Facade.GetStateFor(t.Bob.Id)!.Players[0].Battlefield.Cards.Single(c => c.InstanceId == id);
        shown.FaceStatus!.UnlockedDoorOrdinals.Should().Equal(0, 1);
        shown.FaceStatus.ActiveNames.Should().Equal("Bottomless Pool", "Locker Room");
        shown.Abilities.Should().Contain(a => a.Kind == "Triggered");
        t.Facade.Log.Actions.Where(a => a.Command is UnlockDoorCommand)
            .Select(a => a.OfferedChoice!.Ordinal).Should().Equal(first, 1 - first);
    }
}
