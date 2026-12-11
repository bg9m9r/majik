using Majik.TestSupport;
using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.CardData.Sagas;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.Zones;
using Xunit;

public class SagaProgressionTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;

    private Enchantment MakeSaga()
    {
        var saga = new Enchantment("History of Benalia", "2W",
            supertypes: new[] { CardSupertype.Legendary },
            subtypes: new[] { CardSubtype.Saga })
        { Owner = _alice, Controller = _alice, Zone = ZoneType.Battlefield };
        _game.Place(_alice, saga);
        return saga;
    }

    [Fact]
    public void AdvanceAndChapter_FiresChapterCallback()
    {
        var saga = MakeSaga();
        var firedChapters = new List<int>();
        var state = saga.AddSagaChapters(3,
            record: firedChapters.Add);
        saga.SagaState = state;

        state.PutLoreAndResolve();
        firedChapters.Should().Equal(1);
        state.PutLoreAndResolve();
        firedChapters.Should().Equal(1, 2);
    }

    [Fact]
    public void ShouldBeSacrificed_FalseWhileChapterTriggerOnStack()
    {
        var saga = MakeSaga();
        var state = saga.AddSagaChapters(3);
        saga.SagaState = state;

        // Advance to final chapter
        state.PutLoreAndResolve(); // ch 1
        state.PutLoreAndResolve(); // ch 2
        Majik.Core.Services.CountersService.Add(saga, Majik.Core.Counters.CounterType.Lore);
        state.ShouldBeSacrificed().Should().BeFalse("the final chapter is pending");

        _game.Services.Triggers.PutPendingTriggersOnStack(_alice);
        state.ShouldBeSacrificed().Should().BeFalse("the final chapter is on the stack");

        _game.Services.Resolver.ResolveTop(_game.Services.Stack);
        state.ShouldBeSacrificed().Should().BeTrue();
    }

    [Fact]
    public void StateBasedActions_SacrificesCompletedSaga()
    {
        var saga = MakeSaga();
        var state = saga.AddSagaChapters(2);
        saga.SagaState = state;
        state.PutLoreAndResolve();
        state.PutLoreAndResolve();

        var sba = _game.Services.StateBasedActions;
        sba.CheckStateBasedActions(new[] { _alice },
            _alice.Zones.Battlefield.GetCards().ToList());

        saga.Zone.Should().Be(ZoneType.Graveyard);
    }
}
