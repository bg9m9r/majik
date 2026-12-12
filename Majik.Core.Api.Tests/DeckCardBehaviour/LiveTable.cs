using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Random;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.TestSupport;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>One seat's starting position. Every card is built from a deck shell
/// through <see cref="GameFacade.Create"/>, the way a real game builds it.</summary>
public sealed record Seat(
    string[]? Hand = null,
    string[]? Battlefield = null,
    string[]? Graveyard = null,
    string[]? Library = null,
    int Wastes = 20);

/// <summary>
/// A real game through <see cref="GameFacade.StartFullGameAsync"/> with both
/// seats answered by a script: the test decides what Alice (and Bob) do at
/// each of their priority prompts; every other prompt gets a plain answer
/// (targets from <see cref="PreferTargets"/> or the opponent's side, mana
/// auto-paid, "may" answered yes, the first option of a choice, no attackers
/// unless <see cref="Attack"/> is set).
/// </summary>
public sealed class LiveTable
{
    private static readonly ICardRepository Repo = new EmbeddedCardRepository();

    public GameFacade Facade { get; }
    public Player Alice => Facade.Alice;
    public Player Bob => Facade.Bob;
    /// <summary>The third seat of a three-seat table.</summary>
    public Player Carol => Facade.Seats[2];
    public List<PromptDto> Prompts { get; } = new();
    public Func<PromptDto, DeclareAttackersCommand?>? AttackAnswer { get; set; }
    public List<string> Problems { get; } = new();

    /// <summary>Ids tried first when a targets or choice prompt offers them.</summary>
    public List<Guid> PreferTargets { get; } = new();

    /// <summary>The seed of the game's random source (coin flips, shuffles).</summary>
    public int Seed { get; set; } = 1;

    /// <summary>Asked first at a target prompt (more than one target for one
    /// slot); null leaves the default answer.</summary>
    public Func<PromptDto, GameCommand?>? TargetAnswer { get; set; }

    /// <summary>Targets answered in order, one per target prompt, before
    /// <see cref="PreferTargets"/> (for a spell with two target slots that
    /// must name different objects).</summary>
    public Queue<Guid> TargetOrder { get; } = new();

    /// <summary>Names tried first when a choice offers named options.</summary>
    public List<string> PreferNames { get; } = new();

    /// <summary>How many options a choice prompt takes when its range allows
    /// it (escalate's modes); null = the minimum, at least one.</summary>
    public int? ChoiceTake { get; set; }

    /// <summary>Blocks the defending seat declares: each blocker it controls
    /// blocks the given attacker. Empty: no blocks.</summary>
    public List<(Guid Blocker, Guid Attacker)> Blocks { get; } = new();

    /// <summary>Asked first at a choice prompt; a command answers it, null
    /// leaves the default answer.</summary>
    public Func<PromptDto, GameCommand?>? ChoiceAnswer { get; set; }
    public Func<PromptDto, bool>? CancelPrompt { get; set; }

    /// <summary>#3795 — answers a reveal-and-choose prompt before the default
    /// (the first eligible card); null falls through.</summary>
    public Func<PromptDto, GameCommand?>? RevealAnswer { get; set; }

    /// <summary>#4125 — answers a divide-damage prompt (a spell's or a
    /// combat division) before the default; null falls through.</summary>
    public Func<PromptDto, GameCommand?>? DivisionAnswer { get; set; }

    /// <summary>CR 732.1 — when it returns true for a prompt that lists
    /// <c>CancelCastCommand</c>, the seat backs out of the cast or activation
    /// there instead of answering. Every prompt is also recorded in
    /// <see cref="Prompts"/>, offered cancel or not.</summary>
    public Func<PromptDto, bool>? CancelAt { get; set; }

    /// <summary>#4125 — every combat division prompt answered by default.</summary>
    public List<PromptDto> CombatDivisions { get; } = new();

