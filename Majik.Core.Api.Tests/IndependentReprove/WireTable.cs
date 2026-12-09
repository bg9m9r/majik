using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Random;
using Majik.Core.Rules;
using Majik.Core.Zones;
using Majik.TestSupport;

namespace Majik.Core.Api.Tests.IndependentReprove;

/// <summary>One seat's starting position at a <see cref="WireTable"/>: its
/// commander (CR 903.3) and where that card starts, and the other cards the
/// position starts with. Every card is built from a deck shell by
/// <see cref="GameFacade.Create(GameSetup)"/>, as a real game builds it.</summary>
internal sealed record WireSeat(
    string Commander,
    ZoneType CommanderStarts = ZoneType.Command,
    string[]? Hand = null,
    string[]? Battlefield = null,
    int Wastes = 20,
    string[]? Graveyard = null,
    string? SecondCommander = null);

/// <summary>
/// A Commander game of two to five seats (CR 903) played through the wire
/// only, for the probes of Majik-Gaming/majik#4771: every seat is a remote
/// seat, and the table knows the game as a client does. It reads
/// <see cref="GameFacade.GetStateFor"/> snapshots and prompts, and answers
/// with commands. Nothing here names a seat: a seat is its index in
/// <see cref="GameStateDto.Players"/>.
/// <para>
/// The script decides what a seat does at its priority prompts, its attacks,
/// its blocks and its yes/no answers. Every other prompt gets a plain answer: keep the
/// hand, pay automatically, triggers in the listed order.
/// </para>
/// </summary>
internal sealed class WireTable : IDisposable
{
    private static readonly ICardRepository Repo = new EmbeddedCardRepository();

    private readonly HashSet<Guid> _placedHand = new();
    private readonly HashSet<Guid> _tidied = new();

    public GameFacade Facade { get; }

    /// <summary>The player ids in seat order.</summary>
    public IReadOnlyList<Guid> Ids { get; }

    /// <summary>Every prompt, in the order the engine sent them.</summary>
    public List<PromptDto> Prompts { get; } = new();

    /// <summary>What went wrong: a refused command, a prompt with no answer,
    /// a fault. A probe tolerates none.</summary>
    public List<string> Problems { get; } = new();

    /// <summary>What a seat does at a priority prompt; null passes.</summary>
    public Func<int, PromptDto, GameCommand?> Act { get; set; } = (_, _) => null;

    /// <summary>A seat's attack declaration; null declares no attackers.</summary>
    public Func<int, PromptDto, IReadOnlyList<AttackerDeclarationDto>?> Attack { get; set; } = (_, _) => null;

    /// <summary>A seat's block declaration; null declares no blockers.</summary>
    public Func<int, PromptDto, IReadOnlyList<BlockerDeclarationDto>?> Block { get; set; } = (_, _) => null;

    /// <summary>A seat's answer to a yes/no prompt. A probe that expects one
    /// sets it: the default records a problem and answers no.</summary>
    public Func<int, PromptDto, bool>? YesNo { get; set; }

    /// <summary>A seat's answer to a mana payment prompt; null pays automatically.</summary>
    public Func<int, PromptDto, GameCommand?> Pay { get; set; } = (_, _) => null;

    /// <summary>A seat's X at an X prompt. A probe that expects one sets it.</summary>
    public Func<int, PromptDto, int>? ChooseX { get; set; }

    /// <summary>Ids chosen first at a targets prompt that offers them.</summary>
    public List<Guid> PreferTargets { get; } = new();

    private WireTable(GameFacade facade)
    {
        Facade = facade;
        Ids = facade.Seats.Select(p => p.Id).ToList();
    }

    public static WireTable Commander(params WireSeat[] seats)
    {
        var setups = seats.Select((seat, i) =>
        {
            ICard[] commanders = seat.SecondCommander is { } second
                ? [Shell(seat.Commander), Shell(second)]
                : [Shell(seat.Commander)];
            ICard[] deck =
            [
                .. commanders,
                .. Enumerable.Range(0, seat.Wastes).Select(_ => Shell("Wastes")),
                .. (seat.Hand ?? []).Concat(seat.Battlefield ?? []).Concat(seat.Graveyard ?? []).Select(Shell),
            ];
            return new SeatSetup($"Seat {i + 1}", deck) { Commanders = commanders };
        }).ToList();

        var facade = GameFacade.Create(new GameSetup(setups, Repo, new GameOptions { Format = GameFormat.Commander }));
        var table = new WireTable(facade);
        for (var i = 0; i < seats.Length; i++) table.Place(facade.Seats[i], seats[i]);
        return table;
    }

    private static ICard Shell(string name) => DeckCardShellBuilder.Build(Repo.GetByName(name)
        ?? throw new InvalidOperationException($"not in the card data: {name}"));

    /// <summary>The starting position (<see cref="StartingPosition"/>): placed,
    /// not played. The game itself is played by commands only.</summary>
    private void Place(Player player, WireSeat seat)
    {
        ICard Take(string name)
        {
            var built = player.Zones.Library.GetCards().First(c => c.Name == CardNameAliases.Resolve(name));
            player.Zones.Library.RemoveCard(built);
            return built;
        }
        foreach (var name in seat.Hand ?? [])
            _placedHand.Add(StartingPosition.Put(Facade, player, Take(name), ZoneType.Hand).InstanceId);
        foreach (var name in seat.Battlefield ?? [])
            StartingPosition.Put(Facade, player, Take(name), ZoneType.Battlefield);
        foreach (var name in seat.Graveyard ?? [])
            StartingPosition.Put(Facade, player, Take(name), ZoneType.Graveyard);
        if (seat.CommanderStarts == ZoneType.Command) return;
        var commander = player.Zones.Command.GetCards().Single();
        StartingPosition.Put(Facade, player, commander, seat.CommanderStarts);
        if (seat.CommanderStarts == ZoneType.Hand) _placedHand.Add(commander.InstanceId);
    }

