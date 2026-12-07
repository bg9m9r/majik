using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;
using Creature = Majik.Core.Cards.Creature;

public class LordCostReductionTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    // ---------- Lord ----------

    [Fact]
    public void Lord_BoostsOtherCreaturesOfMatchingSubtype()
    {
        var svc = _game.Services.Effects;
        var lord = _game.Place(_alice, new Creature("Lord of Atlantis", "UU", 2, 2,
            subtypes: new[] { CardSubtype.Human }));
        var minion = _game.Place(_alice, new Creature("Human Soldier", "1W", 2, 2,
            subtypes: new[] { CardSubtype.Human }));
        svc.Register(new LordStaticEffect(lord, CardSubtype.Human));

        minion.Power.Should().Be(3);
        minion.Toughness.Should().Be(3);
        lord.Power.Should().Be(2); // lord excluded by default
    }

    [Fact]
    public void Lord_ExcludesOpponentCreatures()
    {
        var svc = _game.Services.Effects;
        var lord = _game.Place(_alice, new Creature("Lord of Atlantis", "UU", 2, 2,
            subtypes: new[] { CardSubtype.Human }));
        var enemyHuman = _game.Place(_bob, new Creature("Enemy", "1W", 2, 2,
            subtypes: new[] { CardSubtype.Human }));
        svc.Register(new LordStaticEffect(lord, CardSubtype.Human));

        enemyHuman.Power.Should().Be(2);
    }

    [Fact]
    public void Lord_LeavesBattlefield_NoLongerBoosts()
    {
        var svc = _game.Services.Effects;
        var lord = _game.Place(_alice, new Creature("Lord", "UU", 2, 2,
            subtypes: new[] { CardSubtype.Human }));
        var minion = _game.Place(_alice, new Creature("Soldier", "1W", 2, 2,
            subtypes: new[] { CardSubtype.Human }));
        svc.Register(new LordStaticEffect(lord, CardSubtype.Human));
        minion.Power.Should().Be(3);

        _game.Services.Zones.MoveCard(lord, ZoneType.Battlefield, ZoneType.Graveyard);
        minion.Power.Should().Be(2);
    }

    [Fact]
    public void Lord_GrantsKeyword_WhileActive()
    {
        var svc = _game.Services.Effects;
        var lord = _game.Place(_alice, new Creature("Lord", "UU", 2, 2,
            subtypes: new[] { CardSubtype.Human }));
        var minion = _game.Place(_alice, new Creature("Soldier", "1W", 2, 2,
            subtypes: new[] { CardSubtype.Human }));
        svc.Register(new LordStaticEffect(lord, CardSubtype.Human,
            grantedKeywords: new[] { "Flying" }));

        Majik.Core.Combat.CombatAbilities.HasFlying(minion).Should().BeTrue();
    }
}
