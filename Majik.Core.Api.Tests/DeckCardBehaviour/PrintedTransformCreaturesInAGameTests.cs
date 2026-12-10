using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.CardData;
using Majik.Core.CardData.MDFCs;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Simulation;
using Majik.Core.Tokens;
using Majik.Core.Definitions;
using Majik.Core.Events;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Primitives;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

[Trait("NotAGuard", "Plays named transform printings through the facade.")]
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

    public static IEnumerable<object[]> CopyCases() => Cases().Where(row => (bool)row[5]);

    [Theory]
    [MemberData(nameof(Cases))]
    public Task ThePhysicalCardTurnsAndOffersItsBackFace(string front, string back, string subtypes,
        int power, int toughness, bool definition) =>
        PlayBackFace(front, back, subtypes, power, toughness, definition, copyBack: false);

    [Theory]
    [MemberData(nameof(CopyCases))]
    public Task ACopyCanUseTheCohortCardsBackFace(string front, string back, string subtypes,
        int power, int toughness, bool definition) =>
        PlayBackFace(front, back, subtypes, power, toughness, definition, copyBack: true);

    private static async Task PlayBackFace(string front, string back, string subtypes,
        int power, int toughness, bool definition, bool copyBack)
    {
        var row = EmbeddedCardRepository.Shared.GetByName(front)!;
        Assert.NotNull(CardImplementation.RefusalOf(row.Name));
        var table = LiveTable.Create(
            new Seat(Hand: ["Lightning Helix", "Ephemerate"],
                Battlefield: [.. definition ? [] : new[] { row.Name }, "Grizzly Bears", "Forest",
                    "Plains", "Plains", "Plains", "Swamp", .. copyBack ? ["Silvercoat Lion"] : Array.Empty<string>(),
                    .. Enumerable.Repeat("Mountain", 9)]),
            new Seat());
        using var facade = table.Facade;
        var card = (Permanent)(definition
            ? facade.Place(table.Alice, DefinitionBuild.Build(row.Print, table.Alice), ZoneType.Battlefield)
            : table.In(table.Alice, ZoneType.Battlefield, row.Name));
        var copy = copyBack ? (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Silvercoat Lion") : null;
        var copyRef = copy?.Ref;
        copy?.Counters.Add(CounterType.PlusOnePlusOne, 1);
        var copied = false;
        var actor = copy ?? card;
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

        CardSnapshotDto Snapshot(Permanent permanent) => facade.GetStateFor(table.Alice.Id)!.Players
            .SelectMany(p => p.Battlefield.Cards).Single(c => c.InstanceId == permanent.InstanceId);

        await table.RunAsync(prompt =>
        {
            if (!table.AliceTurn || !table.IsMain || table.StackCount > 0) return null;
            var offers = prompt.LegalActions!.ActivatableAbilities.Where(a => a.PermanentInstanceId == card.InstanceId).ToArray();
            if (blinked)
            {
                returned ??= Snapshot(card);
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
            if (copy is not null)
            {
                if (!copied)
                {
                    copied = true;
                    var except = new CopyExceptions(RemoveSupertypes: [CardSupertype.Legendary]);
                    CopyEffects.RegisterCopy(table.Alice.Game!.Services.Effects, copy, card, except: except);
                    table.PreferTargets.Clear();
                    table.PreferTargets.Add(copy.InstanceId);
                    return null; // The next prompt offers the newly copied abilities.
                }
                offers = prompt.LegalActions.ActivatableAbilities.Where(a => a.PermanentInstanceId == copy.InstanceId).ToArray();
            }
            foreach (var offer in offers)
                if (backActivations.Add(offer.AbilityId))
                    return new ActivateAbilityCommand(actor.InstanceId, offer.AbilityId);
            resolved ??= Snapshot(actor);
            if (copyBack || !blinkFront || prompt.LegalActions.CastOptions?.Any(option => option.CardInstanceId == blink.InstanceId) != true)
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
        Assert.Equal(power + powerBonus + (copyBack ? 1 : 0), resolved.Power);
        if (copy is not null)
        {
            Assert.Equal(copyRef, copy.Ref);
            Assert.Equal(1, copy.Counters.Count(CounterType.PlusOnePlusOne));
        }
        if (isBystander) Assert.Contains("Deathtouch", resolved.Keywords!);
        if (front == "Fangblade Brigand") Assert.Contains("First strike", resolved.Keywords!);
        if (front == "Tovolar, Dire Overlord") Assert.Contains("Trample", resolved.Keywords!);
        if (blinkFront && !copyBack)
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
    public async Task ACopyOfTownGossipmongerCanPayItsPrintedTapCost()
    {
        var table = LiveTable.Create(new Seat(Battlefield: ["Grizzly Bears", "Silvercoat Lion"]), new Seat());
        using var facade = table.Facade;
        var row = EmbeddedCardRepository.Shared.GetByName("Town Gossipmonger")!;
        var donor = (Permanent)facade.Place(table.Alice, DefinitionBuild.Build(row.Print, table.Alice), ZoneType.Battlefield);
        var copy = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var helper = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Silvercoat Lion");
        var identity = copy.Ref;
        copy.Counters.Add(CounterType.PlusOnePlusOne, 1);
        CopyEffects.RegisterCopy(table.Alice.Game!.Services.Effects, copy, donor);
        Assert.Equal(donor.Name, copy.GetEffectiveName());
        table.PreferTargets.Add(helper.InstanceId);

        var sent = false;
        await table.RunAsync(prompt =>
        {
            if (sent || !table.AliceTurn || !table.IsMain || table.StackCount > 0) return null;
            sent = true;
            var offer = Assert.Single(prompt.LegalActions!.ActivatableAbilities,
                ability => ability.PermanentInstanceId == copy.InstanceId);
            return new ActivateAbilityCommand(copy.InstanceId, offer.AbilityId);
        });
        Assert.True(table.Problems.Count == 0, string.Join(Environment.NewLine, table.Problems));
        Assert.True(sent);
        Assert.True(copy.IsTapped);
        Assert.True(helper.IsTapped);
        Assert.False(donor.IsTapped);
        Assert.Equal(identity, copy.Ref);
        Assert.Equal(1, copy.Counters.Count(CounterType.PlusOnePlusOne));
    }

    [Fact]
    public Task HollowhengeHuntmasterKeepsItsUnreadBackText() =>
        CheckUnreadBack("Avabruck Caretaker // Hollowhenge Huntmaster", "Hollowhenge Huntmaster",
            "put two +1/+1 counters on each creature you control");

    [Fact]
    public Task BallistaWielderKeepsItsUnreadActivation() =>
        CheckUnreadBack("Ballista Watcher // Ballista Wielder", "Ballista Wielder",
            "A creature dealt damage this way can't block this turn.");

    [Theory]
    [InlineData("Baneblade Scoundrel // Baneclaw Marauder", "Baneclaw Marauder", "Whenever a creature blocking")]
    [InlineData("Child of the Pack // Savage Packmate", "Savage Packmate", "Other creatures you control get +1/+0")]
    [InlineData("Hound Tamer // Untamed Pup", "Untamed Pup", "Other Wolves and Werewolves you control have trample")]
    [InlineData("Howlpack Piper // Wildsong Howler", "Wildsong Howler", "Whenever this creature enters or transforms")]
    [InlineData("Infestation Expert // Infested Werewolf", "Infested Werewolf", "create two 1/1 green Insect")]
    [InlineData("Ill-Tempered Loner // Howlpack Avenger", "Howlpack Avenger", "Whenever a permanent you control is dealt damage")]
    [InlineData("Tovolar, Dire Overlord // Tovolar, the Midnight Scourge", "Tovolar, the Midnight Scourge", "Whenever a Wolf or Werewolf")]
    public Task TheReviewSamplesKeepTheirUnreadBackText(string name, string back, string text) =>
        CheckUnreadBack(name, back, text);

    [Fact]
    public async Task UntamedPupUsesTheSharedCounterActivation()
    {
        const string name = "Hound Tamer // Untamed Pup";
        var table = LiveTable.Create(new Seat(Battlefield: [name, "Grizzly Bears",
            "Forest", "Forest", "Forest", "Forest"]), new Seat());
        using var facade = table.Facade;
        var card = (Permanent)table.In(table.Alice, ZoneType.Battlefield, name);
        var target = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Grizzly Bears");
        table.PreferTargets.Add(target.InstanceId);
        table.Alice.Game!.DayNight.BecomeNight();
        Assert.Equal("Untamed Pup", card.Name);
        var activated = false;
        await table.RunAsync(prompt =>
        {
            if (activated || !table.AliceTurn || !table.IsMain || table.StackCount > 0) return null;
            var offer = Assert.Single(prompt.LegalActions!.ActivatableAbilities,
                ability => ability.PermanentInstanceId == card.InstanceId);
            activated = true;
            return new ActivateAbilityCommand(card.InstanceId, offer.AbilityId);
        });
        Assert.True(table.Problems.Count == 0, string.Join(Environment.NewLine, table.Problems));
        Assert.True(activated);
        Assert.Equal(1, target.Counters.Count(CounterType.PlusOnePlusOne));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TokensAndSimulationCopiesKeepThePrintedFaceActivation(bool backUp)
    {
        const string name = "Town Gossipmonger // Incited Rabble";
        var table = LiveTable.Create(new Seat(Battlefield: [name, "Grizzly Bears", "Plains", "Plains"]), new Seat());
        using var facade = table.Facade;
        var donor = (Permanent)table.In(table.Alice, ZoneType.Battlefield, name);
        if (backUp)
        {
            var context = ResolutionContext.For(table.Alice, null, null, null);
            Assert.True(Transforming.Transform(context, donor));
        }
        var token = Assert.Single(TokenFactory.CreateCopies(donor, table.Alice));

        var simulation = GameStateCloner.Clone([table.Alice, table.Bob]);
        foreach (var card in new[] { donor, token })
        {
            var original = Assert.Single(card.Abilities.OfType<ActivatedAbility>());
            var clone = (Permanent)simulation.CardMap[card.InstanceId];
            var copied = Assert.Single(clone.Abilities.OfType<ActivatedAbility>());
            Assert.Equal(backUp, clone.MdfcState!.IsBackFace);
            Assert.Equal(donor.GetEffectiveName(), clone.GetEffectiveName());
            Assert.Equal(original.Label, copied.Label);
            Assert.Same(clone, copied.Source);
            Assert.NotSame(original, copied);
        }

        // Once it untaps, a token copying either face can pay that face's cost in play.
        var activated = false;
        await table.RunAsync(prompt =>
        {
            if (activated || !table.AliceTurn || !table.IsMain || table.StackCount > 0) return null;
            var offer = Assert.Single(prompt.LegalActions!.ActivatableAbilities,
                ability => ability.PermanentInstanceId == token.InstanceId);
            activated = true;
            return new ActivateAbilityCommand(token.InstanceId, offer.AbilityId);
        });
        Assert.True(table.Problems.Count == 0, string.Join(Environment.NewLine, table.Problems));
        Assert.True(activated);
        Assert.True(token.MdfcState!.IsBackFace);
    }

    private static async Task CheckUnreadBack(string name, string back, string text)
    {
        var table = LiveTable.Create(new Seat(Battlefield: [name]), new Seat());
        using var facade = table.Facade;
        var card = (Permanent)table.In(table.Alice, ZoneType.Battlefield, name);
        var row = EmbeddedCardRepository.Shared.GetByName(name)!;
        var result = PrintedStructure.Compare(row, card, table.Alice);
        var sawBack = false;
        await table.RunAsync(_ =>
        {
            if (!table.AliceTurn || !table.IsMain) return null;
            table.Alice.Game!.DayNight.BecomeNight();
            sawBack = card.Name == back;
            return null;
        });
        Assert.True(table.Problems.Count == 0, string.Join(Environment.NewLine, table.Problems));
        Assert.True(sawBack);
        Assert.Contains(back, result.FacesNotBuilt);
        Assert.Contains(result.UnreadParagraphs, line => line.StartsWith(back, StringComparison.Ordinal) && line.Contains(text));
    }

    [Fact]
    public async Task DireStrainDemolisherCountersASpellWhenWardThreeCannotBePaid()
    {
        const string name = "Burly Breaker // Dire-Strain Demolisher";
        var table = LiveTable.Create(new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Mountain", "Mountain"]),
            new Seat(Battlefield: [name]));
        using var facade = table.Facade;
        var card = (Permanent)table.In(table.Bob, ZoneType.Battlefield, name);
        var bolt = table.In(table.Alice, ZoneType.Hand, "Lightning Bolt");
        table.PreferTargets.Add(card.InstanceId);
        table.TargetOrder.Enqueue(card.InstanceId);
        table.Alice.Game!.DayNight.BecomeNight();
        Assert.Equal("Dire-Strain Demolisher", card.Name);
        var countered = new List<SpellCounteredEvent>();
        facade.EventBus.Subscribe<SpellCounteredEvent>(countered.Add);
        var cast = false;
        await table.RunAsync(table.InMain(() =>
        {
            cast = true;
            return LiveTable.Cast(bolt);
        }));
        Assert.True(table.Problems.Count == 0, string.Join(Environment.NewLine, table.Problems));
        Assert.True(cast);
        Assert.Contains(card.Abilities.OfType<KeywordAbility>(), keyword => keyword.Keyword == "Ward" && keyword.Arg == 3);
        Assert.Single(countered);
        Assert.Equal(ZoneType.Graveyard, bolt.Zone);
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