    /// <summary>The opening hand is drawn on top of the placed one. At a seat's
    /// first priority prompt the drawn cards go back to its library, so its
    /// hand is the cards the position names (as <see cref="LiveTable"/> does).</summary>
    private void Tidy(Player player)
    {
        if (!_tidied.Add(player.Id)) return;
        foreach (var card in player.Zones.Hand.GetCards().Where(c => !_placedHand.Contains(c.InstanceId)).ToList())
        {
            player.Zones.Hand.RemoveCard(card);
            StartingPosition.Put(Facade, player, card, ZoneType.Library);
        }
    }

    /// <summary>The game as the seat at <paramref name="viewer"/> sees it.</summary>
    public GameStateDto State(int viewer) => Facade.GetStateFor(Ids[viewer])!;

    /// <summary>The seat a prompt or a state's player id belongs to.</summary>
    public int SeatOf(Guid playerId) => Ids.ToList().IndexOf(playerId);

    /// <summary>Play until the game ends or <paramref name="maxTurns"/> turns pass.</summary>
    public async Task RunAsync(int maxTurns)
    {
        using var subscription = Facade.SubscribePrompts(prompt =>
        {
            lock (Prompts) Prompts.Add(prompt);
            GameCommand? answer;
            try { answer = Answer(prompt); }
            catch (Exception ex)
            {
                Problem($"the script threw: {ex.Message}");
                answer = prompt.ExpectedKinds.Contains(nameof(PassPriorityCommand)) ? new PassPriorityCommand() : null;
            }
            if (answer is null) return;
            var sent = answer with { PlayerId = prompt.PlayerId };
            _ = Facade.SubmitAsync(sent).ContinueWith(refused =>
            {
                Problem($"{sent.GetType().Name} refused: {refused.Exception!.GetBaseException().Message}");
                // A refused command leaves the prompt open: pass it.
                if (sent is not PassPriorityCommand && prompt.ExpectedKinds.Contains(nameof(PassPriorityCommand)))
                    _ = Facade.SubmitAsync(new PassPriorityCommand { PlayerId = prompt.PlayerId }).ContinueWith(_ => { });
            }, TaskContinuationOptions.OnlyOnFaulted);
        });

        await Facade.StartFullGameAsync(firstPlayerSlot: 0, maxTurns: maxTurns, rng: new GameRandom(1));
        var game = Facade.FullGameTask!;
        if (await Task.WhenAny(game, Task.Delay(HangGuard.Bound)) != game)
        {
            Problem("the game did not finish: it hung");
            return;
        }
        try { await game; }
        catch (Exception ex) { Problem($"the game faulted: {ex.GetBaseException().Message}"); }
    }

    private void Problem(string text)
    {
        lock (Problems) Problems.Add(text);
    }

    private GameCommand? Answer(PromptDto prompt)
    {
        var seat = SeatOf(prompt.PlayerId);
        bool Expects(string kind) => prompt.ExpectedKinds.Contains(kind);

        if (Expects(nameof(MulliganCommand))) return new MulliganCommand(Keep: true);
        if (Expects(nameof(PassPriorityCommand)))
        {
            Tidy(Facade.Seats[seat]);
            return Act(seat, prompt) ?? new PassPriorityCommand();
        }
        if (Expects(nameof(ChooseTargetsCommand)))
        {
            var offered = (prompt.Candidates ?? []).Select(c => c.InstanceId)
                .Concat((prompt.PlayerCandidates ?? []).Select(c => c.Id))
                .Concat((prompt.StackCandidates ?? []).Select(c => c.Id)).ToList();
            var pick = PreferTargets.Where(offered.Contains).Take(1).ToList();
            if (pick.Count == 0) Problem("a targets prompt offered none of the preferred targets");
            return new ChooseTargetsCommand(pick.Count > 0 ? pick : offered.Take(1).ToList());
        }
        if (Expects(nameof(ChooseManaCommand))) return Pay(seat, prompt) ?? new ChooseManaCommand(Array.Empty<Guid>());
        if (Expects(nameof(ChooseXCommand)) && ChooseX is not null) return new ChooseXCommand(ChooseX(seat, prompt));
        if (Expects(nameof(ChooseYesNoCommand)))
        {
            if (YesNo is null) Problem($"an unexpected yes/no prompt: {prompt.YesNoView?.Question}");
            return new ChooseYesNoCommand(YesNo?.Invoke(seat, prompt) ?? false);
        }
        if (Expects(nameof(DeclareAttackersCommand)))
            return new DeclareAttackersCommand(Attack(seat, prompt) ?? Array.Empty<AttackerDeclarationDto>());
        if (Expects(nameof(DeclareBlockersCommand)))
            return new DeclareBlockersCommand(Block(seat, prompt) ?? Array.Empty<BlockerDeclarationDto>());
        if (Expects(nameof(OrderTriggersCommand)))
            return new OrderTriggersCommand(prompt.TriggerOptions!.Select(t => t.TriggerId).ToList());
        Problem("a prompt the table cannot answer: " + string.Join("/", prompt.ExpectedKinds));
        return null;
    }

    public void Dispose() => Facade.Dispose();
}
