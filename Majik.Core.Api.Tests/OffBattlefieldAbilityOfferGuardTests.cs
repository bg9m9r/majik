using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Game;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4863 — the guard of the class: every activated ability a card of the pool
/// is built with that works from a zone other than the battlefield (CR 113.6,
/// 602.2) is offered to its owner from that zone in a real game, whatever built
/// it (a printed keyword, ninjutsu, channel, bloodrush, a card's own "return
/// this card from your graveyard"). The turn is played with mana for any cost,
/// targets on both sides and an unblocked attacker; the offer is read in the
/// main phase, once blockers are declared, and in the second main phase. A
/// new ability that declares a zone and is not offered fails here, with no
/// list to add it to.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class OffBattlefieldAbilityOfferGuardTests(ITestOutputHelper output)
{
    private sealed record Declared(ICard Card, ActivatedAbility Ability, bool InItsZone);

    private static IEnumerable<ActivatedAbility> OffBattlefield(ICard card) =>
        card.Abilities.OfType<ActivatedAbility>().Where(a => a is not IManaAbility && ActivationZone.IsOffBattlefield(a));

    /// <summary>The cards of the pool a game builds with such an ability.</summary>
    private static IReadOnlyList<string> CardsThatDeclareAZone()
    {
        using var scratch = new TestGame();
        var names = new List<string>();
        foreach (var row in EmbeddedCardRepository.Shared.Search(q: null, implementedOnly: false, limit: int.MaxValue))
        {
            // A card another rule refuses is offered nothing (#4156), and a
            // row with no rules text declares nothing.
            if (string.IsNullOrEmpty(row.OracleText) || !CardImplementation.IsImplementedInFull(row.Name, out _)) continue;
            // #4697 — a row with negative printed power cannot be built at all.
            if (row.Power?.StartsWith('-') == true) continue;
            // A flashback cost with a part the engine cannot pay is reported as
            // a fault when its card is built; flashback is a cast, not an ability.
            if (row.OracleText.Contains("Flashback—", StringComparison.Ordinal)) continue;
            var card = scratch.Game.CreateCard(scratch.Alice, row.Name);
            if (OffBattlefield(card).Any()) names.Add(row.Name);
        }
        names.Sort(StringComparer.Ordinal);
        return names;
    }

    [Fact]
    public async Task EveryAbilityThatDeclaresAZone_IsOfferedFromThatZoneInAGame()
    {
        var names = CardsThatDeclareAZone();
        using var game = new TestGame(
            alice: new(Deck: ["Island", "Island", "Island"]),
            bob: new(Deck: ["Island", "Island"]));
        var (alice, bob) = (game.Alice, game.Bob);
        foreach (var land in new[] { "Plains", "Island", "Swamp", "Mountain", "Forest", "Wastes" })
            for (var i = 0; i < 12; i++) game.Place(alice, land);
        var attacker = (Permanent)game.Place(alice, "Memnite");
        game.Place(alice, "Grizzly Bears");
        // Another creature card in the graveyard, to be exiled for a cost.
        game.Place(alice, "Grizzly Bears", ZoneType.Graveyard);
        // Something of the opponent's to target: an artifact that is also a nonbasic land.
        game.Place(bob, "Darksteel Citadel");

        var declared = new List<Declared>();
        foreach (var name in names)
        {
            foreach (var zone in new[] { ZoneType.Hand, ZoneType.Graveyard })
            {
                var card = game.Place(alice, name, zone);
                declared.AddRange(OffBattlefield(card).Select(a => new Declared(card, a, ActivationZone.WorksFrom(a, zone))));
            }
        }

        // The cards are put in the hand and the graveyard: an ability that
        // works only from somewhere else would pass here without being offered.
        declared.Where(d => !ActivationZone.WorksFrom(d.Ability, ZoneType.Hand) && !ActivationZone.WorksFrom(d.Ability, ZoneType.Graveyard))
            .Select(d => $"{d.Card.Name}: {ActivationZone.Of(d.Ability)}")
            .Should().BeEmpty("a new activation zone needs the offer to look there, and this guard to place cards there");

        var main = new HashSet<(Guid, Guid)>();
        var blocks = new HashSet<(Guid, Guid)>();
        var read = new List<StepStateType>();
        var script = game.Script(alice);
        script.QueueAttackers(new CombatPlan([new AttackerDeclaration(attacker, bob)]));
        Func<GameContext, PriorityAction> Read(StepStateType step, HashSet<(Guid, Guid)> into) => ctx =>
        {
            read.Add(step);
            into.UnionWith(PriorityLegalActions.Build(ctx).ActivatableAbilities.Select(a => (a.PermanentInstanceId, a.AbilityId)));
            return PriorityAction.Pass;
        };
        script.QueuePriorityAt(StepStateType.PreCombatMain, Read(StepStateType.PreCombatMain, main));
        script.QueuePriorityAt(StepStateType.DeclareBlockers, Read(StepStateType.DeclareBlockers, blocks));
        script.QueuePriorityAt(StepStateType.PostCombatMain, Read(StepStateType.PostCombatMain, main));

        await game.RunTurnAsync(alice);

        read.Should().Equal(StepStateType.PreCombatMain, StepStateType.DeclareBlockers, StepStateType.PostCombatMain);
        var failures = new List<string>();
        foreach (var (card, ability, inItsZone) in declared)
        {
            var key = (card.InstanceId, ability.Id);
            var offered = main.Contains(key) || blocks.Contains(key);
            // An unproved Aura is refused as a card, its abilities in hand too (#4895).
            var shouldBe = inItsZone && CardImplementation.IsPlayable(card, out _);
            var what = $"{card.Name}: {ability.Label ?? ability.KeywordName ?? "its ability"} that works from the {ActivationZone.Of(ability)}"
                + (inItsZone ? "" : ", in another zone");
            if (offered != shouldBe) failures.Add($"{what}: offered is {offered}, expected {shouldBe}");
            if (ability.IsSorcerySpeed && blocks.Contains(key)) failures.Add($"{what}: a sorcery-speed ability is offered in combat (CR 602.5d)");
        }

        var offeredCount = declared.Count(d => main.Contains((d.Card.InstanceId, d.Ability.Id)) || blocks.Contains((d.Card.InstanceId, d.Ability.Id)));
        output.WriteLine($"{names.Count} cards declare a zone; {offeredCount} abilities offered from it");
        foreach (var failure in failures.Take(60)) output.WriteLine(failure);
        failures.Should().BeEmpty("an ability that declares an activation zone is offered from that zone");
        offeredCount.Should().BeGreaterThan(350);
    }
}
