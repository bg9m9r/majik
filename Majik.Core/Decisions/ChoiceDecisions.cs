using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Players;
using Majik.Core.Players.Agents;

namespace Majik.Core.Decisions;

// The decisions an effect asks: yes or no, one of these, some of these, in
// what order, how divided. What there is to choose from is on the record.

/// <summary>
/// A yes or no: a "you may" (<see cref="DecisionReason.May"/>), whether to pay
/// (<see cref="DecisionReason.PayCost"/>, with the <see cref="Offer"/>), or
/// whether a revealed <see cref="Card"/> stays on top
/// (<see cref="DecisionReason.Explore"/>, <see cref="DecisionReason.Clash"/>),
/// whether to pay what a declaration costs
/// (<see cref="DecisionReason.DeclarationCost"/>), to cast a card an effect
/// offers (<see cref="DecisionReason.CastOffer"/>) or what a permanent's
/// controller answers as it enters (<see cref="DecisionReason.AsEnters"/>).
/// </summary>
public sealed record YesNo(Player For, DecisionContext Context) : Decision<bool>(For, Context)
{
    /// <summary>CR 118.3 — the cost offered and what not paying means; null for every other question.</summary>
    public PaymentOffer? Offer { get; init; }

    /// <summary>The card the question is about (the card explore or clash revealed); null elsewhere.</summary>
    public ICard? Card { get; init; }

    public override DecisionCheck Check(bool answer) => DecisionCheck.Legal;

    /// <summary>No: what may be done may be left undone.</summary>
    public override bool Fallback => false;
}

/// <summary>
/// One of <paramref name="Options"/>: a card, a player, a color. A choice
/// among players carries the players to choose from, so "choose an opponent"
/// is asked the same way with one opponent and with four.
/// </summary>
/// <param name="Options">What may be chosen.</param>
/// <param name="Optional">Whether choosing nothing is allowed ("you may", a search that may fail to find).</param>
public sealed record ChooseOne<T>(Player For, DecisionContext Context, IReadOnlyList<T> Options, bool Optional = false)
    : Decision<T?>(For, Context), IChoiceShaped
{
    ChoiceRequest IChoiceShaped.AsRequest() => new(
        ChoiceKind.PickOne, Context.Prompt, Min: Optional ? 0 : 1, Max: 1,
        Candidates: Pool.Cast<object>().ToList(), Intent: Context.Intent, Optional: Optional)
    {
        Chooser = Context.Chooser ?? For,
    };

    object? IChoiceShaped.AnswerFrom(IReadOnlyList<object> chosen) => chosen.OfType<T>().FirstOrDefault();

    private readonly T? _suggested;

    /// <summary>Everything shown with the options, where more is shown than may
    /// be chosen (every revealed card, of which some may be taken). Null: the
    /// options are all there is.</summary>
    public IReadOnlyList<T>? Shown { get; init; }

    /// <summary>The option the asking code would take itself (the first color
    /// a land can make): what <see cref="Fallback"/> takes.</summary>
    public T? Suggested
    {
        get => _suggested;
        init
        {
            _suggested = value;
            HasSuggestion = true;
        }
    }

    /// <summary>Whether <see cref="Suggested"/> was given.</summary>
    public bool HasSuggestion { get; private init; }

    private IReadOnlyList<T> Pool => Options ?? Array.Empty<T>();

    private bool IsOption(T value) => Pool.Contains(value, EqualityComparer<T>.Default);

    /// <summary>
    /// The <c>IPlayerAgent</c> prompts for a card of a hand, of the
    /// battlefield or of a pile do not say whether the card must be taken:
    /// the call site treats "none" as it sees fit. Until that call site asks
    /// natively and says so (steps 8.3 and 8.4), "none" is not judged.
    /// </summary>
    private bool DecliningIsNotSaid =>
        Via is PromptMethod.ChooseFromHand or PromptMethod.ChooseFromBattlefield or PromptMethod.ChooseFromPile;

    public override DecisionCheck Check(T? answer)
    {
        if (answer is null)
        {
            return Optional || Pool.Count == 0 || DecliningIsNotSaid
                ? DecisionCheck.Legal
                : DecisionCheck.Illegal("one of the options must be chosen");
        }
        return IsOption(answer) ? DecisionCheck.Legal : DecisionCheck.Illegal("not one of the options");
    }

    /// <summary>The suggested option where one is given; otherwise nothing
    /// where nothing may be chosen, else the first option.</summary>
    public override T? Fallback
    {
        get
        {
            if (HasSuggestion && _suggested is not null && IsOption(_suggested)) return _suggested;
            return Optional || Pool.Count == 0 ? default : Pool[0];
        }
    }
}

