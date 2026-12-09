using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #5254 — in a real game no Class can skip a level (CR 716.4) or gain one outside
/// the controller's sorcery timing (CR 716.3). One test per Class card: each is its
/// own family of printed abilities, all built through the shared level-up gate.
/// </summary>
public sealed class ClassLevelUpInAGameTests
{
    public static TheoryData<string> Classes => new()
    {
        "Innkeeper's Talent", "Artist's Talent", "Bandit's Talent", "Caretaker's Talent", "Stormchaser's Talent",
    };

    [Theory]
    [MemberData(nameof(Classes))]
    public async Task ALevelCannotBeSkipped_NorGainedOutsideASorcery(string name)
    {
        using var game = new TestGame(alice: new(Deck: Enumerable.Repeat("Wastes", 8).ToArray()), bob: new(Deck: Enumerable.Repeat("Wastes", 8).ToArray()));
        var talent = (Permanent)game.Place(game.Alice, name);
        var levelUps = talent.Abilities.OfType<ActivatedAbility>().Where(a => a.IsSorcerySpeed).ToArray();
        levelUps.Should().HaveCount(2);

        game.AddMana(game.Alice, "9WUBRG");
        (await game.ActivateAsync(game.Alice, levelUps[1])).Should().BeFalse("level 3 is not offered at level 1 (CR 716.4)");
        talent.ClassState!.CurrentLevel.Should().Be(1);
        game.Alice.ManaPool.Total.Should().Be(14, "nothing was paid");

        game.SetTurn(game.Bob);
        (await game.ActivateAsync(game.Alice, levelUps[0])).Should().BeFalse("level 2 only as a sorcery (CR 716.3)");
        talent.ClassState.CurrentLevel.Should().Be(1);
        game.SetTurn(game.Alice);
        game.Alice.EmptyManaPool();
        game.AddMana(game.Alice, "9WUBRG");

        (await game.ActivateAsync(game.Alice, levelUps[0])).Should().BeTrue("level 2 from level 1");
        await game.ResolveAsync();
        talent.ClassState.CurrentLevel.Should().Be(2);
        game.Alice.EmptyManaPool();
        game.AddMana(game.Alice, "9WUBRG");

        (await game.ActivateAsync(game.Alice, levelUps[0])).Should().BeFalse("level 2 is not gained twice");
        (await game.ActivateAsync(game.Alice, levelUps[1])).Should().BeTrue("level 3 from level 2");
        await game.ResolveAsync();
        talent.ClassState.CurrentLevel.Should().Be(3);
    }
}
