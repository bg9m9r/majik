using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData.MDFCs;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Game;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

/// <summary>
/// Integration tests proving daybound/nightbound permanents transform live
/// when the day/night designation flips during a real driven turn sequence
/// (CR 702.145c / 702.145f wired into <see cref="TurnDriver"/>).
/// </summary>
public class TurnDriverDayboundTransformTests
{
    private static Creature NewWerewolf(Player owner)
    {
        var c = new Creature("Day Wolf", "{1}{G}", 2, 2,
            subtypes: new[] { CardSubtype.Werewolf });
        c.SetOwner(owner);
        c.SetController(owner);
        c.MdfcState = new MdfcState("Day Wolf", "Night Wolf", BackFaceCharacteristics.Creature("Night Wolf", 3, 3));
        c.AddAbility(new KeywordAbility(DayboundNightbound.DayboundKeyword, c, owner));
        c.AddAbility(new KeywordAbility(DayboundNightbound.NightboundKeyword, c, owner));
        return c;
    }

    private sealed class Harness
    {
        public TestGame Game { get; }
        public TurnDriver Driver { get; }
        public Player Alice => Game.Alice;
        public Player Bob => Game.Bob;

        public Harness()
        {
            Game = new TestGame();

            foreach (var p in Game.Players)
            {
                for (var i = 0; i < 10; i++)
                {
                    Game.Place(p, "Mountain", ZoneType.Library);
                }
            }

            Driver = new TurnDriver(
                Game.Players,
                new Dictionary<Player, IPlayerAgent>
                {
                    [Alice] = new DeterministicBotAgent(),
                    [Bob] = new DeterministicBotAgent(),
                },
                Game.Services.Stack, Game.Services.Zones, Game.Services.Triggers, Game.Services.Resolver,
                Game.Services.StateBasedActions, Game.Services.Priority, Game.Services.Combat,
                continuousEffects: Game.Services.Effects,
                landDropTracker: Game.Services.LandDrops,
                eventBus: Game.Services.EventBus);
            Driver.UseGame(Game.Game);
        }
    }

    [Fact]
    public async Task BecomesNight_FrontFaceWerewolfTransformsToBack()
    {
        var h = new Harness();
        var wolf = NewWerewolf(h.Alice);
        h.Game.Place(h.Alice, wolf);

        h.Driver.DayNight.BecomeDay();
        wolf.MdfcState!.IsBackFace.Should().BeFalse();

        // Turn 1 (Alice) casts nothing → records 0 spells.
        await h.Driver.RunTurnAsync(h.Alice, turnNumber: 1);

        // Turn 2 (Bob) untap check: day + Alice cast 0 → night → wolf flips.
        await h.Driver.RunTurnAsync(h.Bob, turnNumber: 2);

        h.Driver.DayNight.IsNight.Should().BeTrue();
        wolf.MdfcState!.IsBackFace.Should().BeTrue("front-face daybound werewolf transforms when it becomes night");
    }
}
