using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Keywords;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Tests.Zones;

/// <summary>
/// #5215, CR 400.7 / 608.2b — an ability that moves "it" or "this card" does
/// nothing to the card once it is no longer that object. Every card the engine
/// implements is put through each way its own abilities can be put on the stack,
/// and in response the card is moved away. Afterwards it is where the response
/// put it, as that same object, and in one zone only.
/// </summary>
[Trait("Category", "Guard")]
public sealed class AMoveOfALeftObjectDoesNothingGuardTests(ITestOutputHelper output)
{
    [Fact]
    public async Task NoAbilityMovesItsCardAfterTheCardHasMovedOn()
    {
        var names = ImplementedCardNames.All.Order(StringComparer.Ordinal).ToList();
        var found = await GuardSweep.SelectAsync(names, async name =>
        {
            var failures = new List<string>();
            foreach (var scenario in Scenarios)
            {
                var failure = await RunAsync(name, scenario);
                if (failure is not null) failures.Add(failure);
            }
            return failures;
        });
        var failures = found.SelectMany(f => f).ToList();

        foreach (var line in failures.Order(StringComparer.Ordinal)) output.WriteLine(line);
        failures.Should().BeEmpty();
    }

    // Watched: whose object the response takes away. Null: the card itself.
    private sealed record Scenario(
        string Name, ZoneType Start, Func<TestGame, Card, Task> Cause, ZoneType Answer,
        bool Back = false, string? Watched = null, bool Theirs = false);

    private static readonly Scenario[] Scenarios =
    [
        new("dies, exiled", ZoneType.Battlefield, Move(ZoneType.Graveyard), ZoneType.Exile),
        new("dies, exiled and put back", ZoneType.Battlefield, Move(ZoneType.Graveyard), ZoneType.Exile, Back: true),
        new("discarded, exiled", ZoneType.Hand, Move(ZoneType.Graveyard), ZoneType.Exile),
        new("milled, exiled", ZoneType.Library, Move(ZoneType.Graveyard), ZoneType.Exile),
        new("exiled, put into the graveyard", ZoneType.Battlefield, Move(ZoneType.Exile), ZoneType.Graveyard),
        new("returned to hand, exiled", ZoneType.Battlefield, Move(ZoneType.Hand), ZoneType.Exile),
        new("enters, exiled", ZoneType.Hand, Move(ZoneType.Battlefield), ZoneType.Exile),
        new("enters, exiled and put back", ZoneType.Hand, Move(ZoneType.Battlefield), ZoneType.Exile, Back: true),
        new("upkeep in graveyard, exiled", ZoneType.Graveyard, (g, _) => g.BeginStepAsync(StepStateType.Upkeep), ZoneType.Exile),
        new("end step in graveyard, exiled", ZoneType.Graveyard, (g, _) => g.BeginStepAsync(StepStateType.End), ZoneType.Exile),
        new("upkeep on the battlefield, exiled and put back", ZoneType.Battlefield, (g, _) => g.BeginStepAsync(StepStateType.Upkeep), ZoneType.Exile, Back: true),
        new("end step on the battlefield, exiled and put back", ZoneType.Battlefield, (g, _) => g.BeginStepAsync(StepStateType.End), ZoneType.Exile, Back: true),
        new("end step on the battlefield, put into the graveyard", ZoneType.Battlefield, (g, _) => g.BeginStepAsync(StepStateType.End), ZoneType.Graveyard),
        new("battlefield ability, exiled", ZoneType.Battlefield, ActivateEachAsync, ZoneType.Exile),
        new("graveyard ability, exiled", ZoneType.Graveyard, ActivateEachAsync, ZoneType.Exile),
        new("another creature dies, exiled", ZoneType.Battlefield, Move(ZoneType.Graveyard), ZoneType.Exile, Watched: "Grizzly Bears"),
        new("another creature dies, exiled and put back", ZoneType.Battlefield, Move(ZoneType.Graveyard), ZoneType.Exile, Back: true, Watched: "Grizzly Bears"),
        new("their creature dies, exiled", ZoneType.Battlefield, Move(ZoneType.Graveyard), ZoneType.Exile, Watched: "Grizzly Bears", Theirs: true),
        new("a land enters, seen from the graveyard, exiled", ZoneType.Graveyard, EntersAsync("Forest"), ZoneType.Exile),
        new("a land enters, seen from the graveyard, exiled and put back", ZoneType.Graveyard, EntersAsync("Forest"), ZoneType.Exile, Back: true),
        new("a creature enters, seen from the graveyard, exiled and put back", ZoneType.Graveyard, EntersAsync("Grizzly Bears"), ZoneType.Exile, Back: true),
        new("creatures die, seen from the graveyard, exiled and put back", ZoneType.Graveyard, CreaturesDie, ZoneType.Exile, Back: true),
        new("a land card is milled, exiled", ZoneType.Library, Move(ZoneType.Graveyard), ZoneType.Exile, Watched: "Forest"),
    ];