/// <summary>Between <paramref name="Min"/> and <paramref name="Max"/> of <paramref name="Options"/>, in no order.</summary>
public sealed record ChooseSome<T>(Player For, DecisionContext Context, IReadOnlyList<T> Options, int Min, int Max)
    : Decision<IReadOnlyList<T>>(For, Context), IChoiceShaped
{
    ChoiceRequest IChoiceShaped.AsRequest() => new(
        ChoiceKind.PickN, Context.Prompt, Min: AtLeast, Max: AtMost,
        Candidates: Pool.Cast<object>().ToList(), Intent: Context.Intent, Optional: AtLeast == 0)
    {
        Chooser = Context.Chooser ?? For,
    };

    object? IChoiceShaped.AnswerFrom(IReadOnlyList<object> chosen) => chosen.OfType<T>().ToList();

    private IReadOnlyList<T> Pool => Options ?? Array.Empty<T>();

    /// <summary>The fewest that must be chosen: <see cref="Min"/>, or every option where there are fewer (CR 609.3).</summary>
    public int AtLeast => Math.Clamp(Min, 0, Pool.Count);

    /// <summary>The most that may be chosen.</summary>
    public int AtMost => Math.Clamp(Max, AtLeast, Pool.Count);

    public override DecisionCheck Check(IReadOnlyList<T> answer) =>
        Selection.Check(answer, Pool, AtLeast, AtMost);

    /// <summary>The fewest allowed, the first options.</summary>
    public override IReadOnlyList<T> Fallback => Pool.Take(AtLeast).ToList();
}

/// <summary>
/// <paramref name="Items"/> in an order of the player's choosing: all of them,
/// or, with a <paramref name="Count"/>, that many of them picked and ordered
/// as one decision. The first of the answer is the first of the order.
/// </summary>
public sealed record ChooseOrder<T>(Player For, DecisionContext Context, IReadOnlyList<T> Items, int? Count = null)
    : Decision<IReadOnlyList<T>>(For, Context), IChoiceShaped
{
    ChoiceRequest IChoiceShaped.AsRequest() => new(
        Count is null ? ChoiceKind.Order : ChoiceKind.OrderedPickN, Context.Prompt, Min: Ordered, Max: Ordered,
        Candidates: Pool.Cast<object>().ToList(), Intent: Context.Intent)
    {
        Chooser = Context.Chooser ?? For,
    };

    object? IChoiceShaped.AnswerFrom(IReadOnlyList<object> chosen) => chosen.OfType<T>().ToList();

    private IReadOnlyList<T> Pool => Items ?? Array.Empty<T>();

    /// <summary>How many items an answer orders.</summary>
    public int Ordered => Count is { } count ? Math.Clamp(count, 0, Pool.Count) : Pool.Count;

    public override DecisionCheck Check(IReadOnlyList<T> answer) =>
        Selection.Check(answer, Pool, Ordered, Ordered);

    /// <summary>The items as they stand.</summary>
    public override IReadOnlyList<T> Fallback => Pool.Take(Ordered).ToList();
}

