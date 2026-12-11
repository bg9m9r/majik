using Majik.Core.Abilities;
using Majik.Core.Cards.Types;
using Majik.Core.Definitions;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Simulation;
using Majik.Core.Tokens;
using Majik.Core.ValueObjects;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

[Trait("Category", "Guard")]
public sealed class PrintedFlipCardsGuardTests
{
    [Fact]
    public void AllFlipPrintingsBuildBothHalves()
    {
        var rows = EmbeddedCardRepository.Shared.Search(null, implementedOnly: false, limit: int.MaxValue)
            .Where(row => row.Layout == "flip").ToArray();
        Assert.Equal(20, rows.Length);
        foreach (var row in rows)
        {
            var result = PrintedStructure.Results()[row.Name];
            Assert.Empty(result.FacesNotBuilt);
            Assert.Empty(result.Differences);
            Assert.NotNull(CardImplementation.RefusalOf(row.Name));
        }
    }
}

[Trait("NotAGuard", "Exercises flip instructions in a facade game.")]
public sealed class PrintedFlipCardsInAGameTests
{
    private const string HomuraPrinting = "Homura, Human Ascendant // Homura's Essence";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HomuraReturnsAsAnEnchantmentAndGrantsItsAbilities(bool threeSeats)
    {
        var attacker = new Seat(Hand: ["Murder", "Flickerwisp"],
            Battlefield: ["Swamp", "Swamp", "Swamp", "Plains", "Plains", "Plains", "Authority of the Consuls"]);
        var defender = new Seat(Battlefield: [HomuraPrinting, "Grizzly Bears", "Mountain"]);
        var table = threeSeats ? LiveTable.Create(attacker, defender, new Seat()) : LiveTable.Create(attacker, defender);
        using var facade = table.Facade;
        var homura = (Permanent)table.In(table.Bob, ZoneType.Battlefield, HomuraPrinting);
        var bear = (Permanent)table.In(table.Bob, ZoneType.Battlefield, "Grizzly Bears");
        var original = homura.Ref;
        var entries = new List<string>();
        var transforms = 0;
        facade.EventBus.Subscribe<PermanentFaceChanged>(_ => transforms++);
        facade.EventBus.Subscribe<CardMovedEvent>(e =>
        {
            if (e.Card != homura || e.ToZone != ZoneType.Battlefield) return;
            entries.Add(homura.Name);
            if (e.FromZone == ZoneType.Graveyard)
            {
                Assert.Equal([CardType.Enchantment], homura.CardTypes);
                Assert.Contains(CardSupertype.Legendary, homura.Supertypes);
            }
        });
        table.PreferTargets.Add(homura.InstanceId);
        var stage = 0;
        await table.RunAsync(_ =>
        {
            if (!table.AliceTurn || !table.IsMain || table.StackCount != 0) return null;
            if (stage == 0)
            {
                stage++;
                return LiveTable.Cast(table.In(table.Alice, ZoneType.Hand, "Murder"));
            }
            if (stage == 2)
            {
                Assert.Equal(5, bear.GetEffectivePower());
                stage++;
                return LiveTable.Cast(table.In(table.Alice, ZoneType.Hand, "Flickerwisp"));
            }
            return null;
        }, prompt =>
        {
            if (stage != 1 || homura.Zone != ZoneType.Battlefield || homura.Ref == original || table.StackCount != 0) return null;
            Assert.Equal("Homura's Essence", homura.Name);
            Assert.Equal([CardType.Enchantment], homura.CardTypes);
            Assert.Contains(CardSupertype.Legendary, homura.Supertypes);
            Assert.Equal("{4}{R}{R}", homura.ManaCost);
            Assert.Equal([ManaColor.Red], CardColors.GetColors(homura));
            Assert.False(homura.IsTapped);
            Assert.True(Majik.Core.Combat.CombatAbilities.HasFlying(bear));
            Assert.Equal(4, bear.GetEffectivePower());
            var pump = Assert.Single(prompt.LegalActions!.ActivatableAbilities, a => a.PermanentInstanceId == bear.InstanceId);
            stage++;
            return new ActivateAbilityCommand(bear.InstanceId, pump.AbilityId);
        });
        Assert.True(table.Problems.Count == 0, string.Join("\n", table.Problems));
        Assert.Equal(new[] { "Homura's Essence", "Homura, Human Ascendant" }, entries);
        Assert.False(homura.IsFlipped);
        Assert.Equal(0, transforms);
        Assert.Equal(0, homura.MdfcState?.TransformCount ?? 0);
        Assert.False(Majik.Core.Combat.CombatAbilities.HasFlying(bear));
    }