    /// <summary>Choose no target at a target prompt ("up to one"); off by default.</summary>
    public bool DeclineTargets { get; set; }

    /// <summary>#4431 — answers an order-triggers prompt; null keeps the
    /// listed order.</summary>
    public Func<PromptDto, GameCommand?>? OrderAnswer { get; set; }

    /// <summary>Called with every prompt as it arrives, before it is answered,
    /// while the engine waits on it (so the stack's resolving object is the one asking).</summary>
    public Action<PromptDto>? Observe { get; set; }

    /// <summary>The answer to a yes/no ("you may") prompt; yes by default.</summary>
    public bool YesNoAnswer { get; set; } = true;

    /// <summary>The answer to an X prompt; null answers 1 (within the prompt's range).</summary>
    public int? XAnswer { get; set; }

    /// <summary>The X given to the most recent <c>Cast(..., x:)</c>, if any.</summary>
    private int? CastX { get; set; }

    /// <summary>The mode (by printed index) a "choose one" prompt answers;
    /// null answers the first choosable mode.</summary>
    public int? ModeAnswer { get; set; }

    /// <summary>A surveil puts every card it looks at into the graveyard
    /// (default: back on top).</summary>
    public bool SurveilToGraveyard { get; set; }

    /// <summary>Alice's attackers when she is asked to declare them.</summary>
    public List<Guid> Attack { get; } = new();

    /// <summary>Bob's attackers and what each attacks (a player or a planeswalker id,
    /// read when attackers are declared).</summary>
    public List<(Guid Attacker, Func<Guid> Defender)> BobAttacks { get; } = new();

    /// <summary>The steps any prompt was seen in, and whether Bob had a turn:
    /// a check that depends on a later step can tell it was reached.</summary>
    public HashSet<StepStateType> StepsSeen { get; } = new();
    public bool BobHadATurn { get; private set; }

    /// <summary>A seat's answer to a mana prompt (a <see cref="ChooseManaCommand"/>,
    /// or a <see cref="CancelCastCommand"/> to cancel); null uses auto-pay (no
    /// sources). After a refused mana answer the table answers auto-pay.</summary>
    public Func<PromptDto, GameCommand?>? ManaAnswer { get; set; }

    /// <summary>The answer to a mana prompt whose first answer was refused
    /// (the prompt stays open); null falls back to auto-pay.</summary>
    public Func<PromptDto, GameCommand?>? ManaAnswerAfterRefusal { get; set; }

    /// <summary>
    /// Put a card built outside the deck path (a factory-built card) on
    /// <paramref name="p"/>'s battlefield, as a permanent the position starts with.
    /// </summary>
    public void PlaceBuilt(Player p, ICard card)
    {
        StartingPosition.Put(Facade, p, card, ZoneType.Battlefield);
    }

    private readonly HashSet<Guid> _placedHand = new();
    private readonly HashSet<Guid> _tidied = new();

    private readonly HashSet<(Guid, int)> _announced = new();

