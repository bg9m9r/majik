using Majik.Core.Cards;
using Majik.Core.Decisions;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Services;

/// <summary>Choices and payments prepared for one simultaneous move (CR 101.4, 614.12b).</summary>
/// <param name="given">The answers of this event's choosers, kept while the board it enters changes.</param>
internal sealed class EntryBatch(EntryAnswers given)
{
    private readonly List<(Player Chooser, string Label)> _publicAnswers = [];
    private readonly Dictionary<Player, int> _reservedLife = [];
    private readonly List<(Player Player, Action Commit)> _payments = [];

    private EntryAnswers Given => given;

    // CR 614.5, 616.1. A completed one-shot step has changed this event, even if an
    // unrelated entry later loses its chooser. Resume from that step on a retry.
    internal sealed record ReplacementResult(object? Event, IReadOnlyList<object> Applied, Action<EntryBatch>? Replay,
        Action? RestoreCopy, bool Prohibited);

    // A checkpoint includes the earlier steps of the same replacement chain. Their
    // contributions and deferred payments must survive along with the modified intent.
    internal void RejoinMoves() => Given.RejoinMoves?.Invoke();

    internal sealed class ReplacementChain(EntryBatch batch, object intent, ReplacementResult? earlier) : IDisposable
    {
        private readonly ReplacementChain? _parent = batch.Recording;
        private Action<EntryBatch>? _replay = earlier?.Replay;
        private Action? _retain;

        // A contributed entrant can itself receive a one-shot replacement. Keep the
        // original entrant and its identity across retries of the enclosing event.
        public bool HasContributions => _retain is not null;

        public void Record(Action<EntryBatch> replay)
        {
            _replay += replay;
            _parent?.Record(replay);
        }

        // A completed replacement added this move to the event. It stands even if
        // the original card belongs to a player who leaves before the retry.
        public void RecordMove(Action rejoin, Action? retain = null)
        {
            bool saved = false;
            void Keep()
            {
                if (saved) return;
                saved = true;
                retain?.Invoke();
                batch.Given.RejoinMoves += rejoin;
            }
            for (var chain = this; chain is not null; chain = chain._parent)
                chain._retain += Keep;
        }

        public void Save(object? result, IReadOnlyList<object> history, object tag, bool prohibited)
        {
            _retain?.Invoke();
            _retain = null;
            batch.Given.Replacements ??= [];
            var restore = result is Effects.ZoneMoveIntent { ToZone: ZoneType.Battlefield, Card: Permanent entrant }
                ? Effects.CopyGifts.RestoreEntryOnRetry(entrant) : null;
            batch.Given.Replacements[intent] = new(result, [.. history, tag], _replay, restore, prohibited);
        }

        public void Dispose() => batch.Recording = _parent;
    }

    internal ReplacementChain? Recording { get; private set; }

    internal ReplacementResult? Resume(object intent)
    {
        var saved = Given.Replacements?.GetValueOrDefault(intent);
        saved?.RestoreCopy?.Invoke();
        saved?.Replay?.Invoke(this);
        return saved;
    }

    internal ReplacementChain StartChain(object intent, ReplacementResult? earlier) =>
        Recording = new ReplacementChain(this, intent, earlier);

    public static IDecisions ForDecision(EntryBatch? batch, IDecisions decisions, ICard entrant) =>
        new DuringPreparation(batch, decisions, entrant);

    public bool CanPayLife(Player player, int amount) =>
        Rules.LifePayment.CanPay(player, amount + _reservedLife.GetValueOrDefault(player));

    public void ReserveLife(Player player, int amount)
    {
        _reservedLife[player] = _reservedLife.GetValueOrDefault(player) + amount;
        _payments.Add((player, () => Primitives.Fx.PayLife(player, amount)));
        Recording?.Record(batch => batch.ReserveLife(player, amount));
    }

    public void Defer(Player player, Action commit)
    {
        _payments.Add((player, commit));
        Recording?.Record(batch => batch.Defer(player, commit));
    }