    // These take whatever is there as they resolve (a whole graveyard, every
    // creature, a card chosen then), the card that came back among it.
    private static readonly IReadOnlySet<string> TakesWhateverIsThere = new HashSet<string>
    {
        "Boggart Trawler", "Bojuka Bog", "Cabal Therapist", "Emrakul, the World Anew",
        "Kozilek, Butcher of Truth", "Rest in Peace", "Samwise Gamgee", "Scavenger Grounds",
    };

    // #5235: the effect performs the ability's own cost (sacrifice or exile
    // of the source), which the guard's cost check below cannot see.
    private static readonly IReadOnlySet<string> PaysItsCostInTheEffect =
        new HashSet<string> { "Shefet Dunes", "The Stone Brain" };

    private static Func<TestGame, Card, Task> EntersAsync(string other) => (game, _) =>
    {
        game.Enter(game.Alice, other);
        return Task.CompletedTask;
    };

    private static Task CreaturesDie(TestGame game, Card card)
    {
        foreach (var player in game.Game.Players)
            foreach (var other in player.Zones.Battlefield.GetCards().OfType<Creature>().ToList())
                game.Services.Zones.MoveCard(other, ZoneType.Battlefield, ZoneType.Graveyard);
        return Task.CompletedTask;
    }

    private static Func<TestGame, Card, Task> Move(ZoneType to) => (game, card) =>
    {
        game.Services.Zones.MoveCard(card, card.Zone, to, card.Owner);
        return Task.CompletedTask;
    };

    private static async Task ActivateEachAsync(TestGame game, Card card)
    {
        game.AddMana(game.Alice, "WWWWWWUUUUUUBBBBBBRRRRRRGGGGGGCCCCCC");
        var from = card.Zone;
        foreach (var ability in card.Abilities.OfType<IActivatedAbility>().ToList())
        {
            if (card.Zone != from) return;
            await game.ActivateAsync(game.Alice, ability);
        }
    }

    private static async Task<string?> RunAsync(string name, Scenario scenario)
    {
        if (scenario.Back && TakesWhateverIsThere.Contains(name)) return null;
        using var game = new TestGame();
        Card? subject = null;
        Responder? responder = null;
        try
        {
            SetTheTable(game);
            Card card;
            if (scenario.Watched is { } watched)
            {
                card = game.Place(game.Alice, name, ZoneType.Battlefield);
                subject = game.Place(scenario.Theirs ? game.Bob : game.Alice, watched, scenario.Start);
                if (card is Permanent attachment && subject is Permanent { Zone: ZoneType.Battlefield } host
                    && (CurrentTypes.HasSubtype(card, CardSubtype.Aura) || CurrentTypes.HasSubtype(card, CardSubtype.Equipment)))
                    attachment.AttachTo(host);
            }
            else
            {
                card = subject = game.Place(game.Alice, name, scenario.Start);
            }
            // An Aura put back with nothing to enchant is put into the graveyard
            // again (CR 704.5m) and its "put into a graveyard" ability triggers anew.
            if (scenario.Back && ReferenceEquals(card, subject) && CurrentTypes.HasSubtype(card, CardSubtype.Aura)) return null;
            responder = new Responder(game, subject, scenario);
            game.SetAgent(game.Alice, responder);
            game.SetAgent(game.Bob, new Responder(game, card: null));
            await scenario.Cause(game, subject);
            await game.ResolveAsync();
        }
        catch (Exception ex)
        {
            // Before the response, the card cannot be put through this scenario
            // (no such zone for it, a choice this seat cannot make).
            return responder?.Answered is null ? null : $"{name} [{scenario.Name}]: threw {ex.GetType().Name}";
        }

        if (responder.Answered is not { } left || subject is null) return null;
        return Judge(game, subject, left) is { } failure ? $"{name} [{scenario.Name}]: {failure}" : null;
    }

