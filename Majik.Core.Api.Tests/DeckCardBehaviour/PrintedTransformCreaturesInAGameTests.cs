using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.CardData;
using Majik.Core.CardData.MDFCs;
using Majik.Core.Cards;
using Majik.Core.Definitions;
using Majik.Core.Events;
using Majik.Core.Primitives;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

public sealed class PrintedTransformCreaturesInAGameTests
{
    public static IEnumerable<object[]> Cases()
    {
        foreach (var definition in new[] { false, true })
        {
            yield return ["Fangblade Brigand", "Fangblade Eviscerator", "Werewolf", 4, 5, definition];
            yield return ["Ill-Tempered Loner", "Howlpack Avenger", "Werewolf", 4, 4, definition];
            yield return ["Panicked Bystander", "Cackling Culprit", "Human Rogue", 3, 5, definition];
            yield return ["Tovolar, Dire Overlord", "Tovolar, the Midnight Scourge", "Werewolf", 4, 4, definition];
            yield return ["Town Gossipmonger", "Incited Rabble", "Human", 2, 3, definition];
            yield return ["Vildin-Pack Outcast", "Dronepack Kindred", "Eldrazi Werewolf", 5, 7, definition];
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task ThePhysicalCardTurnsAndOffersItsBackFace(string front, string back, string subtypes,
        int power, int toughness, bool definition)
    {
        var row = EmbeddedCardRepository.Shared.GetByName(front)!;
        Assert.NotNull(CardImplementation.RefusalOf(row.Name));
        var table = LiveTable.Create(
            new Seat(Hand: ["Lightning Helix", "Ephemerate"],
                Battlefield: [.. definition ? [] : new[] { row.Name }, "Grizzly Bears", "Forest",
                    "Plains", "Plains", "Plains", "Swamp", .. Enumerable.Repeat("Mountain", 9)]),
            new Seat());
        using var facade = table.Facade;
        var card = (Permanent)(definition
            ? facade.Place(table.Alice, DefinitionBuild.Build(row.Print, table.Alice), ZoneType.Battlefield)
            : table.In(table.Alice, ZoneType.Battlefield, row.Name));
        var helix = table.In(table.Alice, ZoneType.Hand, "Lightning Helix");
        var blink = table.In(table.Alice, ZoneType.Hand, "Ephemerate");
        table.PreferTargets.Add(card.InstanceId);
        table.XAnswer = 2;

        var frontIds = card.Abilities.OfType<ActivatedAbility>().Select(a => a.Id).ToArray();
        Assert.Equal(front, card.Name);
        var before = Assert.IsType<MdfcState>(card.MdfcState);
        Assert.False(before.IsBackFace);
        var frontRef = card.Ref;
        var changes = new List<PermanentFaceChanged>();
        facade.EventBus.Subscribe<PermanentFaceChanged>(change =>
        {
            Assert.Equal(frontRef, change.Permanent.Ref);
            Assert.Equal(1, change.Permanent.MdfcState!.TransformCount);
            changes.Add(change);
        });
        var explicitTurn = front is "Town Gossipmonger" or "Vildin-Pack Outcast";
        var isBystander = front == "Panicked Bystander";
        var blinkFront = explicitTurn || isBystander;
        var sentTurn = false;
        var usedFrontPump = false;
        var backActivations = new HashSet<Guid>();
        var blinked = false;
        CardSnapshotDto? resolved = null;
        CardSnapshotDto? returned = null;

        CardSnapshotDto Snapshot() => facade.GetStateFor(table.Alice.Id)!.Players
            .SelectMany(p => p.Battlefield.Cards).Single(c => c.InstanceId == card.InstanceId);

        await table.RunAsync(prompt =>
        {
            if (!table.AliceTurn || !table.IsMain || table.StackCount > 0) return null;
            var offers = prompt.LegalActions!.ActivatableAbilities.Where(a => a.PermanentInstanceId == card.InstanceId).ToArray();
            if (blinked)
            {
                returned ??= Snapshot();
                return null;
            }
            if (!before.IsBackFace)
            {
                if (!usedFrontPump && front == "Fangblade Brigand")
                {
                    usedFrontPump = true;
                    return new ActivateAbilityCommand(card.InstanceId, Assert.Single(offers).AbilityId);
                }
                if (sentTurn) return null;
                if (isBystander)
                {
                    sentTurn = true;
                    table.TargetOrder.Enqueue(table.Bob.Id);
                    return LiveTable.Cast(helix);
                }
                if (!explicitTurn) return null;
                sentTurn = true;
                var turn = Assert.Single(card.Abilities.OfType<ActivatedAbility>(),
                    a => a.Label?.Contains("Transform this creature", StringComparison.Ordinal) == true);
                Assert.Contains(offers, a => a.AbilityId == turn.Id);
                return new ActivateAbilityCommand(card.InstanceId, turn.Id);
            }

            Assert.DoesNotContain(offers, a => frontIds.Contains(a.AbilityId));
            foreach (var offer in offers)
                if (backActivations.Add(offer.AbilityId))
                    return new ActivateAbilityCommand(card.InstanceId, offer.AbilityId);
            resolved ??= Snapshot();
            if (!blinkFront || prompt.LegalActions.CastOptions?.Any(option => option.CardInstanceId == blink.InstanceId) != true)
                return null;
            blinked = true;
            return LiveTable.Cast(blink);
        }, maxTurns: 3);

        Assert.True(table.Problems.Count == 0, string.Join(Environment.NewLine, table.Problems));
        var change = Assert.Single(changes);
        Assert.Same(card, change.Permanent);
        Assert.Equal(FaceChangeKind.Transform, change.Kind);
        var previous = Assert.IsType<CardObservation>(change.Before).Full;
        var next = Assert.IsType<CardObservation>(change.After).Full;
        Assert.Equal(card.InstanceId, previous.InstanceId);
        Assert.Equal(previous.InstanceId, next.InstanceId);
        Assert.Equal(front, previous.Name);
        Assert.Equal(back, next.Name);
        Assert.Equal(["Creature"], next.Types);
        Assert.Equal(subtypes.Split(' ').Order(), next.Subtypes!.Order());
        Assert.Equal((power, toughness), (next.Power, next.Toughness));
        Assert.Equal(front == "Tovolar, Dire Overlord" ? new[] { "Legendary" } : [],
            next.Supertypes ?? []);
        Assert.Equal(front == "Fangblade Brigand" ? 2 : 1, backActivations.Count);
        Assert.NotNull(resolved);
        Assert.Equal(back, resolved.Name);
        var powerBonus = front switch
        {
            "Fangblade Brigand" => 3,
            "Ill-Tempered Loner" or "Tovolar, Dire Overlord" => 2,
            "Panicked Bystander" => 0,
            _ => 1,
        };
        Assert.Equal(power + powerBonus, resolved.Power);
        if (isBystander) Assert.Contains("Deathtouch", resolved.Keywords!);
        if (front == "Fangblade Brigand") Assert.Contains("First strike", resolved.Keywords!);
        if (front == "Tovolar, Dire Overlord") Assert.Contains("Trample", resolved.Keywords!);
        if (blinkFront)
        {
            Assert.NotNull(returned);
            Assert.Equal(front, returned.Name);
            Assert.Equal(card.InstanceId, returned.InstanceId);
            Assert.NotEqual(frontRef, card.Ref);
            Assert.False(before.IsBackFace);
        }
        else
        {
            Assert.Equal(frontRef, card.Ref);
            Assert.True(before.IsBackFace);
        }
    }

    [Fact]
    public async Task APrintedTapCostRequiresTheRightCreature()
    {
        const string name = "Chosen of Markov // Markov's Servant";
        var table = LiveTable.Create(
            new Seat(Battlefield: [name, "Grizzly Bears", "Vampire of the Dire Moon"]),
            new Seat(Battlefield: ["Vampire of the Dire Moon"]));
        using var facade = table.Facade;
        var card = (Permanent)table.In(table.Alice, ZoneType.Battlefield, name);
        var bear = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var vampire = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Vampire of the Dire Moon");
        var opponent = (Permanent)table.In(table.Bob, ZoneType.Battlefield, "Vampire of the Dire Moon");
        table.PreferTargets.Add(bear.InstanceId);
        var activated = false;

        await table.RunAsync(prompt =>
        {
            if (activated || !table.AliceTurn || !table.IsMain || table.StackCount > 0) return null;
            activated = true;
            var offer = Assert.Single(prompt.LegalActions!.ActivatableAbilities,
                ability => ability.PermanentInstanceId == card.InstanceId);
            return new ActivateAbilityCommand(card.InstanceId, offer.AbilityId);
        });

        Assert.True(table.Problems.Count == 0, string.Join(Environment.NewLine, table.Problems));
        Assert.Equal("Markov's Servant", card.Name);
        Assert.True(card.IsTapped);
        Assert.True(vampire.IsTapped);
        Assert.False(bear.IsTapped);
        Assert.False(opponent.IsTapped);
    }
}
