using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Game;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.Tokens;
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
/// targets on both sides, permanents for the costs and conditions the printed
/// lines name, and an unblocked attacker; the offer is read in the upkeep, in
/// the main phase (with the stack empty and with a spell on it), once blockers
/// are declared, and in the second main phase. A second turn is played with
/// an empty hand, for the abilities that ask for one. A new ability that
/// declares a zone and is offered in neither fails here, with no list to add
/// it to.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class OffBattlefieldAbilityOfferGuardTests(ITestOutputHelper output)
{
    /// <summary>One ability of one card put in one zone, and when it was offered.</summary>
    private sealed record Seen(
        bool InItsZone, bool Playable, bool SorcerySpeed, string What, ZoneType WorksFrom, bool Offered, bool OfferedOutsideMain);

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

    /// <summary>
    /// Alice's turn with every card in its graveyard and, when
    /// <paramref name="handToo"/>, in her hand; each ability by card, zone put
    /// in and place on the card.
    /// </summary>
    private static async Task<Dictionary<(string, ZoneType, int), Seen>> PlayTurnAsync(IReadOnlyList<string> names, bool handToo)
    {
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
        // For "sacrifice eight Spirits", "tap three untapped Vampires" and the
        // like: changelings are every creature type, and these are artifacts.
        for (var i = 0; i < 8; i++) game.Place(alice, "Three Tree Mascot");
        for (var i = 0; i < 2; i++) game.Place(alice, "Glorious Anthem");
        game.Place(alice, "Isamaru, Hound of Konda");
        // With it, two white creatures to tap (Sky Hussar's forecast).
        game.Place(alice, "Savannah Lions");
        game.Place(alice, "Vivien Reid");
        using (game.Game.EnterScope())
        {
            TokenFactory.CreatePredefined(PredefinedToken.Food, alice, 3, zones: game.Services.Zones);
            TokenFactory.CreatePredefined(PredefinedToken.Treasure, alice, 2, zones: game.Services.Zones);
            TokenFactory.CreatePredefined(PredefinedToken.Blood, alice, 2, zones: game.Services.Zones);
        }
        // Something of the opponent's to target: an artifact that is also a
        // nonbasic land, and a creature with flying. Three poison counters.
        game.Place(bob, "Darksteel Citadel");
        game.Place(bob, "Storm Crow");
        bob.AddPoisonCounters(3);

        var declared = new List<(string Name, ZoneType Zone, int Index, ICard Card, ActivatedAbility Ability)>();
        foreach (var name in names)
        {
            foreach (var zone in handToo ? new[] { ZoneType.Hand, ZoneType.Graveyard } : new[] { ZoneType.Graveyard })
            {
                var card = game.Place(alice, name, zone);
                declared.AddRange(OffBattlefield(card).Select((a, i) => (name, zone, i, (ICard)card, a)));
            }
        }

        var main = new HashSet<(Guid, Guid)>();
        var outsideMain = new HashSet<(Guid, Guid)>();
        var read = new List<StepStateType>();
        var script = game.Script(alice);
        script.QueueAttackers(new CombatPlan([new AttackerDeclaration(attacker, bob)]));
        Func<GameContext, PriorityAction> Read(StepStateType step, HashSet<(Guid, Guid)> into) => ctx =>
        {
            read.Add(step);
            into.UnionWith(PriorityLegalActions.Build(ctx).ActivatableAbilities.Select(a => (a.PermanentInstanceId, a.AbilityId)));
            return PriorityAction.Pass;
        };
        script.QueuePriorityAt(StepStateType.Upkeep, Read(StepStateType.Upkeep, outsideMain));
        var expected = new List<StepStateType> { StepStateType.Upkeep, StepStateType.PreCombatMain };
        if (handToo)
        {
            // Read with the stack empty, cast a spell, and read again with it
            // there, for an ability that targets one.
            var opt = game.Place(alice, "Opt", ZoneType.Hand);
            script.QueuePriorityAt(StepStateType.PreCombatMain, ctx =>
            {
                Read(StepStateType.PreCombatMain, main)(ctx);
                game.AddMana(alice, "U");
                return new PriorityAction.CastSpell(opt, [], HoldPriority: true);
            });
            expected.Add(StepStateType.PreCombatMain);
        }
        // With Opt on the stack this is no time for a sorcery-speed ability.
        script.QueuePriorityAt(StepStateType.PreCombatMain, Read(StepStateType.PreCombatMain, handToo ? outsideMain : main));
        script.QueuePriorityAt(StepStateType.DeclareBlockers, Read(StepStateType.DeclareBlockers, outsideMain));
        script.QueuePriorityAt(StepStateType.PostCombatMain, Read(StepStateType.PostCombatMain, main));
        expected.AddRange([StepStateType.DeclareBlockers, StepStateType.PostCombatMain]);

        await game.RunTurnAsync(alice);

        read.Should().Equal(expected);
        return declared.ToDictionary(
            d => (d.Name, d.Zone, d.Index),
            d =>
            {
                var key = (d.Card.InstanceId, d.Ability.Id);
                return new Seen(
                    ActivationZone.WorksFrom(d.Ability, d.Zone),
                    // An unproved Aura is refused as a card, its abilities in hand too (#4895).
                    CardImplementation.IsPlayable(d.Card, out _),
                    d.Ability.IsSorcerySpeed,
                    $"{d.Name}: {d.Ability.Label ?? d.Ability.KeywordName ?? "its ability"} that works from the {ActivationZone.Of(d.Ability)}",
                    ActivationZone.Of(d.Ability),
                    main.Contains(key) || outsideMain.Contains(key),
                    outsideMain.Contains(key));
            });
    }

    [Fact]
    public async Task EveryAbilityThatDeclaresAZone_IsOfferedFromThatZoneInAGame()
    {
        var names = CardsThatDeclareAZone();
        var full = await PlayTurnAsync(names, handToo: true);
        var emptyHand = await PlayTurnAsync(names, handToo: false);

        // The cards are put in the hand and the graveyard: an ability that
        // works only from somewhere else would pass here without being offered.
        full.Values.Where(s => s.WorksFrom is not (ZoneType.Hand or ZoneType.Graveyard))
            .Select(s => s.What)
            .Should().BeEmpty("a new activation zone needs the offer to look there, and this guard to place cards there");

        var failures = new List<string>();
        var offeredCount = 0;
        foreach (var (key, seen) in full)
        {
            var other = emptyHand.GetValueOrDefault(key);
            var offered = seen.Offered || other?.Offered == true;
            var shouldBe = seen.InItsZone && seen.Playable;
            var what = seen.What + (seen.InItsZone ? "" : ", in another zone");
            if (offered) offeredCount++;
            if (offered != shouldBe) failures.Add($"{what}: offered is {offered}, expected {shouldBe}");
            if (seen.SorcerySpeed && (seen.OfferedOutsideMain || other?.OfferedOutsideMain == true))
                failures.Add($"{what}: a sorcery-speed ability is offered outside sorcery timing (CR 602.5d)");
        }

        output.WriteLine($"{names.Count} cards declare a zone; {offeredCount} abilities offered from it");
        foreach (var failure in failures.Take(60)) output.WriteLine(failure);
        failures.Should().BeEmpty("an ability that declares an activation zone is offered from that zone");
        offeredCount.Should().BeGreaterThan(350);
    }

    /// <summary>
    /// CR 113.6 — a card that prints an ability for its hand or graveyard has
    /// no more battlefield abilities than its other lines print: a definition
    /// that builds the ability without naming its zone would offer it on the
    /// battlefield, beside the one built from the line.
    /// </summary>
    [Fact]
    public void APrintedZoneAbility_IsNotAlsoBuiltForTheBattlefield()
    {
        using var scratch = new TestGame();
        var failures = new List<string>();
        var looked = 0;
        foreach (var row in EmbeddedCardRepository.Shared.Search(q: null, implementedOnly: false, limit: int.MaxValue))
        {
            var zoneLines = PrintedZoneAbilities.LinesOf(row.OracleText).Select(l => l.Text).ToList();
            if (zoneLines.Count == 0 || row.Faces.Count > 0 || row.Power?.StartsWith('-') == true) continue;
            looked++;
            // "[cost]: [effect]" lines that are neither a zone ability nor a mana
            // ability, and crew, whose ability is its keyword line (CR 702.122a).
            var printed = row.OracleText!.Split('\n')
                .Select(l => Regex.Replace(l, @"\s*\([^()]*\)", "").Trim())
                .Count(l => (l.StartsWith("Crew ", StringComparison.Ordinal) || Regex.IsMatch(l, "^[^:\"]+: (?!Add )"))
                    && !zoneLines.Contains(l));
            var built = scratch.Game.CreateCard(scratch.Alice, row.Name).Abilities.OfType<ActivatedAbility>()
                .Count(a => a is not IManaAbility && a.KeywordName is null && !ActivationZone.IsOffBattlefield(a));
            if (built > printed) failures.Add($"{row.Name}: {built} on the battlefield, {printed} printed");
        }
        looked.Should().BeGreaterThan(100);
        failures.Should().BeEmpty("an ability for the hand or graveyard names its zone");
    }
}