    /// <summary>#3888 — every zone change is announced exactly once: a card
    /// announced twice for the same zone change is a problem in every game
    /// the table plays (a doubled "dies" or "put into a graveyard" trigger).</summary>
    private LiveTable(GameFacade facade)
    {
        Facade = facade;
        Majik.TestSupport.ModalProofReplay.Observe(facade.Game);
        Majik.TestSupport.ReturnsBeforeActions.Observe(facade.Game, finding =>
        {
            lock (Problems) Problems.Add(finding);
        });
        facade.EventBus.Subscribe<Majik.Core.Events.CardMovedEvent>(e =>
        {
            if (e.Card is not Card moved) return;
            lock (_announced)
            {
                if (!_announced.Add((moved.InstanceId, moved.ZoneChangeCount)))
                    Problems.Add($"{moved.Name}'s move {e.FromZone} -> {e.ToZone} was announced twice");
            }
        });
        // CR 732.1 — a reversed cast never happened: the same move may be
        // announced again.
        facade.EventBus.Subscribe<Majik.Core.Domain.DomainEvents.CastReversedEvent>(e =>
        {
            TakenBack(e.Card);
        });
        facade.Zones.MoveTakenBack += TakenBack;
        void TakenBack(ICard back)
        {
            if (back is not Card card) return;
            lock (_announced) _announced.RemoveWhere(a => a.Item1 == card.InstanceId && a.Item2 > card.ZoneChangeCount);
        }
        facade.Zones.ZoneChangedOutsideCommit += (card, from, to) =>
        {
            lock (Problems)
            {
                if (UnfunnelledDestinations.Contains(to)) UnannouncedChanges.Add($"{card.Name}: {from} -> {to}");
                else if (FunnelledDestinations.Contains(to))
                    Problems.Add($"{card.Name}'s move {from} -> {to} was made outside the zone service: not replaced, not announced (#3929)");
            }
        };
        facade.Zones.ChoiceReplacementSkipped += (card, replacement) =>
        {
            lock (Problems) ChoiceSkips.Add($"{card.Name}: {replacement.GetType().Name}");
        };
        // #3991 — all damage goes through the one damage funnel, with a source.
        facade.EventBus.Subscribe<Majik.Core.Effects.DamageWithoutSourceEvent>(e =>
        {
            lock (Problems) Problems.Add($"{e.Amount} damage to {Describe(e.Target)} had no source");
        });
        facade.EventBus.Subscribe<Majik.Core.Effects.DamageOutsideFunnelEvent>(e =>
        {
            lock (Problems) Problems.Add($"{e.Amount} damage to {Describe(e.Target)} went around the damage funnel");
        });
    }

    private static string Describe(object o) => o switch
    {
        ICard c => c.Name,
        Player p => p.Name,
        _ => o.ToString() ?? "?",
    };

    /// <summary>#3929 — destinations every move into which goes through the
    /// zone service in a live game (library: #3933).</summary>
    public static readonly IReadOnlySet<ZoneType> FunnelledDestinations =
        new HashSet<ZoneType> { ZoneType.Graveyard, ZoneType.Exile, ZoneType.Battlefield, ZoneType.Library };

    /// <summary>Destinations not yet funnelled (hand #3932):
    /// their unannounced moves are recorded in <see cref="UnannouncedChanges"/>,
    /// not failed. Shrink-only. Stack and command moves are not zone-service
    /// moves (a cast is announced as a cast).</summary>
    public static readonly IReadOnlySet<ZoneType> UnfunnelledDestinations =
        new HashSet<ZoneType> { ZoneType.Hand };

    /// <summary>Replacements that needed a choice and met a direct add, so
    /// were not applied (#3929; see <c>ZoneService.CommitDirectMove</c>).</summary>
    public List<string> ChoiceSkips { get; } = new();

    /// <summary>Unannounced moves into a destination not yet funnelled.</summary>
    public List<string> UnannouncedChanges { get; } = new();

    /// <summary>
    /// The opening hand is drawn on top of the placed hand. At a seat's first
    /// priority prompt the drawn cards go back to the bottom of its library,
    /// so the hand is exactly the cards the test placed.
    /// </summary>
    private void Tidy(Player p)
    {
        if (!_tidied.Add(p.Id)) return;
        foreach (var c in p.Zones.Hand.GetCards().Where(c => !_placedHand.Contains(c.InstanceId)).ToList())
        {
            p.Zones.Hand.RemoveCard(c);
            StartingPosition.Put(Facade, p, c, ZoneType.Library);
        }
    }

    public static LiveTable Create(Seat alice, Seat bob) => Create([alice, bob]);

    internal static LiveTable Create(ICardRepository cardRepo, Seat alice, Seat bob) => Create([alice, bob], cardRepo);

    /// <summary>#5298 — a three-seat game (Alice, Bob, Carol): the third seat is
    /// answered like Bob (plain answers; <see cref="Carol"/> for its player).</summary>
    public static LiveTable Create(Seat alice, Seat bob, Seat carol) => Create([alice, bob, carol]);

