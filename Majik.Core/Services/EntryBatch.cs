using Majik.Core.Cards;
using Majik.Core.Decisions;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Services;

/// <summary>Choices and payments prepared for one simultaneous move (CR 101.4, 614.12b).</summary>
internal sealed class EntryBatch
{
    private readonly List<(Player Chooser, string Label)> _publicAnswers = [];
    private readonly Dictionary<Player, int> _reservedLife = [];
    private readonly List<(Player Player, Action Commit)> _payments = [];

    public static IDecisions ForDecision(EntryBatch? batch, IDecisions decisions, ICard entrant) =>
        new DuringPreparation(batch, decisions, entrant);

    public bool CanPayLife(Player player, int amount) =>
        Rules.LifePayment.CanPay(player, amount + _reservedLife.GetValueOrDefault(player));

    public void ReserveLife(Player player, int amount)
    {
        _reservedLife[player] = _reservedLife.GetValueOrDefault(player) + amount;
        Defer(player, () => Primitives.Fx.PayLife(player, amount));
    }

    public void Defer(Player player, Action commit) => _payments.Add((player, commit));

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
            var response = await AskUntilConcessionAsync(offered, ct).ConfigureAwait(false);
            if (batch is not null && IsPublic(entrant) && PublicAnswer(decision, response) is { } label)
                batch._publicAnswers.Add((chooser, $"{chooser.Name} chose {label} for {entrant.Name}"));
            return response;
        }

        private async Task<T> AskUntilConcessionAsync<T>(Decision<T> decision, CancellationToken ct)
        {
            if (decision.For.Game is not { } game)
                return await decisions.Ask(decision, ct).ConfigureAwait(false);
            var concession = game.WaitForEntryConcession();
            using var answerToken = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (!concession.IsCompleted)
            {
                var answer = decisions.Ask(decision, answerToken.Token);
                if (!answer.IsCompleted) await Task.WhenAny(answer, concession).ConfigureAwait(false);
                if (!concession.IsCompleted) return await answer.ConfigureAwait(false);

                // Close the obsolete prompt before the departure can open another one.
                answerToken.Cancel();
                try { await answer.ConfigureAwait(false); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
                catch (UnansweredEntryDecisionException) { }
            }
            ct.ThrowIfCancellationRequested();
            await game.TakeUpConcessionsAsync(ct).ConfigureAwait(false);
            throw new EntryBoardChanged();
        }

        private static string? PublicAnswer(Decision decision, object? response) => (decision, response) switch
        {
            (ChooseOne<ICard> pick, ICard card)
                when pick.Context.Reason == DecisionReason.FromPile && IsPublic(card) => card.Name,
            (ChooseOne<ICard> pick, null) when pick.Context.Reason == DecisionReason.FromPile
                && pick.Options.All(IsPublic) => "no card",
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

internal sealed class EntryBoardChanged : Exception;