/// <summary>
/// Options that are no object of the game, chosen by index: the modes of a
/// modal spell or ability (CR 700.2), the order replacement effects apply in
/// (CR 616.1), one of two piles.
/// </summary>
/// <param name="Options">The wording of each option.</param>
/// <param name="Min">The fewest to choose.</param>
/// <param name="Max">The most to choose.</param>
public sealed record ChooseOption(Player For, DecisionContext Context, IReadOnlyList<string> Options, int Min = 1, int Max = 1)
    : Decision<IReadOnlyList<int>>(For, Context)
{
    /// <summary>Per option, why it cannot be chosen (CR 700.2: a mode with no
    /// legal target); a null entry is an option that can. Null: every option can.</summary>
    public IReadOnlyList<string?>? Unavailable { get; init; }

    /// <summary>Per option, what it is for, as its text is classified for a
    /// bot. Null or of another length: not classified.</summary>
    public IReadOnlyList<BotIntent>? Intents { get; init; }

    /// <summary>The cards of the two piles, where the options are piles.</summary>
    public TwoPiles? Piles { get; init; }

    private int Count => Options?.Count ?? 0;

    private bool Available(int index) =>
        Unavailable is null || index >= Unavailable.Count || Unavailable[index] is null;

    private IEnumerable<int> AvailableOptions => Enumerable.Range(0, Count).Where(Available);

    public override DecisionCheck Check(IReadOnlyList<int> answer)
    {
        if (answer is null) return DecisionCheck.Illegal("no answer");
        var available = AvailableOptions.Count();
        var atLeast = Math.Clamp(Min, 0, available);
        var atMost = Math.Clamp(Max, atLeast, available);
        if (answer.Count < atLeast || answer.Count > atMost)
            return DecisionCheck.Illegal($"{answer.Count} chosen, between {atLeast} and {atMost} allowed");
        var seen = new HashSet<int>();
        foreach (var index in answer)
        {
            if (index < 0 || index >= Count) return DecisionCheck.Illegal($"there is no option {index}");
            if (!Available(index))
                return DecisionCheck.Illegal($"mode {index} can't be chosen (CR 700.2): {Unavailable![index]}");
            if (!seen.Add(index)) return DecisionCheck.Illegal($"option {index} is chosen twice");
        }
        return DecisionCheck.Legal;
    }

    /// <summary>The fewest allowed, the first options that can be chosen.</summary>
    public override IReadOnlyList<int> Fallback => AvailableOptions.Take(Math.Max(0, Min)).ToList();
}

/// <summary>The cards of two piles.</summary>
public sealed record TwoPiles(IReadOnlyList<ICard> One, IReadOnlyList<ICard> Two);

/// <summary>
/// <paramref name="Total"/> divided among <paramref name="Recipients"/>: one
/// amount for each, in their order. Damage divided as a spell or ability is
/// put on the stack gives each recipient at least 1 (CR 601.2d); a creature's
/// combat damage is divided as <see cref="Combat"/> allows (CR 510.1).
/// </summary>
public sealed record Distribute(Player For, DecisionContext Context, int Total, IReadOnlyList<object> Recipients)
    : Decision<IReadOnlyList<int>>(For, Context)
{
    /// <summary>CR 510.1 — the combat damage being divided, with what is lethal
    /// to each recipient; null for every other division.</summary>
    public CombatDamageChoice? Combat { get; init; }

    private int Count => Recipients?.Count ?? 0;

    public override DecisionCheck Check(IReadOnlyList<int> answer)
    {
        if (answer is null) return DecisionCheck.Illegal("no answer");
        if (Combat is { } combat)
        {
            return CombatDamageAssignment.IsLegal(combat, answer)
                ? DecisionCheck.Legal
                : DecisionCheck.Illegal("not a legal assignment of combat damage");
        }
        if (answer.Count != Count) return DecisionCheck.Illegal($"{answer.Count} amounts for {Count} recipients");
        if (answer.Any(amount => amount < 1)) return DecisionCheck.Illegal("each recipient gets at least 1");
        return answer.Sum() == Total
            ? DecisionCheck.Legal
            : DecisionCheck.Illegal($"the amounts add up to {answer.Sum()}, not {Total}");
    }

    /// <summary>Combat damage: lethal to each in order. Otherwise an even
    /// split, the remainder to the first.</summary>
    public override IReadOnlyList<int> Fallback => Combat is { } combat
        ? CombatDamageAssignment.DefaultDivision(combat)
        : DamageDivisionDefaults.EvenSplit(Total, Count);
}

/// <summary>A number from <paramref name="Min"/> to <paramref name="Max"/> (no upper bound when null): the value of X (CR 107.3).</summary>
public sealed record ChooseNumber(Player For, DecisionContext Context, int Min = 0, int? Max = null)
    : Decision<int>(For, Context)
{
    public override DecisionCheck Check(int answer) =>
        answer < Min ? DecisionCheck.Illegal($"{answer} is less than {Min}")
        : answer > Max ? DecisionCheck.Illegal($"{answer} is more than {Max}")
        : DecisionCheck.Legal;

    /// <summary>The least.</summary>
    public override int Fallback => Min;
}