    public async ValueTask ApplyPaymentsAsync(CancellationToken ct)
    {
        foreach (var (player, commit) in _payments)
        {
            ct.ThrowIfCancellationRequested();
            if (player.HasLost) continue;
            commit();
            if (player.Game is { } game)
                await game.Services.Triggers.DrainReturnsAsync(ct: ct).ConfigureAwait(false);
        }
    }

    private sealed class DuringPreparation(EntryBatch? batch, IDecisions decisions, ICard entrant) : IDecisions
    {
        public bool IsSeated(Player player) => decisions.IsSeated(player);

        public async Task<TAnswer> Ask<TAnswer>(Decision<TAnswer> decision, CancellationToken ct = default)
        {
            var chooser = decision.For;
            var earlier = batch?._publicAnswers.Where(answer => !ReferenceEquals(answer.Chooser, chooser)
                && !answer.Chooser.HasLost).Select(answer => answer.Label).ToArray() ?? [];
            var offered = decision with
            {
                Context = decision.Context with
                {
                    Entering = entrant,
                    View = decision.Context.View?.AsSeenBy(chooser),
                    EarlierEntryChoices = earlier.Length == 0 ? null : $"Earlier choices: {string.Join("; ", earlier)}",
                },
            };
            if (offered is DeclarativeChoice declared)
                offered = (Decision<TAnswer>)(Decision)(declared with
                {
                    Request = declared.Request with { Description = offered.Context.Prompt },
                });
            // A choice already made for this event stands while it is still legal.
            if (batch is null || !batch.Given.TryKeep(decision, entrant, out var response))
            {
                response = await AskUntilConcessionAsync(offered, ct).ConfigureAwait(false);
                batch?.Given.Note(decision, entrant, response);
            }
            if (batch is not null && PublicAnswer(decision, response) is { } label)
            {
                var answer = (chooser, $"{chooser.Name} {label}");
                batch._publicAnswers.Add(answer);
                batch.Recording?.Record(retry => retry._publicAnswers.Add(answer));
            }
            return response;
        }

