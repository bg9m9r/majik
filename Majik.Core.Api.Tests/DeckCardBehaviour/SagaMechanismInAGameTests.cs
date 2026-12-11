using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

[Trait("Category", "DeckCardBehaviour")]
public sealed class SagaMechanismInAGameTests
{
    private const string Fable = "Fable of the Mirror-Breaker";
    private static readonly string[] Mountains = ["Mountain", "Mountain", "Mountain"];

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    public async Task CastingFable_PutsLoreAndOffersPriorityForEachChapter(bool threeSeats, int expected)
    {
        var alice = new Seat(Hand: [Fable], Battlefield: expected == 2 ? [.. Mountains, "Doubling Season"] : Mountains);
        var table = threeSeats ? LiveTable.Create(alice, new Seat(), new Seat()) : LiveTable.Create(alice, new Seat());
        var fable = (Permanent)table.In(table.Alice, ZoneType.Hand, Fable);
        var placements = new List<(string, int)>();
        var mostChaptersOnStack = 0;
        table.Facade.EventBus.Subscribe<CounterAddedEvent>(e =>
        {
            if (ReferenceEquals(e.Target, fable))
                placements.Add((e.CounterType.Name, e.Amount));
        });

        await table.RunAsync(table.InMain(() => LiveTable.Cast(fable)), p =>
        {
            if (table.Facade.LiveStack.Top is ITriggeredAbility ability && ReferenceEquals(ability.Source, fable))
                mostChaptersOnStack = Math.Max(mostChaptersOnStack, table.StackCount);
            return null;
        });

        table.Problems.Should().BeEmpty();
        fable.Zone.Should().Be(ZoneType.Battlefield);
        placements.Should().Equal([("Lore", expected)]);
        mostChaptersOnStack.Should().Be(expected);
    }