    // Every ability a card has, resolved as if it had been put on the stack and
    // the card had then moved, whatever its trigger condition or cost is.
    // From: where the card was as the ability was put on the stack. Died: it was
    // a permanent then, and the ability is about the card in the graveyard.
    private sealed record OnTheStack(string Name, ZoneType From, bool Died, bool Back);

    private static readonly OnTheStack[] Resolutions =
    [
        new("of a permanent that left and is back", ZoneType.Battlefield, Died: false, Back: true),
        new("of a card in the graveyard, exiled", ZoneType.Graveyard, Died: false, Back: false),
        new("of a card in the graveyard, exiled and put back", ZoneType.Graveyard, Died: false, Back: true),
        new("of a permanent that died, exiled", ZoneType.Battlefield, Died: true, Back: false),
        new("of a permanent that died, exiled and put back", ZoneType.Battlefield, Died: true, Back: true),
    ];

    [Fact]
    public async Task NoAbilityResolvingAfterItsCardHasMovedOnMovesTheCard()
    {
        var found = await GuardSweep.SelectAsync(ImplementedCardNames.All.Order(StringComparer.Ordinal), async name =>
        {
            var failures = new List<string>();
            foreach (var resolution in Resolutions)
            {
                for (var index = 0; ; index++)
                {
                    var (failure, more) = await ResolveAsync(name, resolution, index);
                    if (failure is not null) failures.Add(failure);
                    if (!more) break;
                }
            }
            return failures;
        });
        var failures = found.SelectMany(f => f).ToList();

        foreach (var line in failures) output.WriteLine(line);
        failures.Should().BeEmpty();
    }

    private static async Task<(string? Failure, bool More)> ResolveAsync(string name, OnTheStack how, int index)
    {
        if (how.Back && TakesWhateverIsThere.Contains(name)) return (null, false);
        if (how.From == ZoneType.Battlefield && !how.Died && PaysItsCostInTheEffect.Contains(name)) return (null, false);
        using var game = new TestGame();
        var more = false;
        try
        {
            SetTheTable(game);
            var card = game.Place(game.Alice, name, how.From);
            // See the scenarios above: an Aura put back unattached leaves again.
            if (how.Back && CurrentTypes.HasSubtype(card, CardSubtype.Aura) && how.From == ZoneType.Battlefield && !how.Died)
                return (null, false);

            var abilities = card.Abilities.Where(a => a is TriggeredAbility or ActivatedAbility).ToList();
            if (index >= abilities.Count) return (null, false);
            more = index + 1 < abilities.Count;
            var ability = abilities[index];
            if (ability is ActivatedAbility paid && paid.Costs.Any(MovesItsSource)) return (null, more);
            var agent = new Responder(game, card: null);
            game.SetAgent(game.Alice, agent);
            game.SetAgent(game.Bob, new Responder(game, card: null));

            var source = card.Ref;
            if (how.Died) game.Services.Zones.MoveCard(card, ZoneType.Battlefield, ZoneType.Graveyard);
            var from = card.Zone;
            if (how.Back || how.From == ZoneType.Graveyard || how.Died)
            {
                game.Services.Zones.MoveCard(card, from, ZoneType.Exile);
                if (how.Back) game.Place(game.Alice, card, from);
            }
            var left = card.Ref;

            using var scope = game.Game.EnterScope();
            if (ability is TriggeredAbility triggered)
            {
                triggered.RestoreSourceObject(source);
                await triggered.ResolveAsync(agent, game.Context(game.Alice));
            }
            else if (ability is ActivatedAbility activated)
            {
                activated.SourceObject = source;
                await activated.ResolveAsync(agent, game.Context(game.Alice));
            }

            var failure = Judge(game, card, left);
            return (failure is null ? null : $"{name} [ability {index} {how.Name}]: {failure}", more);
        }
        catch (Exception)
        {
            // The ability cannot be resolved this way (it needs a choice made as
            // it was put on the stack). Not what this guard is about.
            return (null, more);
        }
    }

    // A cost that takes the source off the battlefield or out of a zone. Several
    // of these abilities repeat the cost in their effect, guarded by the zone
    // alone: #5235 removes the repetition and this exclusion.
    private static bool MovesItsSource(ICost cost) =>
        cost is SacrificeSelfCost or AdditionalCost { CostType: AdditionalCostType.Sacrifice }
        || cost.GetType().Name.Contains("Self", StringComparison.Ordinal);

