using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Definitions;
using Majik.Core.Events;
using Majik.Core.Services;
using Majik.Core.StateMachine;
using Majik.Core.Tokens;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Definitions;

/// <summary>
/// #5540, CR 714. A Saga built from its definition, played in a game, as the card and as a copy of it.
/// No pool Saga has every chapter in the grammar yet, so most games use a printed card made for the test: its
/// lines are shapes pool Sagas print, read by the same build path. Founding of Omashu plays its one read chapter.
/// </summary>
public sealed class SagaDefinitionGameTests
{
    private const string Chapters =
        "(As this Saga enters and after your draw step, add a lore counter. Sacrifice after III.)\n"
        + "I, II — Target creature you control gets +1/+1 until end of turn.\n"
        + "III — Target creature you control gains flying until end of turn.";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ItEntersWithALoreCounter_AndGetsOneAfterTheDraw_TriggeringBothHalvesOfACombinedLine(bool copy)
    {
        using var game = new TestGame();
        var bears = Bears(game);
        game.SetTurn(game.Alice);

        var saga = await Enter(game, copy, Print(Chapters), bears);

        Lore(saga).Should().Be(1);
        bears.GetEffectivePower().Should().Be(3, "chapter I resolved");

        // The next turn, with its draw. Chapter I's pump lasts until that turn's cleanup.
        var atTheEndStep = 0;
        game.Services.EventBus.Subscribe<StepStartedEvent>(e =>
        {
            if (e.StepType == StepStateType.End) atTheEndStep = bears.GetEffectivePower();
        });
        game.Script(game.Alice).QueueTargets([bears]);
        game.Place(game.Alice, "Forest", ZoneType.Library);
        await game.RunTurnAsync(game.Alice);

        Lore(saga).Should().Be(2);
        atTheEndStep.Should().Be(4, "chapter II is the same printed line");
        saga.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TwoLoreCountersAtOncePassTwoChapters_AndTheFinalOneOnTheStackDelaysTheSacrifice(bool copy)
    {
        using var game = new TestGame();
        var bears = Bears(game);
        game.SetTurn(game.Alice);
        var saga = await Enter(game, copy, Print(Chapters), bears);
        game.Script(game.Alice).QueueTargets([bears]);
        game.Script(game.Alice).QueueTargets([bears]);

        using (game.Game.EnterScope()) CountersService.Add(saga, CounterType.Lore, 2);
        game.CheckStateBasedActions();

        saga.Zone.Should().Be(ZoneType.Battlefield, "chapters II and III have not left the stack (CR 714.4)");

        await game.ResolveAsync();

        bears.GetEffectivePower().Should().Be(4, "chapters I and II each pumped it");
        bears.HasEffectiveKeyword("Flying").Should().BeTrue();
        saga.Zone.Should().NotBe(ZoneType.Battlefield, "its final chapter is done");
    }

    [Fact]
    public async Task ACopyEntersWithItsOwnLoreCounters()
    {
        using var game = new TestGame();
        var bears = Bears(game);
        game.SetTurn(game.Alice);
        var original = await Enter(game, copy: false, Print(Chapters), bears);
        game.Script(game.Alice).QueueTargets([bears]);
        using (game.Game.EnterScope()) CountersService.Add(original, CounterType.Lore, 1);
        await game.ResolveAsync();

        game.Script(game.Alice).QueueTargets([bears]);
        var copy = TokenFactory.CreateCopies(original, game.Alice, 1, game.Services.Zones).Single();
        await game.ResolveAsync();

        Lore(copy).Should().Be(1);
        Lore(original).Should().Be(2);
        bears.GetEffectivePower().Should().Be(5, "I, II, and the copy's own I");
        copy.SagaState!.FinalChapter.Should().Be(3);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadAheadStartsAtTheChosenChapter(bool copy)
    {
        using var game = new TestGame();
        var bears = Bears(game);
        game.SetTurn(game.Alice);
        var print = Print("Read ahead (Choose a chapter and start with that many lore counters.)\n"
            + "I — Target creature you control gets +5/+5 until end of turn.\n"
            + "II — Target creature you control gets +1/+1 until end of turn.\n"
            + "III — Target creature you control gains flying until end of turn.");
        game.Script(game.Alice).QueueMode(1);
        game.Script(game.Alice).QueueTargets([bears]);

        var saga = await Enter(game, copy, print, bears: null);

        Lore(saga).Should().Be(2);
        bears.GetEffectivePower().Should().Be(3, "chapter II triggered and chapter I was skipped (CR 702.155a)");
    }

    [Fact]
    public async Task AChapterTheGrammarCannotRead_RefusesTheCard_AndStillCountsTowardsTheFinalChapter()
    {
        using var game = new TestGame();
        var bears = Bears(game);
        game.SetTurn(game.Alice);
        var saga = (Permanent)DefinitionBuild.Build(Print(
            "I — Target creature you control gets +1/+1 until end of turn.\n"
            + "II — Venture into the dungeon."), game.Alice);
        game.Script(game.Alice).QueueTargets([bears]);
        await game.EnterAsync(game.Alice, saga);
        await game.ResolveAsync();

        CardImplementation.IsImplementedInFull(saga, out var reason).Should().BeFalse();
        reason.Should().Contain("Venture into the dungeon");
        saga.SagaState!.FinalChapter.Should().Be(2);
        bears.GetEffectivePower().Should().Be(3);
        saga.Zone.Should().Be(ZoneType.Battlefield, "chapter I is not its final chapter (CR 714.4)");

        using (game.Game.EnterScope()) CountersService.Add(saga, CounterType.Lore, 1);
        await game.ResolveAsync();

        saga.Zone.Should().Be(ZoneType.Graveyard);
    }

    /// <summary>CR 714.2d, 714.3b, 714.4. A pool Saga whose last chapter is read: chapters I and II do nothing yet
    /// but it advances through them, chapter III resolves, and it is sacrificed.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FoundingOfOmashuAdvancesThroughItsUnreadChapters_AndItsReadLastOneResolves(bool copy)
    {
        using var game = new TestGame();
        var bears = Bears(game);
        var power = 0;
        game.Services.EventBus.Subscribe<StepStartedEvent>(e =>
        {
            if (e.StepType == StepStateType.End) power = bears.GetEffectivePower();
        });
        for (var i = 0; i < 3; i++) game.Place(game.Alice, "Forest", ZoneType.Library);
        game.SetTurn(game.Alice);
        var saga = (Permanent)DefinitionBuild.Build(PoolPrint("Founding of Omashu"), game.Alice);
        if (copy)
        {
            game.Place(game.Alice, saga, ZoneType.Exile);
            saga = TokenFactory.CreateCopies(saga, game.Alice, 1, game.Services.Zones).Single();
        }
        else await game.EnterAsync(game.Alice, saga);
        await game.ResolveAsync();
        Lore(saga).Should().Be(1);

        await game.RunTurnAsync(game.Alice, turn: 2);
        Lore(saga).Should().Be(2);
        saga.Zone.Should().Be(ZoneType.Battlefield);
        power.Should().Be(2);

        await game.RunTurnAsync(game.Alice, turn: 3);
        power.Should().Be(3, "creatures you control get +1/+0");
        saga.Zone.Should().NotBe(ZoneType.Battlefield, "its final chapter is done");
    }

    /// <summary>CR 712.14a, 714.3a. The creature Saga on the back of a transform card, entering transformed.</summary>
    [Fact]
    public async Task ASagaCreatureBackEntersTransformed_WithItsOwnChaptersAndKeywords()
    {
        using var game = new TestGame();
        var bears = Bears(game);
        game.SetTurn(game.Alice);
        var card = (Permanent)DefinitionBuild.Build(new CardEntity
        {
            Name = "Chronicler of the Test // Chronicle Beast",
            TypeLine = "Creature — Human // Enchantment Creature — Saga Beast",
            Layout = "transform",
            Faces =
            [
                new CardEntityFace("Chronicler of the Test", "{1}{W}", "Creature — Human", "", "1", "1"),
                new CardEntityFace("Chronicle Beast", "", "Enchantment Creature — Saga Beast",
                    "I, II — Target creature you control gets +1/+1 until end of turn.\nFlying", "4", "4"),
            ],
        }.Print, game.Alice);
        game.Place(game.Alice, card);
        card.SagaState.Should().BeNull("its front is no Saga");

        game.Script(game.Alice).QueueTargets([bears]);
        using (game.Game.EnterScope())
        {
            var effect = new ResolutionContext(game.Alice, null, game.Context(game.Alice), []);
            await game.Services.Zones.MoveCardToAsync(card, ZoneType.Exile, effect, game.Alice);
            card.MdfcState!.TurnBackFaceUpToEnter();
            await game.Services.Zones.MoveCardAsync(card, ZoneType.Exile, ZoneType.Battlefield, effect, game.Alice);
        }
        await game.ResolveAsync();

        card.Name.Should().Be("Chronicle Beast");
        card.HasEffectiveKeyword("Flying").Should().BeTrue();
        Lore(card).Should().Be(1);
        card.SagaState!.FinalChapter.Should().Be(2);
        bears.GetEffectivePower().Should().Be(3);

        game.Script(game.Alice).QueueTargets([bears]);
        using (game.Game.EnterScope()) CountersService.Add(card, CounterType.Lore, 1);
        await game.ResolveAsync();

        bears.GetEffectivePower().Should().Be(4);
        card.Zone.Should().Be(ZoneType.Graveyard);
        card.Name.Should().Be("Chronicler of the Test", "only its front is up there (CR 712.8a)");
    }

    /// <summary>CR 305.7, 714.4. Blood Moon takes the chapters away, unread ones too: no counter, no sacrifice.</summary>
    [Fact]
    public async Task UrzasSagaUnderBloodMoonDoesNotAdvance_AndIsNotSacrificed()
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        game.Place(game.Alice, "Forest", ZoneType.Library);
        var saga = game.Place(game.Alice, (Permanent)DefinitionBuild.Build(PoolPrint("Urza's Saga"), game.Alice));
        saga.SagaState!.FinalChapter.Should().Be(3);
        saga.Counters.Add(CounterType.Lore, 3);
        await game.EnterAsync(game.Bob, "Blood Moon");

        await game.RunTurnAsync(game.Alice);

        saga.SagaState!.FinalChapter.Should().Be(0);
        Lore(saga).Should().Be(3);
        saga.Zone.Should().Be(ZoneType.Battlefield);
    }

    private static CardDefinition PoolPrint(string name) => EmbeddedCardRepository.Shared.GetByName(name)!.Print;

    private static int Lore(Permanent saga) => saga.Counters.Count(CounterType.Lore);

    private static CardDefinition Print(string text) => new CardEntity
    {
        Name = "Chronicle of the Test",
        ManaCost = "{1}{W}",
        TypeLine = "Enchantment — Saga",
        OracleText = text,
        Layout = "saga",
    }.Print;

    private static Creature Bears(TestGame game) => (Creature)game.Place(game.Alice, "Grizzly Bears");

    // The card cast from hand, or a token copy of the card; chapter I targets the bears.
    private static async Task<Permanent> Enter(TestGame game, bool copy, CardDefinition print, Creature? bears)
    {
        var card = (Permanent)DefinitionBuild.Build(print, game.Alice);
        if (bears is not null) game.Script(game.Alice).QueueTargets([bears]);
        if (copy)
        {
            game.Place(game.Alice, card, ZoneType.Exile);
            Permanent token;
            // The awaited route: Read ahead asks as the copy enters (CR 614.12).
            using (game.Game.EnterScope())
            {
                var asked = new ResolutionContext(game.Alice, null, game.Context(game.Alice), []);
                token = (await TokenFactory.CreateCopiesAsync(card, game.Alice, asked, 1, game.Services.Zones)).Single();
            }
            await game.ResolveAsync();
            return token;
        }

        game.Place(game.Alice, card, ZoneType.Hand);
        game.AddMana(game.Alice, "1W");
        (await game.CastAsync(game.Alice, card)).Should().BeTrue();
        await game.ResolveAsync();
        return card;
    }
}