    public static LiveTable Create(Seat alice, Seat bob, Seat carol, Seat dan) => Create([alice, bob, carol, dan]);

    private static LiveTable Create(Seat[] seats, ICardRepository? cardRepo = null)
    {
        var cards = cardRepo ?? Repo;
        List<ICard> Deck(Seat s) =>
            Enumerable.Range(0, s.Wastes).Select(_ => Shell("Wastes", cards))
                .Concat((s.Hand ?? []).Concat(s.Battlefield ?? []).Concat(s.Graveyard ?? []).Concat(s.Library ?? [])
                    .Select(name => Shell(name, cards)))
                .ToList();
        string[] names = ["Alice", "Bob", "Carol", "Dan"];
        var facade = GameFacade.Create(new Majik.Core.Game.GameSetup(
            seats.Select((s, i) => new Majik.Core.Game.SeatSetup(names[i], Deck(s))).ToList(),
            cards,
            new Majik.Core.Game.GameOptions { Observers = LayerMatrix.LayerShadows.ForNewGame() }));
        var t = new LiveTable(facade);
        for (var i = 0; i < seats.Length; i++) t.Place(facade.Seats[i], seats[i]);
        return t;
    }

    /// <summary>
    /// A two-seat Commander game (CR 903): each seat's commander starts in its
    /// command zone, the rest as <see cref="Create(Seat, Seat)"/> places it.
    /// </summary>
    public static LiveTable CreateCommander(Seat alice, string aliceCommander, Seat bob, string bobCommander)
    {
        Majik.Core.Game.SeatSetup Setup(string name, Seat s, string commanderName)
        {
            var commander = Shell(commanderName);
            ICard[] deck =
            [
                commander,
                .. Enumerable.Range(0, s.Wastes).Select(_ => Shell("Wastes")),
                .. (s.Hand ?? []).Concat(s.Battlefield ?? []).Concat(s.Graveyard ?? []).Concat(s.Library ?? []).Select(Shell),
            ];
            return new Majik.Core.Game.SeatSetup(name, deck) { Commanders = [commander] };
        }

        var facade = GameFacade.Create(new Majik.Core.Game.GameSetup(
            [Setup("Alice", alice, aliceCommander), Setup("Bob", bob, bobCommander)],
            Repo,
            new Majik.Core.Game.GameOptions
            {
                Format = Majik.Core.Rules.GameFormat.Commander,
                Observers = LayerMatrix.LayerShadows.ForNewGame(),
            }));
        var t = new LiveTable(facade);
        t.Place(facade.Alice, alice);
        t.Place(facade.Bob, bob);
        return t;
    }

    /// <summary>Starts <paramref name="card"/> in <paramref name="p"/>'s hand
    /// (a card that begins elsewhere, such as a commander), kept there like a
    /// hand card the seat names.</summary>
    public void StartInHand(Player p, ICard card)
    {
        Facade.Place(p, card, ZoneType.Hand);
        _placedHand.Add(card.InstanceId);
    }

    private static ICard Shell(string name, ICardRepository cards) => DeckCardShellBuilder.Build(cards.GetByName(name)
        ?? throw new InvalidOperationException($"not in the card data: {name}"));

    private static ICard Shell(string name) => Shell(name, Repo);

    private void Place(Player p, Seat s)
    {
        ICard Take(string name)
        {
            // A deck may name a reprint (Assaultron Invader); the card is built
            // under the canonical name the alias resolves to.
            var built = p.Zones.Library.GetCards().First(c => IsNamed(c, name));
            p.Zones.Library.RemoveCard(built);
            return built;
        }
        foreach (var name in s.Hand ?? [])
        {
            var c = Take(name);
            _placedHand.Add(c.InstanceId);
            StartingPosition.Put(Facade, p, c, ZoneType.Hand);
        }
        foreach (var name in s.Graveyard ?? []) StartingPosition.Put(Facade, p, Take(name), ZoneType.Graveyard);
        // Placed, not entered: the permanents a position starts with.
        foreach (var name in s.Battlefield ?? []) StartingPosition.Put(Facade, p, Take(name), ZoneType.Battlefield);
    }