    [Fact]
    public async Task ExilingHomuraInResponsePreventsItsReturn()
    {
        var table = LiveTable.Create(new Seat(Hand: ["Murder", "Cremate"],
            Battlefield: ["Swamp", "Swamp", "Swamp", "Swamp"]), new Seat(Battlefield: [HomuraPrinting]));
        using var facade = table.Facade;
        var homura = table.In(table.Bob, ZoneType.Battlefield, HomuraPrinting);
        table.PreferTargets.Add(homura.InstanceId);
        var stage = 0;
        await table.RunAsync(_ =>
        {
            if (!table.AliceTurn || !table.IsMain) return null;
            if (stage == 0 && table.StackCount == 0)
            {
                stage++;
                return LiveTable.Cast(table.In(table.Alice, ZoneType.Hand, "Murder"));
            }
            if (stage == 1 && homura.Zone == ZoneType.Graveyard && table.StackCount == 1)
            {
                stage++;
                return LiveTable.Cast(table.In(table.Alice, ZoneType.Hand, "Cremate"));
            }
            return null;
        });
        Assert.True(table.Problems.Count == 0, string.Join("\n", table.Problems));
        Assert.Equal(ZoneType.Exile, homura.Zone);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CopyOfHomuraReturnsAsItsOwnPrintingUnlessItIsAToken(bool token)
    {
        var table = LiveTable.Create(new Seat(Hand: ["Murder"],
            Battlefield: ["Swamp", "Swamp", "Swamp", "Grizzly Bears"]), new Seat(Battlefield: [HomuraPrinting]));
        using var facade = table.Facade;
        var homura = (Permanent)table.In(table.Bob, ZoneType.Battlefield, HomuraPrinting);
        var bear = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Grizzly Bears");
        if (token) bear = Assert.Single(TokenFactory.CreateCopies(homura, table.Alice));
        else CopyEffects.RegisterCopy(table.Alice.Game!.Services.Effects, bear, homura);
        Assert.Equal("Homura, Human Ascendant", bear.GetEffectiveName());
        var before = bear.Ref;
        table.PreferTargets.Add(bear.InstanceId);
        await table.RunAsync(table.InMain(() => LiveTable.Cast(table.In(table.Alice, ZoneType.Hand, "Murder"))));
        Assert.True(table.Problems.Count == 0, string.Join("\n", table.Problems));
        Assert.NotEqual(before, bear.Ref);
        if (token)
        {
            Assert.DoesNotContain(bear, table.Alice.Zones.Battlefield.GetCards());
            return;
        }
        Assert.Equal(ZoneType.Battlefield, bear.Zone);
        Assert.False(bear.IsFlipped);
        Assert.Equal("Grizzly Bears", bear.GetEffectiveName());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Validates("Orochi Eggwatcher // Shidako, Broodmistress", 2)]
    public async Task EggwatcherFlipsAndOffersShidakosActivation(bool threeSeats)
    {
        const string printing = "Orochi Eggwatcher // Shidako, Broodmistress";
        var seats = new List<Seat>
        {
            new(Battlefield: [printing, "Grizzly Bears", .. Enumerable.Repeat("Llanowar Elves", 7),
                "Forest", "Forest", "Forest", "Forest"]),
            new(),
        };
        if (threeSeats) seats.Add(new());
        var table = threeSeats ? LiveTable.Create(seats[0], seats[1], seats[2]) : LiveTable.Create(seats[0], seats[1]);
        using var facade = table.Facade;
        var eggwatcher = (Permanent)table.In(table.Alice, ZoneType.Battlefield, printing);
        var bear = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Grizzly Bears");
        Assert.Single(eggwatcher.Abilities.OfType<ActivatedAbility>());
        var reference = eggwatcher.Ref;
        table.TargetOrder.Enqueue(bear.InstanceId);
        var sacrifice = table.Alice.Zones.Battlefield.GetCards().First(card => card.Name == "Llanowar Elves");
        table.PreferTargets.Add(sacrifice.InstanceId);
        eggwatcher.Counters.Add(CounterType.PlusOnePlusOne, 1);
        var usedFront = false;
        var usedBack = false;
        var finished = false;
        Guid frontAbility = default;

        await table.RunAsync(prompt =>
        {
            if (!table.AliceTurn || !table.IsMain || table.StackCount != 0 || finished) return null;
            var offers = prompt.LegalActions!.ActivatableAbilities
                .Where(ability => ability.PermanentInstanceId == eggwatcher.InstanceId).ToArray();
            if (!usedFront)
            {
                Assert.Equal("Orochi Eggwatcher", eggwatcher.Name);
                frontAbility = Assert.Single(offers).AbilityId;
                usedFront = true;
                return new ActivateAbilityCommand(eggwatcher.InstanceId, frontAbility);
            }
            if (!usedBack)
            {
                Assert.Single(eggwatcher.Abilities.OfType<ActivatedAbility>());
                Assert.Equal("Shidako, Broodmistress", eggwatcher.Name);
                Assert.Equal(reference, eggwatcher.Ref);
                Assert.Equal(1, eggwatcher.Counters.Count(CounterType.PlusOnePlusOne));
                var back = Assert.Single(offers);
                Assert.NotEqual(frontAbility, back.AbilityId);
                var snapshot = facade.GetStateFor(table.Alice.Id)!.Players[0].Battlefield.Cards
                    .Single(card => card.InstanceId == eggwatcher.InstanceId);
                Assert.Equal("{2}{G}", snapshot.ManaCost);
                Assert.True(snapshot.FaceStatus?.IsFlipped);
                usedBack = true;
                return new ActivateAbilityCommand(eggwatcher.InstanceId, back.AbilityId);
            }
            Assert.Equal(ZoneType.Graveyard, sacrifice.Zone);
            Assert.Equal(ZoneType.Battlefield, bear.Zone);
            Assert.Equal(5, bear.GetEffectivePower());
            finished = true;
            return null;
        });

        Assert.True(table.Problems.Count == 0, string.Join("\n", table.Problems));
        Assert.True(finished);
    }

    [Fact]
    public async Task DamageTriggersFlipInPlaceAndTheLegendRuleSeesTheAlternateName()
    {
        const string printing = "Akki Lavarunner // Tok-Tok, Volcano Born";
        var table = LiveTable.Create(new Seat(Battlefield: [printing, printing, "Bonesplitter"]), new Seat());
        using var facade = table.Facade;
        var pair = table.Alice.Zones.Battlefield.GetCards().OfType<Permanent>()
            .Where(card => card.PrintedDefinition?.Name == printing).ToArray();
        Assert.Equal(2, pair.Length);
        var first = pair[0];
        var equipment = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Bonesplitter");
        equipment.AttachTo(first);
        first.Counters.Add(CounterType.PlusOnePlusOne, 1);
        first.LiveState.MarkedDamage = 1;
        var id = first.Ref;
        var sawFlip = false;
        var transforms = 0;
        facade.EventBus.Subscribe<PermanentFaceChanged>(_ => transforms++);
        foreach (var creature in pair) table.Attack.Add(creature.InstanceId);
        table.PreferTargets.Add(first.InstanceId);

        await table.RunAsync(_ =>
        {
            if (!first.IsFlipped || sawFlip) return null;
            Assert.Equal(id, first.Ref);
            Assert.Equal(1, first.MarkedDamage);
            Assert.Equal(1, first.Counters.Count(CounterType.PlusOnePlusOne));
            Assert.Same(first, equipment.AttachedTo);
            Assert.Equal("Tok-Tok, Volcano Born", first.Name);
            Assert.Contains(CardSupertype.Legendary, first.Supertypes);
            Assert.Equal("{3}{R}", first.ManaCost);
            Assert.Equal(4, first.ManaCostValue.TotalValue);
            Assert.Equal([ManaColor.Red], CardColors.GetColors(first));
            sawFlip = true;
            return null;
        });

        Assert.True(table.Problems.Count == 0, string.Join("\n", table.Problems));
        Assert.True(sawFlip);
        Assert.Equal(0, transforms);
        Assert.Equal("Tok-Tok, Volcano Born", Assert.Single(pair, c => c.Zone == ZoneType.Battlefield).Name);
        var dead = Assert.Single(pair, c => c.Zone == ZoneType.Graveyard);
        Assert.False(dead.IsFlipped);
        Assert.Equal("Akki Lavarunner", dead.Name);
    }

    [Fact]
    public async Task LifeStateTriggerMakesALegendaryEnchantment()
    {
        const string printing = "Rune-Tail, Kitsune Ascendant // Rune-Tail's Essence";
        var table = LiveTable.Create(new Seat(Battlefield: [printing]), new Seat());
        using var facade = table.Facade;
        var runeTail = (Permanent)table.In(table.Alice, ZoneType.Battlefield, printing);
        table.Alice.SetLifeTotal(30);

        await table.RunAsync(_ => null);

        Assert.True(table.Problems.Count == 0, string.Join("\n", table.Problems));
        Assert.True(runeTail.IsFlipped);
        Assert.Equal("Rune-Tail's Essence", runeTail.Name);
        Assert.Equal([CardType.Enchantment], runeTail.CardTypes);
        Assert.Null(runeTail.PrintedPowerToughness);
        Assert.Equal("{2}{W}", runeTail.ManaCost);
    }

    [Fact]
    public async Task ArcaneSpellsEarnKiAndTheEndStepFlipsTheCreature()
    {
        const string printing = "Budoka Pupil // Ichiga, Who Topples Oaks";
        var table = LiveTable.Create(new Seat(Hand: ["Lava Spike", "Lava Spike"],
            Battlefield: [printing, "Mountain", "Mountain"]), new Seat());
        using var facade = table.Facade;
        var pupil = (Permanent)table.In(table.Alice, ZoneType.Battlefield, printing);
        var spells = table.Alice.Zones.Hand.GetCards().Where(card => card.Name == "Lava Spike").ToArray();
        var next = 0;

        await table.RunAsync(prompt => table.AliceTurn && table.IsMain && table.StackCount == 0 && next < spells.Length
            ? LiveTable.Cast(spells[next++]) : null);

        Assert.True(table.Problems.Count == 0, string.Join("\n", table.Problems));
        Assert.Equal(2, pupil.Counters.Count(CounterType.Ki));
        Assert.Equal("Ichiga, Who Topples Oaks", pupil.Name);
        Assert.True(pupil.IsFlipped);
    }

    [Fact]
    public async Task CopyUsesTheReceiversStatusAndBlinkStartsAFreshObject()
    {
        const string printing = "Orochi Eggwatcher // Shidako, Broodmistress";
        var table = LiveTable.Create(new Seat(Hand: ["Ephemerate"],
            Battlefield: [printing, "Grizzly Bears", .. Enumerable.Repeat("Llanowar Elves", 7),
                .. Enumerable.Repeat("Forest", 6), "Plains"]), new Seat());
        using var facade = table.Facade;
        var original = (Permanent)table.In(table.Alice, ZoneType.Battlefield, printing);
        var receiver = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var blink = table.In(table.Alice, ZoneType.Hand, "Ephemerate");
        table.PreferTargets.Add(original.InstanceId);
        var originalReference = original.Ref;
        var receiverReference = receiver.Ref;
        var stage = 0;

        await table.RunAsync(prompt =>
        {
            if (!table.AliceTurn || !table.IsMain || table.StackCount != 0) return null;
            ActivateAbilityCommand Activate(Permanent permanent) => new(permanent.InstanceId,
                Assert.Single(prompt.LegalActions!.ActivatableAbilities, a => a.PermanentInstanceId == permanent.InstanceId).AbilityId);
            switch (stage)
            {
                case 0:
                    stage++;
                    return Activate(original);
                case 1:
                    Assert.True(original.IsFlipped);
                    var effect = new EffectDef.FlipSelf();
                    effect.Resolve(new EffectContext(ResolutionContext.Legacy with { Controller = table.Alice }, original)).GetAwaiter().GetResult();
                    Assert.True(original.IsFlipped);
                    Assert.Equal(originalReference, original.Ref);
                    var token = Assert.Single(TokenFactory.CreateCopies(original, table.Alice));
                    Assert.False(token.IsFlipped);
                    Assert.Equal("Orochi Eggwatcher", token.GetEffectiveName());
                    Assert.Equal(2, token.PrintedDefinition!.Faces.Count);
                    CopyEffects.RegisterCopy(table.Alice.Game!.Services.Effects, receiver, original);
                    stage++;
                    return null;
                case 2:
                    Assert.False(receiver.IsFlipped);
                    var state = facade.GetStateFor(table.Alice.Id)!.Players[0].Battlefield.Cards
                        .Single(card => card.InstanceId == receiver.InstanceId);
                    Assert.Equal("Orochi Eggwatcher", state.Name);
                    Assert.Equal(0, Assert.Single(state.FaceStatus!.SelectedOrdinals));
                    Assert.Equal(3, state.ManaValue);
                    Assert.Contains("Green", state.Colors!);
                    stage++;
                    return LiveTable.Cast(blink);
                case 3:
                    Assert.NotEqual(originalReference, original.Ref);
                    Assert.Equal("Orochi Eggwatcher", original.Name);
                    Assert.False(original.IsFlipped);
                    stage++;
                    return Activate(receiver);
                case 4:
                    Assert.Equal(receiverReference, receiver.Ref);
                    Assert.True(receiver.IsFlipped);
                    var flipped = facade.GetStateFor(table.Alice.Id)!.Players[0].Battlefield.Cards
                        .Single(card => card.InstanceId == receiver.InstanceId);
                    Assert.Equal("Shidako, Broodmistress", flipped.Name);
                    Assert.Equal(1, Assert.Single(flipped.FaceStatus!.SelectedOrdinals));
                    Assert.Equal(3, flipped.ManaValue);
                    Assert.Contains("Green", flipped.Colors!);
                    var sim = GameStateCloner.Clone(facade.Seats);
                    var simulated = Assert.IsAssignableFrom<Permanent>(sim.Players[0].Zones.Battlefield.GetCards()
                        .Single(card => card.InstanceId == receiver.InstanceId));
                    Assert.True(simulated.IsFlipped);
                    Assert.Equal("Shidako, Broodmistress", simulated.GetEffectiveName());
                    Assert.Single(prompt.LegalActions!.ActivatableAbilities, a => a.PermanentInstanceId == receiver.InstanceId);
                    stage++;
                    return null;
                default:
                    return null;
            }
        });

        Assert.True(table.Problems.Count == 0, string.Join("\n", table.Problems));
        Assert.Equal(5, stage);
    }

    [Fact]
    public async Task TheFourthSpellFlipsThePermanent()
    {
        const string printing = "Erayo, Soratami Ascendant // Erayo's Essence";
        var table = LiveTable.Create(new Seat(Hand: ["Ornithopter", "Ornithopter", "Ornithopter", "Ornithopter"],
            Battlefield: [printing]), new Seat());
        using var facade = table.Facade;
        var erayo = (Permanent)table.In(table.Alice, ZoneType.Battlefield, printing);
        var spells = table.Alice.Zones.Hand.GetCards().ToArray();
        var next = 0;

        await table.RunAsync(_ =>
        {
            if (!table.AliceTurn || !table.IsMain || table.StackCount != 0 || next == spells.Length) return null;
            Assert.False(erayo.IsFlipped);
            return LiveTable.Cast(spells[next++]);
        });

        Assert.True(table.Problems.Count == 0, string.Join("\n", table.Problems));
        Assert.Equal(4, next);
        Assert.Equal("Erayo's Essence", erayo.Name);
    }

    [Fact]
    public async Task GainingFlyingFlipsThePermanent()
    {
        const string printing = "Student of Elements // Tobita, Master of Winds";
        var table = LiveTable.Create(new Seat(Hand: ["Jump"], Battlefield: [printing, "Island"]), new Seat());
        using var facade = table.Facade;
        var student = (Permanent)table.In(table.Alice, ZoneType.Battlefield, printing);
        var jump = table.In(table.Alice, ZoneType.Hand, "Jump");
        table.PreferTargets.Add(student.InstanceId);
        var cast = false;

        await table.RunAsync(_ =>
        {
            if (!table.AliceTurn || !table.IsMain || table.StackCount != 0 || cast) return null;
            Assert.False(student.IsFlipped);
            cast = true;
            return LiveTable.Cast(jump);
        });

        Assert.True(table.Problems.Count == 0, string.Join("\n", table.Problems));
        Assert.Equal("Tobita, Master of Winds", student.Name);
    }

    [Theory]
    [InlineData(7, false)]
    [InlineData(8, true)]
    public async Task TheDrawCountsTowardTheFlipThreshold(int startingHand, bool flips)
    {
        const string printing = "Jushi Apprentice // Tomoya the Revealer";
        var table = LiveTable.Create(new Seat(Hand: Enumerable.Repeat("Wastes", startingHand).ToArray(),
            Battlefield: [printing, "Island", "Island", "Island"]), new Seat());
        using var facade = table.Facade;
        var apprentice = (Permanent)table.In(table.Alice, ZoneType.Battlefield, printing);
        var activated = false;
        int? resolvedHand = null;

        await table.RunAsync(prompt =>
        {
            if (!table.AliceTurn || !table.IsMain || table.StackCount != 0) return null;
            if (activated)
            {
                resolvedHand ??= table.Alice.Zones.Hand.GetCards().Count();
                return null;
            }
            Assert.Equal(startingHand, table.Alice.Zones.Hand.GetCards().Count());
            var offer = Assert.Single(prompt.LegalActions!.ActivatableAbilities, a => a.PermanentInstanceId == apprentice.InstanceId);
            activated = true;
            return new ActivateAbilityCommand(apprentice.InstanceId, offer.AbilityId);
        });

        Assert.True(table.Problems.Count == 0, string.Join("\n", table.Problems));
        Assert.True(activated);
        Assert.Equal(startingHand + 1, resolvedHand);
        Assert.Equal(flips, apprentice.IsFlipped);
    }
}