        private async Task<T> AskUntilConcessionAsync<T>(Decision<T> decision, CancellationToken ct)
        {
            if (decision.For.Game is not { } game)
                return await decisions.Ask(decision, ct).ConfigureAwait(false);
            var point = game.Checkpoint(Game.DepartureBoundary.Entry);
            var concession = game.WaitForEntryConcession();
            using var answerToken = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (!concession.IsCompleted)
            {
                var answer = decisions.Ask(decision, answerToken.Token);
                if (!answer.IsCompleted) await Task.WhenAny(answer, concession).ConfigureAwait(false);
                point = game.Checkpoint(Game.DepartureBoundary.Entry);
                if (!concession.IsCompleted) return await answer.ConfigureAwait(false);

                // Close the obsolete prompt before the departure can open another one.
                answerToken.Cancel();
                try { await answer.ConfigureAwait(false); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
                catch (UnansweredEntryDecisionException) { }
            }
            ct.ThrowIfCancellationRequested();
            await game.Services.Zones.TakeUpEntryConcessionsAsync(game, point, ct).ConfigureAwait(false);
            throw new EntryBoardChanged();
        }

        // Rule 101.4b. A later chooser knows every public choice made before: what was
        // chosen for a public object, and an action everybody sees (life paid, a card
        // revealed) also for an object whose identity is still hidden (101.4a).
        private string? PublicAnswer(Decision decision, object? response)
        {
            if (PublicAction(decision, response) is { } action)
                return $"chose {action} for {(IsPublic(entrant) ? entrant.Name : "a hidden card")}";
            if (!IsPublic(entrant)) return null;
            return Chosen(decision, response) is { } label ? $"chose {label} for {entrant.Name}" : null;
        }

        private string Public(string prompt) => IsPublic(entrant) ? prompt : prompt.Replace(entrant.Name, "it");

        private string? PublicAction(Decision decision, object? response) => (decision, response) switch
        {
            (YesNo { Offer: not null } or YesNo { Context.Reason: DecisionReason.AsEnters or DecisionReason.PayCost }, bool yes) =>
                $"{(yes ? "yes" : "no")} to \"{Public(decision.Context.Prompt)}\"",
            (ChooseOne<ICard> { Context.Reason: DecisionReason.RevealFromHand }, ICard card) => $"to reveal {card.Name}",
            (ChooseOne<ICard> { Context.Reason: DecisionReason.RevealFromHand }, null) => "not to reveal a card",
            _ => null,
        };

        private static string? Chosen(Decision decision, object? response) => (decision, response) switch
        {
            (ChooseOne<ICard> pick, ICard card)
                when pick.Context.Reason == DecisionReason.FromPile && IsPublic(card) => card.Name,
            (ChooseOne<ICard> pick, null) when pick.Context.Reason == DecisionReason.FromPile
                && pick.Options.All(IsPublic) => "no card",
            (YesNo, bool yes) => $"{(yes ? "yes" : "no")} to \"{decision.Context.Prompt}\"",
            (ChooseOne<Player>, Player player) => player.Name,
            (ChooseOption options, IReadOnlyList<int> indexes) => string.Join(", ", indexes.Select(index => options.Options[index])),
            (ChooseNumber, int number) => number.ToString(System.Globalization.CultureInfo.InvariantCulture),
            (ChooseName, string name) => name,
            (ChooseOne<Majik.Core.ValueObjects.ManaColor>, Majik.Core.ValueObjects.ManaColor color) => color.ToString(),
            (DeclarativeChoice, IReadOnlyList<object> { Count: 1 } picks) =>
                picks[0] is Effects.CreatureTypeOption or int ? picks[0].ToString() : null,
            _ => null,
        };

        private static bool IsPublic(ICard card) =>
            (card.Zone is ZoneType.Battlefield or ZoneType.Graveyard or ZoneType.Stack or ZoneType.Command or ZoneType.Exile)
            && card is not Card { IsExiledFaceDown: true } and not Permanent { IsFaceDown: true };
    }
}

/// <summary>
/// The answers given while one event is being prepared. Nothing prepared is final
/// until the event commits: when a player leaves during a question, every entry of the
/// event is prepared again against the new board, an answer that is still legal there is
/// taken again and only the others are asked (CR 614.12, 800.4).
/// </summary>
internal sealed class EntryAnswers
{
    private sealed record Given(Player Chooser, ICard Entrant, Type Kind, DecisionReason Reason, string? Source,
        object? Answer, IReadOnlyList<string>? Options);

    internal Action? RejoinMoves { get; set; }
    internal Dictionary<object, EntryBatch.ReplacementResult>? Replacements { get; set; }

    private List<Given> _earlier = [];
    private List<Given> _given = [];

    /// <summary>The event is prepared again: its answers so far are offered first.</summary>
    public void PrepareAgain()
    {
        _given.AddRange(_earlier);
        _earlier = _given;
        _given = [];
    }

    public void Note(Decision decision, ICard entrant, object? answer) =>
        _given.Add(new(decision.For, entrant, decision.GetType(), decision.Context.Reason, decision.Context.SourceName,
            answer, (decision as ChooseOption)?.Options));

    public bool TryKeep<T>(Decision<T> decision, ICard entrant, out T answer)
    {
        answer = default!;
        var index = _earlier.FindIndex(given => ReferenceEquals(given.Chooser, decision.For)
            && ReferenceEquals(given.Entrant, entrant) && given.Kind == decision.GetType()
            && given.Reason == decision.Context.Reason && given.Source == decision.Context.SourceName);
        if (index < 0) return false;
        var kept = _earlier[index];
        _earlier.RemoveAt(index);
        // An option is the thing it names, not its place in a list that may have changed.
        var value = kept.Options is { } before && (Decision)decision is ChooseOption now
            ? ((IReadOnlyList<int>)kept.Answer!).Select(i => now.Options.ToList().IndexOf(before[i])).ToList()
            : kept.Answer;
        if (value is not T && value is not null || !decision.Check((T)value!).IsLegal) return false;
        answer = (T)value!;
        _given.Add(kept with { Answer = value, Options = (decision as ChooseOption)?.Options });
        return true;
    }
}

internal sealed class EntryBoardChanged : Exception;
