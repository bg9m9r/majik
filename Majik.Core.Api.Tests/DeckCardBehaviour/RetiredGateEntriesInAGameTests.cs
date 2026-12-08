using FluentAssertions;
using Majik.Bot;
using Majik.Core.Abilities;
using Majik.Core.Counters;
using Majik.Core.Spells;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #5060: the causes of the no-change entries removed from the full-game gate's
/// allow-list, each played out in a real game.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class RetiredGateEntriesInAGameTests
{
    /// <summary>#3682, the gate's game: Psychic Frog's cost exiles the card
    /// Agatha's Soul Cauldron targets, so the Cauldron's ability does not
    /// resolve (CR 608.2b): no "when you do", no counter.</summary>
    [Fact]
    public async Task Cauldron_WhoseTargetIsExiledInResponse_DoesNotResolve()
    {
        var game = new TestGame();
        var cauldron = game.Place(game.Alice, "Agatha's Soul Cauldron");
        var frog = game.Place(game.Alice, "Psychic Frog");
        var bears = game.Place(game.Alice, "Grizzly Bears", ZoneType.Graveyard);
        game.Place(game.Alice, "Lightning Bolt", ZoneType.Graveyard);
        game.Place(game.Alice, "Opt", ZoneType.Graveyard);
        var exile = cauldron.Abilities.OfType<ActivatedAbility>().Single(a => a.TargetRequests.Count > 0);
        var fly = frog.Abilities.OfType<ActivatedAbility>()
            .Single(a => a.Effects.Any(e => (e.Description ?? "").Contains("flying", StringComparison.OrdinalIgnoreCase)));

        (await game.ActivateAsync(game.Alice, exile, bears)).Should().BeTrue();
        (await game.ActivateAsync(game.Alice, fly)).Should().BeTrue("the cost is paid in response");
        bears.Zone.Should().Be(ZoneType.Exile);
        await game.ResolveAsync();

        game.Services.Stack.Count.Should().Be(0);
        ((Majik.Core.Cards.Permanent)frog).Counters.Count(CounterType.PlusOnePlusOne).Should().Be(0, "no counter from an ability that did not resolve");
    }

    /// <summary>The gate's Force of Negation entry: "counter target
    /// noncreature spell" cannot be aimed at a creature spell (CR 115.1,
    /// 601.2c), and counters a noncreature one.</summary>
    [Fact]
    public async Task ForceOfNegation_TargetsOnlyANoncreatureSpell()
    {
        var game = new TestGame();
        var bears = game.Place(game.Alice, "Grizzly Bears", ZoneType.Hand);
        var bolt = game.Place(game.Alice, "Lightning Bolt", ZoneType.Hand);
        var force = game.Place(game.Bob, "Force of Negation", ZoneType.Hand);
        game.AddMana(game.Alice, "1G");
        (await game.CastAsync(game.Alice, bears)).Should().BeTrue();

        game.AddMana(game.Bob, "1UU");
        (await game.CastAsync(game.Bob, force)).Should().BeFalse("only a creature spell is on the stack");
        force.Zone.Should().Be(ZoneType.Hand);

        game.AddMana(game.Alice, "R");
        (await game.CastAsync(game.Alice, bolt, game.Bob)).Should().BeTrue();
        var boltSpell = game.Services.Stack.GetAll().OfType<ISpell>().Single(s => ReferenceEquals(s.Card, bolt));
        game.AddMana(game.Bob, "1UU");
        (await game.CastAsync(game.Bob, force, boltSpell)).Should().BeTrue();
        await game.ResolveAsync();

        bolt.Zone.Should().Be(ZoneType.Exile);
        bears.Zone.Should().Be(ZoneType.Battlefield);
        game.Bob.LifeTotal.Should().Be(20);
    }

    /// <summary>The gate's Nahiri entry (#4520): the bot's Solitude took its
    /// own creature, which Nahiri was targeting. "Up to one other target
    /// creature" is now left empty when only its own is there, and still takes
    /// an opposing one.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BotsSolitude_ExilesAnOpposingCreature_NeverItsOwn(bool opponentHasACreature)
    {
        var game = new TestGame();
        game.SetAgent(game.Bob, BotSeat.Create(game.Bob, "Default", 1));
        var own = game.Place(game.Bob, "Grizzly Bears");
        var theirs = opponentHasACreature ? game.Place(game.Alice, "Hill Giant") : null;

        game.Enter(game.Bob, "Solitude");
        await game.ResolveAsync();

        own.Zone.Should().Be(ZoneType.Battlefield);
        theirs?.Zone.Should().Be(ZoneType.Exile);
    }
}
