using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Random;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// CR 601.2 / 732.1 — a human casting a spell is never left at a casting
/// prompt with no legal answer, and can back out of a cast at each casting
/// prompt. Repro from the client's scripted games: DimirMidrange vs Belcher,
/// seed 1, turn 15 — Drown in the Loch offered, the mode prompt arrived with
/// every mode unchoosable and no way to answer or cancel.
/// </summary>
public class CastPromptDeadEndTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    private static (GameFacade Facade, Dictionary<string, Land> Lands) Game(params (string Name, CardSubtype Sub)[] lands)
        => Game(Array.Empty<string>(), lands);

    /// <summary><paramref name="realCards"/> are built the production way
    /// (shells in Alice's deck, bound by the facade) and moved to her hand.</summary>
    private static (GameFacade Facade, Dictionary<string, Land> Lands) Game(string[] realCards, params (string Name, CardSubtype Sub)[] lands)
    {
        var deck = Enumerable.Range(0, 20).Select(_ => (ICard)new Land("Wastes"))
            .Concat(realCards.Select(n => DeckCardShellBuilder.Build(Repo.GetByName(n)!)))
            .ToList();
        var facade = GameFacade.Create("Alice", "Bob", deck, deck.Select(_ => (ICard)new Land("Wastes")).ToList(), cardRepo: Repo);
        var map = new Dictionary<string, Land>();
        var n = 0;
        foreach (var (name, sub) in lands)
        {
            var land = new Land(name, supertypes: new[] { CardSupertype.Basic }, subtypes: new[] { sub });
            land.SetOwner(facade.Alice); land.ChangeController(facade.Alice);
            OracleManaBinder.BindBasicLandMana(land, facade.Alice);
            facade.Place(facade.Alice, land, ZoneType.Battlefield);
            map[$"{name}{n++}"] = land;
        }
        foreach (var name in realCards)
        {
            var built = facade.Alice.Zones.Library.GetCards().First(c => c.Name == name);
            facade.Place(facade.Alice, built, ZoneType.Hand);
        }
        return (facade, map);
    }

    private static Card InHand(GameFacade facade, Card c)
    {
        c.SetOwner(facade.Alice); c.SetController(facade.Alice);
        facade.Place(facade.Alice, c, ZoneType.Hand);
        return c;
    }

    /// <summary>The card's zone at Alice's first priority prompt after the
    /// cast attempt (before cleanup can discard it).</summary>
    private ZoneType? _zoneAfterCast;

    /// <summary>Every prompt in order: (Alice?, kinds).</summary>
    private readonly List<(bool Alice, IReadOnlyList<string> Kinds)> _order = new();

    private readonly List<string> _refusals = new();

    /// <summary>Runs Alice's first main phase: casts <paramref name="card"/>
    /// once (a refused cast is recorded and passed), pays with
    /// <paramref name="payWith"/> (every land by default), and hands each other
    /// Alice prompt to <paramref name="onCastPrompt"/> (null answer =
    /// pass/decline as usual).</summary>
    private async Task<List<PromptDto>> Drive(GameFacade facade, Card card, Func<PromptDto, GameCommand?> onCastPrompt,
        IReadOnlyList<Guid>? payWith = null)
    {
        var seen = new List<PromptDto>();
        var cast = false;
        using var sub = facade.SubscribePrompts(p =>
        {
            GameCommand? answer = null;
            lock (_order) _order.Add((p.PlayerId == facade.Alice.Id, p.ExpectedKinds));
            if (p.ExpectedKinds.Contains(nameof(MulliganCommand))) answer = new MulliganCommand(Keep: true);
            else if (p.PlayerId != facade.Alice.Id)
            {
                if (p.ExpectedKinds.Contains(nameof(PassPriorityCommand))) answer = new PassPriorityCommand();
            }
            else
            {
                lock (seen) seen.Add(p);
                if (p.ExpectedKinds.Contains(nameof(ChooseManaCommand)))
                    answer = new ChooseManaCommand(payWith
                        ?? facade.Alice.Zones.Battlefield.GetCards().OfType<Land>().Select(l => l.InstanceId).ToList());
                else if (!cast && p.ExpectedKinds.Contains(nameof(CastSpellCommand)))
                {
                    cast = true;
                    answer = new CastSpellCommand(card.InstanceId, Array.Empty<Guid>(), null, null);
                }
                else if (p.ExpectedKinds.Contains(nameof(PassPriorityCommand)))
                {
                    if (cast) _zoneAfterCast ??= card.Zone;
                    answer = new PassPriorityCommand();
                }
                else answer = (GameCommand?)CleanupDiscardAnswer.For(p) ?? onCastPrompt(p);
            }
            if (answer is ChooseManaCommand)
            {
                // A refused mana answer keeps the prompt open (CR 601.2g):
                // record the reason and cancel the cast.
                var player = p.PlayerId;
                _ = facade.SubmitAsync(answer with { PlayerId = player }).ContinueWith(r =>
                {
                    lock (_refusals) _refusals.Add(r.Exception!.GetBaseException().Message);
                    _ = facade.SubmitAsync(new CancelCastCommand { PlayerId = player });
                }, TaskContinuationOptions.OnlyOnFaulted);
            }
            else if (answer is CastSpellCommand)
            {
                var player = p.PlayerId;
                _ = facade.SubmitAsync(answer with { PlayerId = player }).ContinueWith(r =>
                {
                    lock (_refusals) _refusals.Add(r.Exception!.GetBaseException().Message);
                    _zoneAfterCast ??= card.Zone;
                    _ = facade.SubmitAsync(new PassPriorityCommand { PlayerId = player });
                }, TaskContinuationOptions.OnlyOnFaulted);
            }
            else if (answer != null) _ = facade.SubmitAsync(answer with { PlayerId = p.PlayerId });
        });
        await facade.StartFullGameAsync(firstPlayerSlot: 0, maxTurns: 1, rng: new GameRandom(1));
        await facade.FullGameTask!.WaitAsync(TimeSpan.FromSeconds(30));
        lock (seen) return seen.ToList();
    }

    [Fact]
    public async Task DrownInTheLoch_WithNoSpellAndNoCreature_IsNotOffered_AndAForcedCastIsRefusedWithoutAModePrompt()
    {
        var (facade, _) = Game(("Island", CardSubtype.Island), ("Swamp", CardSubtype.Swamp));
        var drown = InHand(facade, new Instant("Drown in the Loch", "{U}{B}"));

        var prompts = await Drive(facade, drown, _ => null);

        prompts.First(p => p.LegalActions != null).LegalActions!.CastableCardIds
            .Should().NotContain(drown.InstanceId, "CR 601.2c / 700.2 — no mode has a legal target");
        prompts.Should().NotContain(p => p.ModeOptions != null,
            "a cast whose modes can't be chosen is refused, not prompted");
        _zoneAfterCast.Should().Be(ZoneType.Hand);
        lock (_refusals) _refusals.Should().ContainSingle(r => r.Contains("Drown in the Loch") && r.Contains("not offered"),
            "the player is told why the cast was refused");
    }

    [Fact]
    public async Task TheTargetsPrompt_OfACast_AcceptsCancel_AndTheCardGoesBackToHand()
    {
        var (facade, _) = Game(("Mountain", CardSubtype.Mountain));
        var bolt = InHand(facade, new Instant("Lightning Bolt", "{R}"));
        PromptDto? targets = null;

        await Drive(facade, bolt, p =>
        {
            if (!p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand))) return null;
            targets ??= p;
            return new CancelCastCommand();
        });

        targets.Should().NotBeNull();
        targets!.ExpectedKinds.Should().Contain(nameof(CancelCastCommand));
        _zoneAfterCast.Should().Be(ZoneType.Hand);
        // CR 732.1 — the game is back where it was: Alice, who cast the
        // spell, has priority again (as after a cancel at the payment prompt).
        var after = _order.SkipWhile(o => !o.Kinds.Contains(nameof(ChooseTargetsCommand))).Skip(1).First();
        after.Alice.Should().BeTrue("a cancelled cast does not pass priority");
        after.Kinds.Should().Contain(nameof(CastSpellCommand));
    }

    [Fact]
    public async Task ACancelledCast_ByTheNonActivePlayer_LeavesPriorityWithThatPlayer()
    {
        // CR 117.3c / 732.1 — Bob, not the active player, starts Lightning
        // Bolt in Alice's turn and backs out at the targets prompt. Nothing
        // happened: Bob is asked again, not Alice.
        var (facade, _) = Game();
        var mountain = new Land("Mountain", supertypes: new[] { CardSupertype.Basic }, subtypes: new[] { CardSubtype.Mountain });
        mountain.SetOwner(facade.Bob); mountain.ChangeController(facade.Bob);
        OracleManaBinder.BindBasicLandMana(mountain, facade.Bob);
        facade.Place(facade.Bob, mountain, ZoneType.Battlefield);
        var bolt = new Instant("Lightning Bolt", "{R}");
        bolt.SetOwner(facade.Bob); bolt.SetController(facade.Bob);
        facade.Place(facade.Bob, bolt, ZoneType.Hand);

        var order = new List<(bool Bob, IReadOnlyList<string> Kinds)>();
        var cast = false;
        using var sub = facade.SubscribePrompts(p =>
        {
            GameCommand? answer = null;
            var isBob = p.PlayerId == facade.Bob.Id;
            lock (order) order.Add((isBob, p.ExpectedKinds));
            if (p.ExpectedKinds.Contains(nameof(MulliganCommand))) answer = new MulliganCommand(Keep: true);
            else if (isBob && !cast && p.LegalActions?.CastableCardIds.Contains(bolt.InstanceId) == true)
            {
                cast = true;
                answer = new CastSpellCommand(bolt.InstanceId, Array.Empty<Guid>(), null, null);
            }
            else if (isBob && p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand))) answer = new CancelCastCommand();
            else if (p.ExpectedKinds.Contains(nameof(ChooseManaCommand)))
                answer = new ChooseManaCommand(new List<Guid> { mountain.InstanceId });
            else if (p.ExpectedKinds.Contains(nameof(PassPriorityCommand))) answer = new PassPriorityCommand();
            if (answer is ChooseManaCommand)
            {
                // A refused mana answer keeps the prompt open (CR 601.2g):
                // record the reason and cancel the cast.
                var player = p.PlayerId;
                _ = facade.SubmitAsync(answer with { PlayerId = player }).ContinueWith(r =>
                {
                    lock (_refusals) _refusals.Add(r.Exception!.GetBaseException().Message);
                    _ = facade.SubmitAsync(new CancelCastCommand { PlayerId = player });
                }, TaskContinuationOptions.OnlyOnFaulted);
            }
            else if (answer != null) _ = facade.SubmitAsync(answer with { PlayerId = p.PlayerId });
        });
        await facade.StartFullGameAsync(firstPlayerSlot: 0, maxTurns: 1, rng: new GameRandom(1));
        await facade.FullGameTask!.WaitAsync(TimeSpan.FromSeconds(30));

        cast.Should().BeTrue("Bob is offered Lightning Bolt in Alice's turn");
        bolt.Zone.Should().Be(ZoneType.Hand);
        List<(bool Bob, IReadOnlyList<string> Kinds)> seen;
        lock (order) seen = order.ToList();
        var after = seen.SkipWhile(o => !o.Kinds.Contains(nameof(ChooseTargetsCommand))).Skip(1).First();
        after.Bob.Should().BeTrue("a cancelled cast is a no-op: the same player is asked again");
        after.Kinds.Should().Contain(nameof(CastSpellCommand));
    }

    [Fact]
    public async Task ACastReversedForUnpayableMana_AsksTheSamePersonAgain_WithTheReason()
    {
        // CR 601.2g / 106.4 — Alice names a Mountain to pay for Opt ({U}). The
        // answer is refused with the reason and the mana prompt stays open
        // (#3708); she cancels and keeps priority, instead of losing it to a
        // forced pass.
        var (facade, lands) = Game(("Mountain", CardSubtype.Mountain), ("Island", CardSubtype.Island));
        var opt = InHand(facade, new Instant("Opt", "{U}"));
        await Drive(facade, opt, _ => null, payWith: new[] { lands["Mountain0"].InstanceId });

        _zoneAfterCast.Should().Be(ZoneType.Hand);
        var after = _order.SkipWhile(o => !o.Kinds.Contains(nameof(ChooseManaCommand))).Skip(1).First();
        after.Alice.Should().BeTrue("a person whose cast the engine reversed is asked again");
        after.Kinds.Should().Contain(nameof(CastSpellCommand));
        lock (_refusals) _refusals.Should().ContainSingle(r => r.Contains("Mountain makes no mana that {U} still needs"));
    }

    [Fact]
    public async Task TheModePrompt_OfACast_AcceptsCancel()
    {
        var (facade, _) = Game(("Island", CardSubtype.Island), ("Mountain", CardSubtype.Mountain));
        var charm = InHand(facade, new Instant("Izzet Charm", "{U}{R}"));
        PromptDto? modes = null;

        await Drive(facade, charm, p =>
        {
            if (p.ModeOptions == null) return null;
            modes ??= p;
            return new CancelCastCommand();
        });

        modes.Should().NotBeNull("Izzet Charm's draw mode is always choosable");
        modes!.ExpectedKinds.Should().Contain(nameof(CancelCastCommand));
        _zoneAfterCast.Should().Be(ZoneType.Hand);
    }

    [Fact]
    public async Task TheXPrompt_OfACast_AcceptsCancel()
    {
        var (facade, _) = Game(("Mountain", CardSubtype.Mountain), ("Mountain", CardSubtype.Mountain));
        // Blaze, not Banefire: Banefire is not playable until #4229 (#4156).
        var banefire = InHand(facade, new Sorcery("Blaze", "{X}{R}"));
        PromptDto? x = null;

        await Drive(facade, banefire, p =>
        {
            if (!p.ExpectedKinds.Contains(nameof(ChooseXCommand))) return null;
            x ??= p;
            return new CancelCastCommand();
        });

        x.Should().NotBeNull();
        x!.ExpectedKinds.Should().Contain(nameof(CancelCastCommand));
        _zoneAfterCast.Should().Be(ZoneType.Hand);
        facade.Alice.Zones.Battlefield.GetCards().OfType<Land>().Should().OnlyContain(l => !l.IsTapped,
            "X is chosen before anything is paid");
    }

    [Fact]
    public async Task ATargetRequestWithTooFewCandidates_RewindsWithoutPromptingAPoolOnlyAgent()
    {
        var game = new TestGame();
        var alice = game.Alice;
        var bob = game.Bob;
        var agent = new RemoteAgent(alice);
        var raised = 0;
        agent.PromptRequested += _ => raised++;
        var ctx = new Majik.Core.Game.GameContext(alice, new[] { alice, bob }, alice, 1,
            Majik.Core.StateMachine.StepStateType.PreCombatMain, game.Services.Stack);
        var request = new Majik.Core.Players.Agents.TargetRequest("two target creatures", 2, 2,
            new object[] { new Creature("Lonely Bear", "{1}{G}", 2, 2) });

        var act = () => Majik.Core.Targeting.TargetCollection.CollectAsync(
            new[] { request }, null, ctx, agent, throwOnInsufficient: true);

        await act.Should().ThrowAsync<InvalidOperationException>();
        raised.Should().Be(0, "a prompt that can't be answered legally is never raised");
    }

    [Fact]
    public async Task AModalTrigger_ShipsEachModesAvailability_LikeAModalSpell()
    {
        // CR 700.2 / 603.3c — Knight of Autumn's ETB: "destroy target artifact
        // or enchantment" can't be chosen with none on the battlefield; the
        // other two modes can.
        var (facade, _) = Game(new[] { "Knight of Autumn" },
            ("Forest", CardSubtype.Forest), ("Plains", CardSubtype.Plains), ("Forest", CardSubtype.Forest));
        var knight = (Card)facade.Alice.Zones.Hand.GetCards().First(c => c.Name == "Knight of Autumn");
        PromptDto? modes = null;

        await Drive(facade, knight, p =>
        {
            if (p.ModeOptions == null) return null;
            modes ??= p;
            return new ChooseModeCommand(2);
        });

        modes.Should().NotBeNull("the ETB trigger asks for its mode");
        modes!.ModeOptions!.Select(m => m.IsChoosable).Should().Equal(true, false, true);
        modes.ModeOptions![1].UnavailableReason.Should().Contain("artifact or enchantment");
    }
}