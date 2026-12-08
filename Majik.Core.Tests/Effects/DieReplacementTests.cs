using FluentAssertions;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.Services;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;
using Creature = Majik.Core.Cards.Creature;

public class DieReplacementTests
{
    private readonly TestGame _game = new();

    [Fact]
    public void IfCreatureWouldDie_ExileInstead_LandsInExileNotGraveyard()
    {
        var rep = _game.Services.Replacements;
        var sba = _game.Services.StateBasedActions;

        var alice = _game.Alice;
        var bear = _game.Place(alice, new Creature("Bear", "1G", 2, 2));
        bear.TakeDamage(5);

        // Register: "if Bear would be put into a graveyard from the battlefield, exile it instead"
        rep.Register<ZoneMoveIntent>(new LambdaReplacement<ZoneMoveIntent>(
            (i, _) => ReferenceEquals(i.Card, bear)
                      && i.FromZone == ZoneType.Battlefield
                      && i.ToZone == ZoneType.Graveyard,
            (i, _) => i with { ToZone = ZoneType.Exile }));

        sba.CheckStateBasedActions(new[] { alice }, new[] { (Majik.Core.Cards.ICard)bear });

        bear.Zone.Should().Be(ZoneType.Exile);
        alice.Zones.Exile.GetCards().Should().Contain(bear);
        alice.Zones.Graveyard.GetCards().Should().NotContain(bear);
    }
}
