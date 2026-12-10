using FluentAssertions;
using Majik.Core.CardData.Battles;
using Majik.Core.CardData.Sagas;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.Services;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

public class BattleSagaSBATests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private StateBasedActions _sba => _game.Services.StateBasedActions;

    [Fact]
    public void Battle_AtZeroDefense_SBAMovesToGraveyard()
    {
        var b = _game.Place(_alice, new Enchantment("Siege", "3R"));
        b.BattleState = new BattleState(b, initialDefense: 0);

        _sba.CheckStateBasedActions(new[] { _alice }, new ICard[] { b });

        b.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public void Battle_PositiveDefense_Stays()
    {
        var b = _game.Place(_alice, new Enchantment("Siege", "3R"));
        b.BattleState = new BattleState(b, initialDefense: 3);

        _sba.CheckStateBasedActions(new[] { _alice }, new ICard[] { b });

        b.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    public void Saga_FinalChapterReached_SBASacrifices()
    {
        var s = _game.Place(_alice, new Enchantment("History of Benalia", "1WW"));
        s.SagaState = new SagaState(s, finalChapter: 3);
        s.SagaState.AdvanceAndChapter();
        s.SagaState.AdvanceAndChapter();
        s.SagaState.AdvanceAndChapter();

        _sba.CheckStateBasedActions(new[] { _alice }, new ICard[] { s });

        s.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public void Saga_MidStory_Stays()
    {
        var s = _game.Place(_alice, new Enchantment("Saga", "1B"));
        s.SagaState = new SagaState(s, finalChapter: 3);
        s.SagaState.AdvanceAndChapter();

        _sba.CheckStateBasedActions(new[] { _alice }, new ICard[] { s });

        s.Zone.Should().Be(ZoneType.Battlefield);
    }
}
