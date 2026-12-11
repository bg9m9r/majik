using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Tests.Families;
using Majik.Core.CardText;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;
using Majik.Core.Primitives;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests.NodePilot;

/// <summary>
/// L11 criterion 5 (line-shape proof design, section 11): the whole-line pilot families <c>tap-for-mana</c> and
/// <c>combat-keyword</c> taken through the six scenarios, to compare their cost with the node slice's. Baseline is each
/// family's per-card theory. <c>ControlChange</c>, <c>ThreeSeats</c> and <c>Copy</c> are generated (4.6): the same game of
/// every card, seated by <see cref="Table"/> as the node pilot seats its own. <c>LastKnownInformation</c> and
/// <c>Replacement</c> need knowledge of the line and are the cells below. The families stay
/// <see cref="ProofForm.PerCardGames"/>: counting them as family-proved is step L16.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class WholeLineScenarioGames(ITestOutputHelper output)
{
    private const string Mana = "line.tap-for-mana";
    private const string Combat = "line.combat-keyword";

    [Fact]
    [ProvesFamily(Mana, Scenario.ControlChange)]
    public Task TapForMana_EveryCard_ControlledByAPlayerWhoDoesNotOwnIt() =>
        Sweep(TapForManaLinesInAGameTests.Family, Variant.ControlChange, TapForManaLinesInAGameTests.Plays);

    [Fact]
    [ProvesFamily(Mana, Scenario.ThreeSeats)]
    public Task TapForMana_EveryCard_AtThreeSeats() =>
        Sweep(TapForManaLinesInAGameTests.Family, Variant.ThreeSeats, TapForManaLinesInAGameTests.Plays);

    [Fact]
    [ProvesFamily(Mana, Scenario.Copy)]
    public Task TapForMana_EveryCard_AsATokenCopy() =>
        Sweep(TapForManaLinesInAGameTests.Family, Variant.Copy, TapForManaLinesInAGameTests.Plays);

    [Fact]
    [ExpectsContainedFault]
    [ProvesFamily(Combat, Scenario.ControlChange)]
    public Task CombatKeyword_EveryCard_ControlledByAPlayerWhoDoesNotOwnIt() =>
        Sweep(CombatKeywordLinesInAGameTests.Family, Variant.ControlChange, CombatKeywordLinesInAGameTests.PlaysCard);

    [Fact]
    [ExpectsContainedFault]
    [ProvesFamily(Combat, Scenario.ThreeSeats)]
    public Task CombatKeyword_EveryCard_AtThreeSeats() =>
        Sweep(CombatKeywordLinesInAGameTests.Family, Variant.ThreeSeats, CombatKeywordLinesInAGameTests.PlaysCard);

    [Fact]
    [ExpectsContainedFault]
    [ProvesFamily(Combat, Scenario.Copy)]
    public Task CombatKeyword_EveryCard_AsATokenCopy() =>
        Sweep(CombatKeywordLinesInAGameTests.Family, Variant.Copy, CombatKeywordLinesInAGameTests.PlaysCard);

    /// <summary>CR 614.1a: Damping Sphere replaces what a land tapped for two or more mana produces.</summary>
    [Fact]
    [ProvesFamily(Mana, Scenario.Replacement)]
    public async Task TapForMana_TheManaAReplacementEffectChanges_IsWhatIsAdded()
    {
        using var game = new TestGame();
        await ScenarioKit.PutReplacement(game, game.Bob, "Damping Sphere");
        var land = (Core.Cards.Permanent)game.Place(game.Alice, "Azorius Chancery");
        var ability = land.Abilities.OfType<ManaAbility>().Single();

        (await game.ActAsync(game.Alice, new Core.Players.Agents.PriorityAction.ActivateManaAbility(land, ability))).Should().BeTrue();

        game.Alice.ManaPool.Counts.Should().Be(ManaCounts.Of(Core.ValueObjects.ManaCost.Parse("C")),
            "the land produces {C} instead of {W}{U} (CR 614.1a)");
        land.IsTapped.Should().BeTrue();
    }

    /// <summary>CR 614.1a, 702.15b: the life lifelink causes its controller to gain is an event a replacement effect changes.</summary>
    [Fact]
    [ProvesFamily(Combat, Scenario.Replacement)]
    public async Task CombatKeyword_TheLifeLifelinkGains_IsReplaced()
    {
        using var game = CombatKeywordLinesInAGameTests.NewGame();
        var nighthawk = CombatKeywordLinesInAGameTests.Subject(game, "Vampire Nighthawk");
        await ScenarioKit.PutReplacement(game, game.Alice, ScenarioKit.LifeGainReplacement);

        var fought = await CombatKeywordLinesInAGameTests.Fight(game, game.Alice, [nighthawk]);

        fought.DealtBy(nighthawk, game.Bob).Should().Be(2);
        game.Alice.LifeTotal.Should().Be(24, "Boon Reflection doubles the 2 life lifelink gains (CR 614.1a, 702.15b)");
    }

    /// <summary>CR 113.7a, 702.2e, 702.15c: a source that has left deals its damage with the deathtouch and lifelink it last
    /// had. Flying, reach and the other keywords of the family are read only while the creature attacks or blocks.</summary>
    [Fact]
    [ProvesFamily(Combat, Scenario.LastKnownInformation)]
    public async Task CombatKeyword_ASourceThatLeft_StillHasDeathtouchAndLifelink()
    {
        using var game = CombatKeywordLinesInAGameTests.NewGame();
        var nighthawk = CombatKeywordLinesInAGameTests.Subject(game, "Vampire Nighthawk");
        var giant = CombatKeywordLinesInAGameTests.Other(game, game.Bob, "Hill Giant");
        var ping = new ActivatedAbility(nighthawk, game.Alice,
            effects: [Fx.Inline("This creature deals 1 damage to Hill Giant", () => Fx.DealDamageAny(giant, 1, nighthawk))]);
        nighthawk.AddAbility(ping);
        (await game.ActivateAsync(game.Alice, ping)).Should().BeTrue();

        ScenarioKit.Leave(game, nighthawk);
        await game.ResolveAsync();

        nighthawk.Zone.Should().Be(ZoneType.Graveyard);
        giant.Zone.Should().Be(ZoneType.Graveyard, "it had deathtouch as it last existed on the battlefield (CR 702.2e)");
        game.Alice.LifeTotal.Should().Be(21, "it had lifelink as it last existed on the battlefield (CR 702.15c)");
    }

    private async Task Sweep(WholeLineFamily family, Variant variant, Func<string, Variant, Task> play)
    {
        var cards = family.PlayedCards();
        var games = Table.CountGames();
        var failed = new List<string>();
        foreach (var card in cards)
        {
            try { await play(card, variant); }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                var message = e.Message.ReplaceLineEndings(" ");
                failed.Add($"{card}: {(message.Length > 260 ? message[..260] : message)}");
            }
        }
        output.WriteLine($"{family.Name} {variant}: {cards.Count} cards, {games.Value} games, pass={cards.Count - failed.Count}, " +
            $"fail={failed.Count}");
        foreach (var failure in failed) output.WriteLine(failure);
        failed.Should().BeEmpty();
    }
}