/// <summary>
/// A card name (CR 201.4). Any card's name may be named, so the names are no
/// closed list: <paramref name="Suggested"/> is what the player has seen, most
/// likely first, and another name is judged against the card data
/// (<c>CardNameChoice</c>). With nothing suggested and no
/// <see cref="Default"/>, no name is an answer too: a bot names only a card it
/// has seen, and the asking code takes a blank as nothing named.
/// </summary>
/// <param name="NonlandOnly">"A nonland card name".</param>
public sealed record ChooseName(Player For, DecisionContext Context, IReadOnlyList<string> Suggested, bool NonlandOnly = false)
    : Decision<string>(For, Context)
{
    /// <summary>The name the asking code takes when nothing is suggested.</summary>
    public string Default { get; init; } = string.Empty;

    public override DecisionCheck Check(string answer)
    {
        if (string.IsNullOrWhiteSpace(answer))
        {
            var nothingToName = string.IsNullOrWhiteSpace(Default)
                && Suggested?.Any(name => !string.IsNullOrWhiteSpace(name)) != true;
            return answer is not null && nothingToName
                ? DecisionCheck.Legal
                : DecisionCheck.Illegal("no card is named");
        }
        return Suggested?.Contains(answer) == true || CardData.CardNameChoice.IsNameable(answer, NonlandOnly)
            ? DecisionCheck.Legal
            : DecisionCheck.Illegal(NonlandOnly
                ? $"'{answer}' is not the name of a nonland card"
                : $"'{answer}' is not the name of a card");
    }

    /// <summary>The first suggested name; with none suggested, <see cref="Default"/>.</summary>
    public override string Fallback =>
        Suggested?.FirstOrDefault(name => !string.IsNullOrWhiteSpace(name)) ?? Default;
}

/// <summary>
/// <paramref name="Cards"/> separated into two groups, every card in one of
/// them: scry (kept on top in order, the rest to the bottom), surveil (kept
/// on top in order, the rest to the graveyard), two piles.
/// </summary>
public sealed record Separate(Player For, DecisionContext Context, IReadOnlyList<ICard> Cards)
    : Decision<Separation>(For, Context)
{
    private IReadOnlyList<ICard> Pool => Cards ?? Array.Empty<ICard>();

    public override DecisionCheck Check(Separation answer)
    {
        if (answer?.Kept is null || answer.Rest is null) return DecisionCheck.Illegal("no answer");
        var all = answer.Kept.Concat(answer.Rest).ToList();
        return Selection.Check(all, Pool, Pool.Count, Pool.Count);
    }

    /// <summary>Every card kept, as they stand.</summary>
    public override Separation Fallback => new(Pool.ToList(), Array.Empty<ICard>());
}

/// <summary>The answer to a <see cref="Separate"/>.</summary>
/// <param name="Kept">The first group, in order: what stays on top, top card first; the first pile.</param>
/// <param name="Rest">The other group: the bottom, the graveyard, the second pile.</param>
public sealed record Separation(IReadOnlyList<ICard> Kept, IReadOnlyList<ICard> Rest);