    [Fact]
    public async Task OpponentCanDestroyFableInResponseToTheFinalChapter()
    {
        var table = LiveTable.Create(
            new Seat(Hand: [Fable], Battlefield: Mountains),
            new Seat(Hand: ["Disenchant"], Battlefield: ["Plains", "Plains"]));
        var fable = (Permanent)table.In(table.Alice, ZoneType.Hand, Fable);
        var disenchant = table.In(table.Bob, ZoneType.Hand, "Disenchant");
        table.PreferTargets.Add(fable.InstanceId);
        var responded = false;

        GameCommand? Respond(PromptDto prompt)
        {
            if (responded || fable.SagaState?.LoreCounters != 3 ||
                table.Facade.LiveStack.Top is not ITriggeredAbility ability || !ReferenceEquals(ability.Source, fable))
                return null;

            responded = true;
            return LiveTable.Cast(disenchant);
        }

        await table.RunAsync(table.InMain(() => LiveTable.Cast(fable)), Respond, maxTurns: 5);

        table.Problems.Should().BeEmpty();
        responded.Should().BeTrue();
        fable.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public async Task TheirMainPhaseAdvancesABorrowedSagaForItsController()
    {
        var table = LiveTable.Create(new Seat(), new Seat(Battlefield: [Fable]));
        var fable = (Permanent)table.In(table.Bob, ZoneType.Battlefield, Fable);
        fable.ChangeController(table.Alice);
        var onStackForAlice = false;

        await table.RunAsync(p =>
        {
            if (table.Facade.LiveStack.Top is ITriggeredAbility ability && ReferenceEquals(ability.Source, fable))
                onStackForAlice |= ReferenceEquals(ability.Controller, table.Alice);
            return null;
        });

        table.Problems.Should().BeEmpty();
        fable.SagaState!.LoreCounters.Should().Be(1);
        onStackForAlice.Should().BeTrue();
    }

    [Fact]
    public async Task UngatedReadAheadOnAnImmediateReturnFaultsOnlyThatGame()
    {
        var table = LiveTable.Create(
            new Seat(Hand: ["Banishing Light"], Battlefield: ["Plains", "Plains", "Plains"]),
            new Seat(Hand: ["Disenchant"], Battlefield: [Fable, "Barbara Wright", "Plains", "Plains"]));
        var light = table.In(table.Alice, ZoneType.Hand, "Banishing Light");
        var fable = (Permanent)table.In(table.Bob, ZoneType.Battlefield, Fable);
        var disenchant = table.In(table.Bob, ZoneType.Hand, "Disenchant");
        table.ModeAnswer = 1;
        table.PreferTargets.Add(fable.InstanceId);
        var destroyed = false;

        await table.RunAsync(table.InMain(() => LiveTable.Cast(light)), _ =>
        {
            if (destroyed || fable.Zone != ZoneType.Exile || table.StackCount > 0) return null;
            destroyed = true;
            table.PreferTargets.Clear();
            table.PreferTargets.Add(light.InstanceId);
            return LiveTable.Cast(disenchant);
        });

        table.Problems.Should().ContainSingle().Which.Should().Match("*game faulted:*Read ahead*#4801*");
        destroyed.Should().BeTrue();
        light.Zone.Should().Be(ZoneType.Graveyard);
        fable.Zone.Should().Be(ZoneType.Exile);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    public async Task DoppelgangsFableCopyEntersWithItsChosenChapter(bool readAhead, int expected)
    {
        string[] battlefield = [Fable, "Forest", "Island", "Island", "Forest", "Forest"];
        var table = LiveTable.Create(
            new Seat(Hand: ["Doppelgang"], Battlefield: readAhead ? [.. battlefield, "Barbara Wright"] : battlefield),
            new Seat());
        table.ModeAnswer = 1;
        var original = (Permanent)table.In(table.Alice, ZoneType.Battlefield, Fable);
        var doppelgang = table.In(table.Alice, ZoneType.Hand, "Doppelgang");
        table.PreferTargets.Add(original.InstanceId);

        await table.RunAsync(table.InMain(() => LiveTable.Cast(doppelgang, x: 1)));

        table.Problems.Should().BeEmpty();
        var copy = table.Alice.Zones.Battlefield.GetCards().OfType<Permanent>()
            .Should().ContainSingle(p => p.IsToken && p.GetEffectiveName() == Fable).Subject;
        copy.SagaState.Should().NotBeNull();
        copy.SagaState!.LoreCounters.Should().Be(expected);
    }

    [Theory]
    [InlineData("Doubling Season", 1)]
    [InlineData("Innkeeper's Talent", 2)]
    public async Task ThePrecombatPlacementIsNotAnEffect(string replacement, int expected)
    {
        var table = LiveTable.Create(new Seat(Battlefield: [Fable, replacement]), new Seat());
        var saga = (Permanent)table.In(table.Alice, ZoneType.Battlefield, Fable);
        if (expected == 2)
        {
            var talent = (Permanent)table.In(table.Alice, ZoneType.Battlefield, replacement);
            talent.ClassState!.LevelUp();
            talent.ClassState.LevelUp();
        }

        await table.RunAsync(_ => null);

        table.Problems.Should().BeEmpty();
        saga.SagaState!.LoreCounters.Should().Be(expected);
    }

    [Fact]
    public async Task ProliferateCrossesFablesSecondChapter()
    {
        var table = LiveTable.Create(new Seat(Hand: ["Forest"], Battlefield: [Fable, "Evolution Sage"]), new Seat());
        var fable = (Permanent)table.In(table.Alice, ZoneType.Battlefield, Fable);
        var land = table.In(table.Alice, ZoneType.Hand, "Forest");
        table.PreferTargets.Add(fable.InstanceId);
        var chapters = WatchChapters(table, fable);

        await table.RunAsync(table.InMain(() => new PlayLandCommand(land.InstanceId)));

        table.Problems.Should().BeEmpty();
        chapters.Should().Equal(1, 2);
        fable.SagaState!.LoreCounters.Should().Be(2);
        fable.Counters.Count(Majik.Core.Counters.CounterType.Loyalty).Should().Be(0);
    }

    [Fact]
    public async Task RemovingAndReplacingLoreTriggersTheCrossedChapterAgain()
    {
        var table = LiveTable.Create(new Seat(Battlefield: [Fable, "Vampire Hexmage"]), new Seat());
        var fable = (Permanent)table.In(table.Alice, ZoneType.Battlefield, Fable);
        var hexmage = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Vampire Hexmage");
        var ability = hexmage.EffectiveAbilities.OfType<IActivatedAbility>().Single();
        table.PreferTargets.Add(fable.InstanceId);
        var chapters = WatchChapters(table, fable);

        await table.RunAsync(table.InMain(() => new ActivateAbilityCommand(hexmage.InstanceId, ability.Id)),
            maxTurns: 3);

        table.Problems.Should().BeEmpty();
        chapters.Should().Equal(1, 1);
        fable.SagaState!.LoreCounters.Should().Be(1);
    }

    [Fact]
    public async Task FlickerwispReturnsFableWithANewChapterOne()
    {
        var table = LiveTable.Create(new Seat(Hand: ["Flickerwisp"],
            Battlefield: [Fable, "Plains", "Plains", "Plains"]), new Seat());
        var fable = (Permanent)table.In(table.Alice, ZoneType.Battlefield, Fable);
        var original = fable.Ref;
        table.PreferTargets.Add(fable.InstanceId);
        var chapters = WatchChapters(table, fable);
        var flickerwisp = table.In(table.Alice, ZoneType.Hand, "Flickerwisp");

        await table.RunAsync(table.InMain(() => LiveTable.Cast(flickerwisp)));

        table.Problems.Should().BeEmpty();
        fable.Ref.Should().NotBe(original);
        chapters.Should().Equal(1, 1);
        fable.SagaState!.LoreCounters.Should().Be(1);
    }

    [Fact]
    public async Task TheControllerOrdersBothSagasBeforeAnyChapterResolves_WithThreeSeats()
    {
        const string other = "The Huntsman's Redemption";
        var table = LiveTable.Create(new Seat(Battlefield: [Fable, other]), new Seat(), new Seat());
        var fable = table.In(table.Alice, ZoneType.Battlefield, Fable);
        var huntsman = table.In(table.Alice, ZoneType.Battlefield, other);
        var chosen = false;
        object? top = null;
        table.OrderAnswer = p =>
        {
            var entries = p.TriggerOptions!;
            if (entries.Count != 2 || !entries.Any(e => e.SourceInstanceId == fable.InstanceId)
                || !entries.Any(e => e.SourceInstanceId == huntsman.InstanceId)) return null;
            chosen = true;
            return new OrderTriggersCommand(entries.OrderBy(e => e.SourceInstanceId == huntsman.InstanceId)
                .Select(e => e.TriggerId).ToList());
        };

        await table.RunAsync(_ => null, _ =>
        {
            if (table.StackCount == 2 && table.Facade.LiveStack.Top is ITriggeredAbility ability)
                top ??= ability.Source;
            return null;
        });

        table.Problems.Should().BeEmpty();
        chosen.Should().BeTrue();
        top.Should().BeSameAs(huntsman);
    }

    [Fact]
    public async Task UrzasSaga_GrantsManaThenConstructActivation_AndSearchesForPrintedCost()
    {
        const string name = "Urza's Saga";
        var table = LiveTable.Create(new Seat(Hand: [name], Battlefield: ["Wastes", "Wastes"],
            Library: ["Welding Jar", "Sol Ring", "Ornithopter", "Mind Stone"]), new Seat());
        var saga = (Permanent)table.In(table.Alice, ZoneType.Hand, name);
        var ring = table.Alice.Zones.Library.GetCards().Single(c => c.Name == "Sol Ring");
        table.PreferTargets.Add(ring.InstanceId);
        bool played = false, tapped = false, activated = false;
        var before = saga.EffectiveAbilities.OfType<ManaAbility>().Count();

        await table.RunAsync(p =>
        {
            if (!table.AliceTurn || !table.IsMain || table.StackCount != 0) return null;
            if (!played)
            {
                played = true;
                return new PlayLandCommand(saga.InstanceId);
            }
            if (saga.Zone != ZoneType.Battlefield) return null;
            if (!tapped && saga.SagaState?.LoreCounters == 1 &&
                saga.EffectiveAbilities.OfType<ManaAbility>().Any())
            {
                tapped = true;
                return new ActivateManaAbilityCommand(saga.InstanceId, "C");
            }
            if (!activated && saga.SagaState?.LoreCounters == 2 &&
                saga.EffectiveAbilities.OfType<IActivatedAbility>().SingleOrDefault() is { } ability)
            {
                activated = true;
                return new ActivateAbilityCommand(saga.InstanceId, ability.Id);
            }
            return null;
        }, maxTurns: 5);

        table.Problems.Should().BeEmpty();
        before.Should().Be(0);
        tapped.Should().BeTrue();
        activated.Should().BeTrue();
        table.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Should().ContainSingle(p => p.IsToken && p.Name == "Construct");
        ring.Zone.Should().Be(ZoneType.Battlefield);
        saga.Zone.Should().Be(ZoneType.Graveyard);
        saga.EffectiveAbilities.OfType<ManaAbility>().Should().BeEmpty();
        saga.EffectiveAbilities.OfType<IActivatedAbility>().Should().BeEmpty();
    }

    [Theory]
    [InlineData(false, 2, true)]
    [InlineData(true, 4, false)]
    public async Task GrantedReadAheadUsesTheActualCountDuringEntryTurn(bool doubled, int expected, bool triggers)
    {
        var table = LiveTable.Create(new Seat(Hand: [Fable],
            Battlefield: doubled ? [.. Mountains, "Barbara Wright", "Doubling Season"] : [.. Mountains, "Barbara Wright"]),
            new Seat());
        var saga = (Permanent)table.In(table.Alice, ZoneType.Hand, Fable);
        var chapters = WatchChapters(table, saga);
        var count = 0;
        table.Facade.EventBus.Subscribe<CounterAddedEvent>(e =>
        {
            if (ReferenceEquals(e.Target, saga)) count += e.Amount;
        });
        table.ModeAnswer = 1;

        await table.RunAsync(table.InMain(() => LiveTable.Cast(saga)));

        table.Problems.Should().BeEmpty();
        count.Should().Be(expected);
        chapters.Should().Equal(triggers ? [2] : []);
        saga.Zone.Should().Be(triggers ? ZoneType.Battlefield : ZoneType.Graveyard);
    }

    [Fact]
    public async Task CounteringTheFinalChapterLetsTheSagaBeSacrificed()
    {
        var table = LiveTable.Create(new Seat(Battlefield: [Fable]),
            new Seat(Hand: ["Tale's End"], Battlefield: ["Island", "Island"]));
        var saga = (Permanent)table.In(table.Alice, ZoneType.Battlefield, Fable);
        var counter = table.In(table.Bob, ZoneType.Hand, "Tale's End");
        saga.Counters.Add(Majik.Core.Counters.CounterType.Lore, 2);

        await table.RunAsync(_ => null, _ =>
        {
            if (counter.Zone != ZoneType.Hand ||
                table.Facade.LiveStack.Top is not ITriggeredAbility ability || !ReferenceEquals(ability.Source, saga))
                return null;
            table.PreferTargets.Add(table.Facade.LiveStack.TopEntryId!.Value);
            return LiveTable.Cast(counter);
        });

        table.Problems.Should().BeEmpty();
        counter.Zone.Should().Be(ZoneType.Graveyard);
        saga.Zone.Should().Be(ZoneType.Graveyard);
        saga.MdfcState!.IsBackFace.Should().BeFalse();
    }

    [Fact]
    public async Task SagaWithoutChapterAbilitiesDoesNotAdvanceOrGetSacrificed()
    {
        var table = LiveTable.Create(new Seat(Battlefield: [Fable]), new Seat());
        var saga = (Permanent)table.In(table.Alice, ZoneType.Battlefield, Fable);
        saga.Counters.Add(Majik.Core.Counters.CounterType.Lore, 3);
        table.Facade.ContinuousEffects.Register(Majik.Core.Effects.AbilityEffects.LoseAll(saga));

        await table.RunAsync(_ => null);

        table.Problems.Should().BeEmpty();
        saga.Zone.Should().Be(ZoneType.Battlefield);
        saga.SagaState!.LoreCounters.Should().Be(3);
    }

    [Fact]
    public async Task MirrormadeEnteringAsFableReceivesLoreAndTriggersAChapter()
    {
        var table = LiveTable.Create(new Seat(Hand: ["Mirrormade"],
            Battlefield: [Fable, "Island", "Island", "Island"]), new Seat());
        var source = table.In(table.Alice, ZoneType.Battlefield, Fable);
        var copy = (Permanent)table.In(table.Alice, ZoneType.Hand, "Mirrormade");
        table.PreferTargets.Add(source.InstanceId);
        var chapters = WatchChapters(table, copy);

        await table.RunAsync(table.InMain(() => LiveTable.Cast(copy)));

        table.Problems.Should().BeEmpty();
        copy.SagaState!.LoreCounters.Should().Be(1);
        chapters.Should().Equal(1);
    }

    [Fact]
    public async Task SunTitanReturnsFableFromTheGraveyardWithLore()
    {
        const string titan = "Sun Titan";
        var plains = Enumerable.Repeat("Plains", 6).ToArray();
        var table = LiveTable.Create(new Seat(Hand: [titan], Battlefield: plains, Graveyard: [Fable]), new Seat());
        var saga = (Permanent)table.In(table.Alice, ZoneType.Graveyard, Fable);
        var spell = table.In(table.Alice, ZoneType.Hand, titan);
        table.PreferTargets.Add(saga.InstanceId);
        var chapters = WatchChapters(table, saga);

        await table.RunAsync(table.InMain(() => LiveTable.Cast(spell)));

        table.Problems.Should().BeEmpty();
        saga.Zone.Should().Be(ZoneType.Battlefield);
        saga.SagaState!.LoreCounters.Should().Be(1);
        chapters.Should().Equal(1);
    }

    [Fact]
    public async Task LoyaltyPlacementAndPaymentLeaveLoreOnTheSaga()
    {
        const string insect = "Nantuko Husk";
        const string walker = "Grist, the Hunger Tide";
        var table = LiveTable.Create(new Seat(
            Battlefield: [Fable, "Heart of Kiran", "Liliana of the Veil", walker],
            Library: [insect]), new Seat());
        var saga = (Permanent)table.In(table.Alice, ZoneType.Battlefield, Fable);
        var liliana = (Planeswalker)table.In(table.Alice, ZoneType.Battlefield, "Liliana of the Veil");
        var grist = (Planeswalker)table.In(table.Alice, ZoneType.Battlefield, walker);
        var heart = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Heart of Kiran");
        var lilianaStart = liliana.Loyalty;
        var gristStart = grist.Loyalty;
        table.PreferTargets.AddRange([saga.InstanceId, liliana.InstanceId]);
        var crew = heart.EffectiveAbilities.OfType<ActivatedAbility>()
            .Single(a => a.Costs.OfType<Majik.Core.Costs.RemoveLoyaltyCounterCost>().Any());
        var plusOne = grist.EffectiveAbilities.OfType<LoyaltyAbility>().Single(a => a.LoyaltyChange == 1);

        await table.RunAsync(table.InMain(
            () => new ActivateAbilityCommand(heart.InstanceId, crew.Id),
            () =>
            {
                var lib = table.Alice.Zones.Library;
                var husk = lib.GetCards().Single(c => c.Name == insect);
                lib.RemoveCard(husk);
                lib.InsertCardAt(0, husk);
                return new ActivateLoyaltyAbilityCommand(grist.InstanceId, plusOne.Id);
            }));

        table.Problems.Should().BeEmpty();
        liliana.Loyalty.Should().Be(lilianaStart - 1);
        grist.Loyalty.Should().Be(gristStart + 2, "the activation cost and the printed ability each put one loyalty counter");
        saga.SagaState!.LoreCounters.Should().Be(1);
        saga.Counters.Count(Majik.Core.Counters.CounterType.Loyalty).Should().Be(0);
    }

    private static List<int> WatchChapters(LiveTable table, Permanent saga)
    {
        var chapters = new List<int>();
        table.Facade.EventBus.Subscribe<Majik.Core.Domain.DomainEvents.TriggeredAbilityTriggeredEvent>(e =>
        {
            if (ReferenceEquals(e.Ability.Source, saga) && e.Ability.Condition is Majik.Core.CardData.Sagas.SagaChapter chapter)
                chapters.Add(chapter.Number);
        });
        return chapters;
    }
}
