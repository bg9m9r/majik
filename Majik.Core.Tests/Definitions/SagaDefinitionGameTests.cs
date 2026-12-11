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
/// No pool Saga has every chapter in the grammar yet, so the card is a printed one made for the test:
/// its lines are shapes pool Sagas print, read by the same build path.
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
    public void AChapterTheGrammarCannotRead_RefusesTheCard_AndStillCountsTowardsTheFinalChapter()
    {
        using var game = new TestGame();
        var saga = (Permanent)DefinitionBuild.Build(Print(
            "I — Target creature you control gets +1/+1 until end of turn.\n"
            + "II — Venture into the dungeon."), game.Alice);
        game.Place(game.Alice, saga);

        CardImplementation.IsImplementedInFull(saga, out var reason).Should().BeFalse();
        reason.Should().Contain("Venture into the dungeon");
        saga.SagaState!.FinalChapter.Should().Be(2);
    }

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