    /// <summary>The card named <paramref name="name"/> in the zone; a split card
    /// is found by its combined name ("Wear // Tear", CR 709.4a) or by the half
    /// it is built as ("Wear").</summary>
    public ICard In(Player p, ZoneType zone, string name) =>
        p.Zones.GetZone(zone).GetCards().First(c => IsNamed(c, name));

    private static bool IsNamed(ICard c, string name) =>
        c.Name == CardNameAliases.Resolve(name) || Majik.Core.Game.SplitCards.PrintedName(c) == CardNameAliases.Resolve(name)
        || (c as Card)?.PrintedDefinition?.Name == CardNameAliases.Resolve(name);

    public bool IsMain => Facade.CurrentPhase is StepStateType.PreCombatMain or StepStateType.PostCombatMain;
    public bool AliceTurn => Facade.ActivePlayerId == Alice.Id;
    public int StackCount => Facade.LiveStack.Count;

    /// <summary>
    /// Play until the game ends or <paramref name="maxTurns"/> turns pass.
    /// <paramref name="alice"/> / <paramref name="bob"/> are asked at every
    /// priority prompt of that seat and return a command, or null to pass.
    /// </summary>
    public async Task RunAsync(
        Func<PromptDto, GameCommand?> alice,
        Func<PromptDto, GameCommand?>? bob = null,
        int maxTurns = 1)
    {
        using var stop = new CancellationTokenSource();
        var unanswered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var sub = Facade.SubscribePrompts(p => _ = ReplyAsync(p));

        try
        {
            await Facade.StartFullGameAsync(firstPlayerSlot: 0, maxTurns: maxTurns, ct: stop.Token, rng: new GameRandom(Seed));
            var game = Facade.FullGameTask!;
            var finished = await Task.WhenAny(game, unanswered.Task, Task.Delay(HangGuard.Bound, stop.Token));
            if (finished == unanswered.Task)
                StopGame();
            else if (finished != game)
            {
                lock (Problems) Problems.Add("the game did not finish: it hung");
                StopGame();
                return;
            }
            await game;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) { lock (Problems) Problems.Add($"game faulted: {ex.GetBaseException().Message}"); }
        finally { stop.Cancel(); }

        void StopGame()
        {
            stop.Cancel();
            // Opening-hand and other event-driven decisions can have no run token.
            RemoteAgent.CloseAll(Facade.Seats.Select(seat => Facade.RemoteAgentOf(seat.Id)).ToList(), () => { });
        }

        async Task ReplyAsync(PromptDto p)
        {
            try
            {
                lock (Prompts) Prompts.Add(p);
                Observe?.Invoke(p);
                if (CancelPrompt?.Invoke(p) == true) return;
                var answer = Answer(p, alice, bob);
                if (answer is not null && await TrySubmitAsync(p, answer)) return;
                if (answer is not null)
                {
                    foreach (var retry in RecoveryAnswers(p, answer))
                        if (await TrySubmitAsync(p, retry)) return;
                }
            }
            catch (Exception ex)
            {
                lock (Problems) Problems.Add($"script threw: {ex.GetBaseException().Message}");
            }
            // The rejected answer is already visible in Problems. A script with
            // no accepted answer must end here instead of waiting on its own prompt.
            unanswered.TrySetResult();
        }

        async Task<bool> TrySubmitAsync(PromptDto p, GameCommand answer)
        {
            try
            {
                await Facade.SubmitAsync(answer with { PlayerId = p.PlayerId });
                return true;
            }
            catch (Exception ex) when (Facade.FullGameTask is not { IsCompleted: true })
            {
                lock (Problems) Problems.Add($"{answer.GetType().Name} rejected: {ex.GetBaseException().Message}");
                return false;
            }
        }
    }

