using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Players;
using Xunit;
using Majik.TestSupport;
using Creature = Majik.Core.Cards.Creature;

namespace Majik.Core.Tests.Abilities;

/// <summary>
/// CR 602.2b — the activation owns X and passes it to its resolving effects.
/// </summary>
public class ActivatedAbilityChosenXTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;

    private ActivatedAbility Build()
    {
        var src = new Creature("Pinger", "{2}", 1, 1) { Owner = _alice, Controller = _alice };
        return new ActivatedAbility(src, _alice);
    }

    [Fact]
    public void ChosenX_DefaultsToNull()
    {
        new StackActivation(Build().Source, _alice).ChosenX.Should().BeNull();
    }

    [Fact]
    public void AStackActivationCannotBecomeAPrintedAbility()
    {
        var gardens = _game.Place(_alice, "The Mycosynth Gardens");
        var printed = gardens.Abilities.OfType<ActivatedAbility>().Single(a => a is not IManaAbility);
        var stackObject = printed.WithAnnouncedX(2);
        var attach = () => gardens.AddAbility(stackObject);
        attach.Should().Throw<ArgumentException>();
        gardens.Abilities.Should().NotContain(stackObject);
        var attachToFace = () => gardens.AddBackFaceAbility(stackObject);
        attachToFace.Should().Throw<ArgumentException>();
        gardens.HasAbilitiesOnFace(1).Should().BeFalse();
    }

    [Fact]
    public void DifferentActivationsKeepTheirOwnChoice()
    {
        var printed = Build();
        var first = printed.WithAnnouncedX(3);
        var second = printed.WithAnnouncedX(5);

        ((StackActivation)first).ChosenX.Should().Be(3);
        ((StackActivation)second).ChosenX.Should().Be(5);
    }

    [Fact]
    public async System.Threading.Tasks.Task ResolveAsync_ThreadsChosenX_OntoResolutionContext()
    {
        var src = new Creature("Pinger", "{2}", 1, 1) { Owner = _alice, Controller = _alice };
        int? seenX = null;
        var effect = new Effect("read X", rc =>
        {
            seenX = rc.ChosenX;
            return System.Threading.Tasks.ValueTask.CompletedTask;
        });
        var ability = new StackActivation(
            source: src, controller: _alice, effects: new[] { effect }) { ChosenX = 4 };

        await ability.ResolveAsync(agent: null, game: null);

        seenX.Should().Be(4, "ResolveAsync threads ChosenX onto the ResolutionContext");
    }
}
