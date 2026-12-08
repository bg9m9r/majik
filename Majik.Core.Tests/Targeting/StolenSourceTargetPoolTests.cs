using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.TargetingPipeline;

/// <summary>
/// #4602 — "you" in a target requirement is the controller of the spell or
/// ability (CR 109.5), at the choice (CR 601.2c, 602.2b, 603.3d) and at the
/// recheck (CR 608.2b). These cards read it as the player their definition was
/// built for, so after a control change they offered that player's pool.
/// </summary>
public sealed class StolenSourceTargetPoolTests
{
    private static readonly string[] Cards = ["Charming Prince", "Shacklegeist", "Witch Enchanter"];

    [Fact]
    public void CharmingPrince_OffersWhatItsNewControllerOwns()
    {
        var (pool, alices, bobs) = StolenPool("Charming Prince", "Grizzly Bears");

        pool.Should().Contain(bobs, "\"another target creature you own\": you are its controller");
        pool.Should().NotContain(alices);
    }

    [Theory]
    [InlineData("Shacklegeist", "Grizzly Bears")]
    [InlineData("Witch Enchanter", "Mind Stone")]
    public void AnOpponentScopedRequirement_IsReadFromItsNewController(string card, string victim)
    {
        var (pool, alices, bobs) = StolenPool(card, victim);

        pool.Should().Contain(alices, "Alice is an opponent of the player who controls it now");
        pool.Should().NotContain(bobs);
    }

    private static (IReadOnlyList<object> Pool, ICard Alices, ICard Bobs) StolenPool(string name, string other)
    {
        Cards.Should().Contain(name);
        using var game = new TestGame();
        var source = (Permanent)game.Place(game.Alice, name);
        var alices = game.Place(game.Alice, other);
        var bobs = game.Place(game.Bob, other);
        source.ChangeController(game.Bob);

        var request = source.Abilities
            .SelectMany(a => a switch
            {
                ActivatedAbility activated => activated.TargetRequests,
                TriggeredAbility triggered => triggered.TargetRequests,
                _ => [],
            })
            .Single(r => r.MaxTargets > 0);

        return (request.CandidatesIn(game.Context(game.Bob), source), alices, bobs);
    }
}
