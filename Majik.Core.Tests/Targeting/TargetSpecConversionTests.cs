using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Players.Agents;
using Majik.Core.Targeting;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.TargetingPipeline;

/// <summary>
/// #4602 — places where a card's own candidate pool and the reading of its
/// phrase differ, and the readers of a request that holds no pool of its own.
/// </summary>
public sealed class TargetSpecConversionTests
{
    /// <summary>CR 202.3e — a spell's mana value includes the X announced for
    /// it. Spell Queller's own pool read the printed cost without it.</summary>
    [Theory]
    [InlineData(3, true)]   // {X}{R} with X = 3: mana value 4
    [InlineData(6, false)]  // X = 6: mana value 7
    public void SpellQueller_CountsTheAnnouncedX(int x, bool offered)
    {
        using var game = new TestGame();
        var fireball = new Sorcery("Fireball", "{X}{R}");
        game.Place(game.Bob, fireball, Majik.Core.Zones.ZoneType.Stack);
        var spell = new Majik.Core.Spells.Spell(fireball, game.Bob) { ChosenX = x };
        game.Services.Stack.Push(spell);
        var queller = SpellQuellerFactory.Create(game.Alice);
        var request = queller.Abilities.OfType<TriggeredAbility>()
            .Single(a => a.TargetRequests.Count > 0).TargetRequests[0];

        request.CandidatesIn(game.Context(game.Alice), queller).Contains(spell).Should().Be(offered);
    }

    /// <summary>CR 603.12 — the bot's "you may … when you do" answer reads what
    /// the trigger can target, also for a request built from a spec.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReflexiveTrade_ReadsTheCandidatesOfASpec(bool opponentHasACreature)
    {
        using var game = new TestGame();
        if (opponentHasACreature) game.Place(game.Bob, new Creature("Grizzly Bears", "1G", 2, 2));
        var request = TargetRequest.For(TargetSpec.Creature(), BotIntent.Removal, bringsItsPool: true);
        var trade = new ReflexiveTrade(game.Alice, Array.Empty<Permanent>(), new[] { request });

        SacrificeTradePolicy.AcceptsTrade(game.Context(game.Alice), trade).Should().Be(opponentHasACreature);
    }

    /// <summary>CR 205.1b / 701.12 — an animated noncreature token is a "target
    /// creature token": Hivespine Wolverine fights the one chosen.</summary>
    [Fact]
    public void HivespineWolverine_FightsTheAnimatedTokenItTargeted()
    {
        using var game = new TestGame();
        var wolverine = game.Place(game.Alice,
            HivespineWolverineFactory.Create(game.Alice, mode: HivespineWolverineFactory.ModeFight));
        var other = new Creature("Beast", "", 4, 4);
        other.MarkAsToken();
        game.Place(game.Bob, other);
        var animated = new Land("Land Token");
        animated.MarkAsToken();
        game.Place(game.Bob, animated);
        TypeEffects.RegisterLandAnimation(game.Services.Effects, animated, CardSubtype.Elemental, 3, 6, grantsHaste: false);

        var etb = wolverine.Abilities.OfType<TriggeredAbility>().Single();
        etb.TargetRequests[HivespineWolverineFactory.ModeFight]
            .CandidatesIn(game.Context(game.Alice), wolverine).Should().Contain(animated);
        etb.SetChosenTargets(new IReadOnlyList<object>[]
        {
            Array.Empty<object>(), new object[] { animated }, Array.Empty<object>(),
        });
        foreach (var effect in etb.Effects) effect.Execute();

        animated.MarkedDamage.Should().Be(5);
        wolverine.Damage.Should().Be(3);
        other.Damage.Should().Be(0);
    }
}