/// <summary>
/// A <see cref="ChoiceRequest"/> asked as it stands: the request already says
/// what kind of choice it is and what there is to choose from. Its answer has
/// the request's own shape (for a yes or no, an empty list is "no"). A call
/// site that asks natively asks the record of its kind instead
/// (<see cref="YesNo"/>, <see cref="ChooseOne{T}"/>, <see cref="ChooseSome{T}"/>,
/// <see cref="ChooseOrder{T}"/>, <see cref="Separate"/>); this record goes
/// when the last request does (steps 8.3, 8.4).
///
/// <para>The record judges against the candidates the request lists. A
/// request that lists none and gathers them when it is asked is not judged
/// here, and its fallback chooses nothing: the record does not gather a
/// second time, and the code that asked judges the answer as it does today.
/// A tap cost's request (<see cref="ChoiceRequest.Tap"/>) is also judged by
/// what it must add up to: a cost paid in part is not paid (CR 601.2h).</para>
/// </summary>
public sealed record DeclarativeChoice(Player For, DecisionContext Context, ChoiceRequest Request)
    : Decision<IReadOnlyList<object>>(For, Context)
{
    /// <summary><paramref name="request"/> asked of <paramref name="player"/>,
    /// worded and classified as the request says.</summary>
    public static DeclarativeChoice Of(Player player, Game.GameContext? view, ChoiceRequest request) => new(
        player,
        new DecisionContext(DecisionReason.Declarative, request?.Description ?? "")
        {
            View = view,
            Intent = request?.Intent ?? BotIntent.None,
        },
        request!);

    /// <summary>What may be chosen: the candidates the request lists.</summary>
    public IReadOnlyList<object> Candidates() => Request.Candidates ?? Array.Empty<object>();

    public override DecisionCheck Check(IReadOnlyList<object> answer)
    {
        if (answer is null) return DecisionCheck.Illegal("no answer");
        if (Request.Kind == ChoiceKind.YesNo) return DecisionCheck.Legal;
        if (answer.Count == 0 && Request.Optional) return DecisionCheck.Legal;
        var pool = Candidates();
        if (pool.Count == 0) return DecisionCheck.Legal;
        var (atLeast, atMost) = Request.Kind switch
        {
            ChoiceKind.Order => (pool.Count, pool.Count),
            ChoiceKind.SplitIntoPiles or ChoiceKind.ScryPartition or ChoiceKind.SurveilPartition => (0, pool.Count),
            _ => (Math.Clamp(Request.Min, 0, pool.Count), Math.Clamp(Request.Max, 0, pool.Count)),
        };
        var selection = Selection.Check(answer, pool, atLeast, Math.Max(atLeast, atMost));
        if (!selection.IsLegal) return selection;
        return Request.Tap?.Refusal(answer.OfType<Permanent>().ToList()) is { } refusal
            ? DecisionCheck.Illegal(refusal)
            : DecisionCheck.Legal;
    }

    /// <summary>"No" to a yes or no and nothing where nothing may be chosen;
    /// every candidate as it stands for an order; otherwise the fewest the
    /// request allows, the first candidates (for a tap cost, the fewest that
    /// pay it).</summary>
    public override IReadOnlyList<object> Fallback
    {
        get
        {
            if (Request.Kind == ChoiceKind.YesNo || Request.Optional) return Array.Empty<object>();
            var pool = Candidates();
            if (Request.Tap?.Fewest(pool.OfType<Permanent>().ToList()) is { } pays) return pays.Cast<object>().ToList();
            return Request.Kind switch
            {
                ChoiceKind.Order => pool.ToList(),
                ChoiceKind.SplitIntoPiles or ChoiceKind.ScryPartition or ChoiceKind.SurveilPartition => Array.Empty<object>(),
                _ => pool.Take(Math.Clamp(Request.Min, 0, pool.Count)).ToList(),
            };
        }
    }
}

/// <summary>The one judgement of "some of these": each one of the options, none
/// chosen more often than it is offered, as many as allowed. (An ability that
/// triggered twice is offered twice, CR 603.2.)</summary>
internal static class Selection
{
    public static DecisionCheck Check<T>(IReadOnlyList<T>? answer, IReadOnlyList<T> options, int atLeast, int atMost)
    {
        if (answer is null) return DecisionCheck.Illegal("no answer");
        if (answer.Count < atLeast || answer.Count > atMost)
        {
            return DecisionCheck.Illegal(atLeast == atMost
                ? $"{answer.Count} chosen, {atLeast} needed"
                : $"{answer.Count} chosen, between {atLeast} and {atMost} allowed");
        }
        var comparer = EqualityComparer<T>.Default;
        for (var i = 0; i < answer.Count; i++)
        {
            var offered = options.Count(option => comparer.Equals(option, answer[i]));
            if (offered == 0) return DecisionCheck.Illegal("not one of the options");
            var chosen = 1;
            for (var j = 0; j < i; j++)
            {
                if (comparer.Equals(answer[i], answer[j])) chosen++;
            }
            if (chosen > offered) return DecisionCheck.Illegal("the same option twice");
        }
        return DecisionCheck.Legal;
    }
}