    private static void SetTheTable(TestGame game)
    {
        // Something to draw, to target and to choose.
        for (var i = 0; i < 4; i++) game.Place(game.Alice, "Forest", ZoneType.Library);
        for (var i = 0; i < 4; i++) game.Place(game.Bob, "Forest", ZoneType.Library);
        game.Place(game.Alice, "Grizzly Bears", ZoneType.Battlefield);
        game.Place(game.Bob, "Grizzly Bears", ZoneType.Battlefield);
        game.Place(game.Alice, "Grizzly Bears", ZoneType.Graveyard);
        game.Place(game.Alice, "Forest", ZoneType.Battlefield);
    }

    // Null while the card is the object the response left, in that zone only.
    private static string? Judge(TestGame game, Card card, ObjectRef left)
    {
        var holding = game.Game.Players
            .SelectMany(p => Enum.GetValues<ZoneType>()
                .Where(z => z != ZoneType.None)
                .SelectMany(z => p.Zones.GetZone(z)?.GetCards().Where(c => ReferenceEquals(c, card)).Select(_ => z)
                                 ?? []))
            .ToList();
        return card.Ref == left && holding.Count == 1 && holding[0] == card.Zone
            ? null
            : $"zone {card.Zone}, held by {string.Join("+", holding)}, moved {card.Ref.Incarnation - left.Incarnation} more times";
    }

    // Passes priority; the first time something is on the stack it moves the card.
    private sealed class Responder(TestGame game, Card? card, Scenario? scenario = null) : StubAgent, IPlayerAgent
    {
        public ObjectRef? Answered { get; private set; }
        private int _asked;

        Task<PriorityAction> IPlayerAgent.ChoosePriorityActionAsync(GameContext ctx, CancellationToken ct)
        {
            if (++_asked > 200) throw new InvalidOperationException("the scenario does not end");
            if (card is not null && scenario is not null && Answered is null && game.Services.Stack.Count > 0
                && card.Zone != scenario.Answer && card.Zone is not (ZoneType.Stack or ZoneType.None))
            {
                var from = card.Zone;
                game.Services.Zones.MoveCard(card, from, scenario.Answer, card.Owner);
                // Put back without a move event: a new object nothing triggered on.
                if (scenario.Back) game.Place(card.Owner!, card, from);
                Answered = card.Ref;
            }
            return Task.FromResult<PriorityAction>(new PriorityAction.PassAction());
        }

        Task<IReadOnlyList<object>> IPlayerAgent.ChooseTargetsAsync(GameContext ctx, TargetRequest request, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<object>>(request.LegalCandidates.Take(request.MaxTargets).ToList());

        Task<ScryAction.ScryDecision> IPlayerAgent.ChooseScryDecisionAsync(GameContext? ctx, IReadOnlyList<ICard> peeked, CancellationToken ct) =>
            Task.FromResult(new ScryAction.ScryDecision(ToBottom: [], TopOrder: peeked));

        Task<SurveilAction.SurveilDecision> IPlayerAgent.ChooseSurveilDecisionAsync(GameContext? ctx, IReadOnlyList<ICard> peeked, CancellationToken ct) =>
            Task.FromResult(new SurveilAction.SurveilDecision(ToGraveyard: [], TopOrder: peeked));

        Task<bool> IPlayerAgent.ChooseToPayAsync(GameContext? ctx, PaymentOffer offer, CancellationToken ct) => Task.FromResult(false);

        Task<int> IPlayerAgent.ChooseXAsync(GameContext ctx, ICard source, CancellationToken ct) => Task.FromResult(1);

        Task<int> IPlayerAgent.ChooseModeAsync(GameContext ctx, IReadOnlyList<string> modes, IReadOnlyList<BotIntent>? modeIntents, CancellationToken ct) => Task.FromResult(0);

        Task<bool> IPlayerAgent.ChooseYesNoAsync(GameContext? ctx, string question, string? sourceCardName, CancellationToken ct) => Task.FromResult(true);

        Task<bool> IPlayerAgent.ChooseYesNoAsync(string question, BotIntent intent, CancellationToken ct) => Task.FromResult(true);

        Task<IReadOnlyList<ITriggeredAbility>> IPlayerAgent.OrderTriggersAsync(GameContext ctx, IReadOnlyList<ITriggeredAbility> mine, CancellationToken ct) => Task.FromResult(mine);
    }
}