    private IEnumerable<GameCommand> RecoveryAnswers(PromptDto p, GameCommand rejected)
    {
        // A refusal leaves the same prompt open (CR 508.1 and 509.1 for combat).
        // Try the un-scripted answer on it, then back out if the prompt permits it.
        var scripted = rejected is ChooseManaCommand ? ManaAnswerAfterRefusal?.Invoke(p) : null;
        if (scripted is not null) yield return scripted;

        if (rejected is not (ChooseManaCommand { SourceInstanceIds.Count: 0, PhyrexianLifePips: null, Plan: null }
                or DeclareAttackersCommand { Attackers.Count: 0 }
                or DeclareBlockersCommand { Blockers.Count: 0 })
            && Answer(p, null, null, useScript: false) is { } plain
            && plain != rejected && plain != scripted)
            yield return plain;

        if (rejected is not CancelCastCommand && scripted is not CancelCastCommand
            && p.ExpectedKinds.Contains(nameof(CancelCastCommand)))
            yield return new CancelCastCommand();
    }

    private GameCommand? Answer(PromptDto p, Func<PromptDto, GameCommand?>? alice,
        Func<PromptDto, GameCommand?>? bob, bool useScript = true)
    {
        var isAlice = p.PlayerId == Alice.Id;
        var me = Facade.Seats.First(s => s.Id == p.PlayerId);
        var them = isAlice ? Bob : Alice;
        bool Expects(string kind) => p.ExpectedKinds.Contains(kind);

        StepsSeen.Add(Facade.CurrentPhase);
        if (useScript && Expects(nameof(CancelCastCommand)) && CancelAt?.Invoke(p) == true) return new CancelCastCommand();
        if (Facade.ActivePlayerId == Bob.Id) BobHadATurn = true;
        if (Expects(nameof(MulliganCommand))) return new MulliganCommand(Keep: true);
        if (Expects(nameof(PassPriorityCommand)))
        {
            if (useScript) Tidy(me);
            var scripted = (isAlice ? alice?.Invoke(p) : bob?.Invoke(p)) ?? new PassPriorityCommand();
            // The X a test gave to Cast(..., x:) answers the cast's ChooseX prompt.
            if (scripted is CastSpellCommand cast) CastX = cast.XValue;
            return scripted;
        }
        if (Expects(nameof(ChooseTargetsCommand)))
        {
            if (useScript && TargetAnswer?.Invoke(p) is { } targeted) return targeted;
            if (useScript && DeclineTargets) return new ChooseTargetsCommand(Array.Empty<Guid>());
            var ids = (p.Candidates ?? Array.Empty<CardSnapshotDto>()).Select(c => c.InstanceId)
                .Concat((p.PlayerCandidates ?? Array.Empty<PlayerCandidateDto>()).Select(c => c.Id))
                .Concat((p.StackCandidates ?? Array.Empty<StackCandidateDto>()).Select(c => c.Id)).ToList();
            if (useScript && TargetOrder.TryPeek(out var next) && ids.Contains(next))
                return new ChooseTargetsCommand(new[] { TargetOrder.Dequeue() });
            Guid? pick = PreferTargets.FirstOrDefault(ids.Contains) is var pref && pref != Guid.Empty ? pref
                : p.PlayerCandidates?.FirstOrDefault(c => c.Id == them.Id)?.Id
                ?? ids.Cast<Guid?>().FirstOrDefault();
            // CR 601.2c — "two target permanents" is answered with two.
            return new ChooseTargetsCommand(pick is { } id
                ? ids.Where(other => other != id).OrderByDescending(PreferTargets.Contains)
                    .Take(Math.Max(0, (p.TargetsView?.MinTargets ?? 1) - 1)).Prepend(id).ToArray()
                : Array.Empty<Guid>());
        }
        if (Expects(nameof(ChooseManaCommand)))
            return (useScript ? ManaAnswer?.Invoke(p) : null) ?? new ChooseManaCommand(Array.Empty<Guid>());
        if (Expects(nameof(ChooseXCommand)))
        {
            var defaultX = Math.Clamp(1, p.MinX ?? 0, p.MaxX ?? 1);
            if (!useScript) return new ChooseXCommand(defaultX);
            // The X the test passed to Cast(..., x:) is the X chosen; a different
            // XAnswer is a test that says two things, so it fails loudly. Neither
            // given: 1, within the prompt's range.
            if (CastX is { } castX && XAnswer is { } answer && castX != answer)
                lock (Problems) Problems.Add($"test gave X={castX} to Cast and XAnswer={answer}: they disagree");
            return new ChooseXCommand(CastX ?? XAnswer ?? defaultX);
        }
        if (Expects(nameof(ChooseModeCommand)))
            return new ChooseModeCommand((useScript ? ModeAnswer : null) ?? p.ModeOptions?.FirstOrDefault(m => m.IsChoosable)?.Index ?? 0);
        if (Expects(nameof(ChooseYesNoCommand))) return new ChooseYesNoCommand(YesNoAnswer);
        if (Expects(nameof(ChoiceCommand)))
        {
            if (useScript && ChoiceAnswer?.Invoke(p) is { } scripted) return scripted;
            var view = p.ChoiceView!;
            if (view.Kind == "YesNo") return new ChoiceCommand(view.Kind, Array.Empty<Guid>(), YesNo: YesNoAnswer);
            var options = p.ChoiceOptions?.Select(o => (o.Id, o.Label)).ToList()
                ?? (p.Candidates ?? Array.Empty<CardSnapshotDto>()).Select(c => (c.InstanceId, c.Name)).ToList();
            var ordered = options
                .OrderBy(o => PreferTargets.Contains(o.Item1) ? 0 : 1)
                .ThenBy(o => PreferNames.FindIndex(n => string.Equals(n, o.Item2, StringComparison.OrdinalIgnoreCase)) is var i and >= 0 ? i : int.MaxValue)
                .Select(o => o.Item1).ToList();
            var n = Math.Min(view.Max, Math.Max(view.Min, ChoiceTake ?? 1));
            return new ChoiceCommand(view.Kind, ordered.Take(n).ToList());
        }
        if (Expects(nameof(ChooseLibraryPickCommand)))
            return new ChooseLibraryPickCommand((p.Candidates ?? p.LibraryView ?? Array.Empty<CardSnapshotDto>())
                .OrderBy(c => PreferTargets.Contains(c.InstanceId) ? 0 : 1).FirstOrDefault()?.InstanceId);
        if (Expects(nameof(ChooseCardNameCommand)))
        {
            // #3983 — the first preferred name the prompt allows, else a name the seat has seen, else any card.
            var view = p.CardNameView!;
            return new ChooseCardNameCommand(
                PreferNames.FirstOrDefault(n => Majik.Core.CardData.CardNameChoice.IsNameable(n, view.NonlandOnly))
                ?? view.Suggested.FirstOrDefault() ?? "Lightning Bolt");
        }
        if (useScript && Expects(nameof(ChooseFromRevealedCommand)) && RevealAnswer?.Invoke(p) is { } revealAnswer) return revealAnswer;
        if (Expects(nameof(ChooseFromRevealedCommand)))
            return new ChooseFromRevealedCommand(p.RevealView?.EligibleInstanceIds.FirstOrDefault() is { } rid && rid != Guid.Empty ? rid : null);
        if (Expects(nameof(ChooseScryCommand)))
            return new ChooseScryCommand(Array.Empty<Guid>(), (p.ScryView ?? Array.Empty<CardSnapshotDto>()).Select(c => c.InstanceId).ToList());
        if (Expects(nameof(ChooseSurveilCommand)))
        {
            var looked = (p.SurveilView ?? Array.Empty<CardSnapshotDto>()).Select(c => c.InstanceId).ToList();
            return SurveilToGraveyard
                ? new ChooseSurveilCommand(looked, Array.Empty<Guid>())
                : new ChooseSurveilCommand(Array.Empty<Guid>(), looked);
        }
        if (Expects(nameof(ChooseCardsToBottomCommand)))
            return new ChooseCardsToBottomCommand(me.Zones.Hand.GetCards().Take(p.BottomCount ?? 0).Select(c => c.InstanceId).ToList());
        if (Expects(nameof(ChooseDamageDivisionCommand)))
        {
            if (useScript && DivisionAnswer?.Invoke(p) is { } divided) return divided;
            var view = p.DamageDivisionView!;
            // #4125 — a combat division: take the engine's suggested default.
            if (view.Combat)
            {
                if (useScript) lock (Problems) CombatDivisions.Add(p);
                return new ChooseDamageDivisionCommand(view.Targets
                    .Select(t => new DamageDivisionAllocationDto(t.TargetId, t.SuggestedAmount ?? 0)).ToList());
            }
            return new ChooseDamageDivisionCommand(view.Targets.Select((t, i) =>
                new DamageDivisionAllocationDto(t.TargetId, i == 0 ? view.TotalDamage - (view.Targets.Count - 1) : 1)).ToList());
        }
        if (useScript && Expects(nameof(OrderTriggersCommand)) && OrderAnswer?.Invoke(p) is { } ordering) return ordering;
        if (Expects(nameof(OrderTriggersCommand)))
            return new OrderTriggersCommand(p.TriggerOptions!.Select(t => t.TriggerId).ToList());
        if (Expects(nameof(DeclareAttackersCommand)))
        {
            if (!useScript) return new DeclareAttackersCommand([]);
            if (AttackAnswer?.Invoke(p) is { } planned) return planned;
            return new DeclareAttackersCommand(isAlice
                ? Attack.Select(id => new AttackerDeclarationDto(id, them.Id)).ToList()
                : BobAttacks.Select(a => new AttackerDeclarationDto(a.Attacker, a.Defender())).ToList());
        }
        if (Expects(nameof(DeclareBlockersCommand)))
            return new DeclareBlockersCommand(!useScript ? [] : Blocks
                .Where(b => me.Zones.Battlefield.GetCards().Any(c => c.InstanceId == b.Blocker))
                .Select(b => new BlockerDeclarationDto(b.Blocker, b.Attacker)).ToList());
        lock (Problems) Problems.Add("a prompt the table cannot answer: " + string.Join("/", p.ExpectedKinds));
        return null;
    }

    /// <summary>A script that sends each command once, in order, at Alice's
    /// priority prompts in her first main phase with an empty stack.</summary>
    public Func<PromptDto, GameCommand?> InMain(params Func<GameCommand?>[] steps)
    {
        var next = 0;
        return p =>
        {
            if (next >= steps.Length || !AliceTurn || !IsMain || StackCount > 0) return null;
            return steps[next++]();
        };
    }

    /// <summary>#4125 — a script that sends each command once, in order, at
    /// Alice's priority prompts in <paramref name="step"/> of her turn with
    /// an empty stack (e.g. the declare-blockers step, after blocks).</summary>
    public Func<PromptDto, GameCommand?> InStep(StepStateType step, params Func<GameCommand?>[] steps)
    {
        var next = 0;
        return p =>
        {
            if (next >= steps.Length || !AliceTurn || Facade.CurrentPhase != step || StackCount > 0
                || !p.ExpectedKinds.Contains(nameof(PassPriorityCommand))) return null;
            return steps[next++]();
        };
    }

    public static CastSpellCommand Cast(ICard card, int? x = null) => new(card.InstanceId, Array.Empty<Guid>(), x, null);
}
