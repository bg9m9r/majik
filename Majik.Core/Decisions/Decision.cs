using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;

namespace Majik.Core.Decisions;

/// <summary>
/// A question put to one player (CR 101.4: who chooses is part of the
/// question), with what there is to choose from as data. Asked through
/// <see cref="IDecisions.Ask"/> and answered by the player's
/// <see cref="IDecider"/>.
///
/// <para>A decision names its player in <see cref="For"/> and nobody else: no
/// record has a field for "the opponent". A choice among players carries the
/// players to choose from (<see cref="ChooseOne{T}"/> of
/// <see cref="Player"/>), so it reads the same at two seats and at five.</para>
/// </summary>
/// <param name="For">The player who is asked.</param>
/// <param name="Context">What is asking, and why.</param>
public abstract record Decision(Player For, DecisionContext Context)
{
    /// <summary>The type an answer has.</summary>
    public abstract Type AnswerType { get; }

    /// <summary><see cref="Decision{TAnswer}.Fallback"/>, for code that does not know the answer type (the log).</summary>
    public abstract object? FallbackAnswer { get; }

    /// <summary><see cref="Decision{TAnswer}.Check"/>, for code that does not know the answer type.</summary>
    public abstract DecisionCheck CheckAnswer(object? answer);

    /// <summary>
    /// The <c>IPlayerAgent</c> prompt method this decision was asked through,
    /// when it came from <see cref="AgentFront"/>: the adapter answers it with
    /// that same method, so a call that goes through the channel reaches the
    /// agent exactly as it did before. Null for a decision asked natively,
    /// which goes to the method its record and reason name
    /// (<see cref="AgentDecider.RouteOf"/>), except where a shared question names
    /// one (<c>EffectQuestions.YesNoAsync</c>). Gone with <c>IPlayerAgent</c>.
    /// </summary>
    internal PromptMethod? Via { get; init; }

    /// <summary>Who is asked what, as a log line says it. (A record's generated
    /// text would read every property, the computed ones included.)</summary>
    public sealed override string ToString() => DecisionText.Of(this);
}

/// <summary>A <see cref="Decision"/> whose answer is a <typeparamref name="TAnswer"/>.</summary>
public abstract record Decision<TAnswer>(Player For, DecisionContext Context) : Decision(For, Context)
{
    /// <summary>
    /// Whether <paramref name="answer"/> is one this decision allows, judged
    /// from the decision's own data. Pure: it reads, and changes nothing.
    /// </summary>
    public abstract DecisionCheck Check(TAnswer answer);

    /// <summary>What the channel takes in place of an answer it refused:
    /// <see cref="Fallback"/>, unless the decision can keep part of what was
    /// answered (a combat declaration).</summary>
    internal virtual TAnswer Corrected(TAnswer refused) => Fallback;

    /// <summary>An answer as it is judged, where one thing can be named two
    /// ways (an ability and its entry on the stack).</summary>
    internal virtual TAnswer Read(TAnswer answer) => answer;

    /// <summary>How many times a seat is asked again after an answer that is
    /// not allowed, whatever its kind, before <see cref="Corrected"/> is taken
    /// and the defect reported.</summary>
    internal virtual int AsksAgain => 0;

    /// <summary>Why this decision starts with a proposed correction.</summary>
    internal virtual string? CorrectionReason => null;

    /// <summary>What the code that asked is handed for an answer the channel
    /// took. Throws where taking it undoes what asked (a cast without its
    /// targets is reversed, CR 732.1).</summary>
    internal virtual TAnswer Accepted(TAnswer answer) => answer;

    /// <summary>
    /// An answer this decision allows, computed from what there is to choose
    /// from: what the channel takes when the seat gives none (and records that
    /// it did). Never a guess at what the player wants: it declines what may
    /// be declined and takes the first of what must be taken.
    /// </summary>
    public abstract TAnswer Fallback { get; }

    public sealed override Type AnswerType => typeof(TAnswer);

    public sealed override object? FallbackAnswer => Fallback;

    public sealed override DecisionCheck CheckAnswer(object? answer) => answer switch
    {
        TAnswer typed => Check(typed),
        null when default(TAnswer) is null => Check(default!),
        _ => DecisionCheck.Illegal($"the answer is not a {typeof(TAnswer).Name}"),
    };
}

/// <summary>What a <see cref="Decision{TAnswer}.Check"/> found: legal, or why not.</summary>
public readonly record struct DecisionCheck(string? Problem)
{
    public bool IsLegal => Problem is null;

    public static DecisionCheck Legal => default;

    public static DecisionCheck Illegal(string problem) => new(problem);

    public override string ToString() => Problem ?? "legal";
}

/// <summary>
/// What is asking a <see cref="Decision"/> and why: the distinction a seat
/// shows or decides by when two questions have the same shape (a card picked
/// from a library and a card picked from a hand are both a
/// <see cref="ChooseOne{T}"/>).
/// </summary>
/// <param name="Reason">Why the question is asked.</param>
/// <param name="Prompt">The wording for a person.</param>
public sealed record DecisionContext(DecisionReason Reason, string Prompt = "")
{
    /// <summary>The moment of the game the question is asked at, as the asked
    /// player sees it. Null where the asking code has none (an effect resolved
    /// with no game).</summary>
    public GameContext? View { get; init; }

    /// <summary>The card that asks, when the question has one.</summary>
    public ICard? Source { get; init; }

    /// <summary>The prospective entrant when a replacement is making an entry choice.</summary>
    public ICard? Entering { get; init; }
    internal string? EarlierEntryChoices { get; init; }
    private readonly string? _sourceName;

    /// <summary>The name of what asks: <see cref="Source"/>'s unless given.</summary>
    public string? SourceName
    {
        get => _sourceName ?? Source?.Name;
        init => _sourceName = value;
    }

    /// <summary>What the choice is for, as card text is classified for a bot
    /// (<see cref="BotIntent"/>). Not shown to a person.</summary>
    public BotIntent Intent { get; init; }

    /// <summary>The player whose cards the options are, where an
    /// <c>IPlayerAgent</c> prompt names one ("from <c>chooser</c>'s hand").
    /// Null: the asked player.</summary>
    public Player? Chooser { get; init; }
}

/// <summary>Why a <see cref="Decision"/> is asked.</summary>
public enum DecisionReason
{
    /// <summary>CR 117 — the player has priority.</summary>
    Priority,

    /// <summary>CR 103.5 — keep the opening hand, or mulligan.</summary>
    Mulligan,

    /// <summary>CR 103.5 — the cards a kept hand puts on the bottom.</summary>
    MulliganBottom,

    /// <summary>CR 601.2c — the targets of a spell or ability.</summary>
    Targets,

    /// <summary>CR 601.2g-h — the mana sources that pay a cost.</summary>
    Mana,

    /// <summary>CR 508.1 — the attackers and what each attacks.</summary>
    Attackers,

    /// <summary>CR 509.1 — the blockers and what each blocks.</summary>
    Blockers,

    /// <summary>A "you may".</summary>
    May,

    /// <summary>CR 118.3 — whether to pay a cost an effect asks for.</summary>
    PayCost,

    /// <summary>Explore: leave the revealed card on top, or put it into the graveyard.</summary>
    Explore,

    /// <summary>Clash: leave the revealed card on top, or put it on the bottom.</summary>
    Clash,

    /// <summary>CR 701.23a — a card found by a search of the asked player's library.</summary>
    LibrarySearch,

    /// <summary>CR 701.20e — one of the cards an effect has the player look at.</summary>
    LookedAt,

    /// <summary>A card from a hand (to discard, to put onto the battlefield).</summary>
    FromHand,

    /// <summary>A permanent on the battlefield (to sacrifice).</summary>
    FromBattlefield,

    /// <summary>A card from a pile that is no zone of the game (a wish's cards from outside the game).</summary>
    FromPile,

    /// <summary>A card among revealed cards.</summary>
    FromRevealed,

    /// <summary>A card of the hand to reveal.</summary>
    RevealFromHand,

    /// <summary>A player ("choose an opponent").</summary>
    Player,

    /// <summary>A color.</summary>
    Color,

    /// <summary>CR 700.2 — the modes of a modal spell or ability.</summary>
    Modes,

    /// <summary>One of two piles.</summary>
    Pile,

    /// <summary>CR 616.1 — the order replacement effects apply in.</summary>
    ReplacementOrder,

    /// <summary>The permanents to sacrifice.</summary>
    Sacrifice,

    /// <summary>CR 603.3b — the order a player's triggered abilities go on the stack.</summary>
    TriggerOrder,

    /// <summary>Cards of a hand, in the order they go on a library.</summary>
    OrderFromHand,

    /// <summary>CR 401.4 — cards looked at, put back on top of a library in an order the
    /// player chooses. Not a scry (CR 701.22): nothing goes to the bottom.</summary>
    ReorderLibrary,

    /// <summary>CR 601.2d — damage divided among targets.</summary>
    DivideDamage,

    /// <summary>CR 510.1 — a creature's combat damage divided among what it fights.</summary>
    CombatDamage,

    /// <summary>CR 107.3 — the value of X.</summary>
    X,

    /// <summary>A card name.</summary>
    CardName,

    /// <summary>Scry: what stays on top, in order, and what goes to the bottom.</summary>
    Scry,

    /// <summary>Surveil: what stays on top, in order, and what goes to the graveyard.</summary>
    Surveil,

    /// <summary>Cards separated into two piles.</summary>
    Piles,

    /// <summary>A <see cref="Players.Agents.ChoiceRequest"/>, which says what it is itself.</summary>
    Declarative,

    /// <summary>CR 508.1i, 509.1e — whether to pay what a declaration of attackers or blockers costs.</summary>
    DeclarationCost,

    /// <summary>Whether to cast a card an effect lets the player cast (cascade, CR 702.85a).</summary>
    CastOffer,

    /// <summary>CR 614.12 — a yes or no answered as a permanent enters (pay life to enter untapped).</summary>
    AsEnters,
    ReadAhead,

    /// <summary>CR 601.2b — which way to cast a card an effect casts while it resolves.</summary>
    CastWay,

    /// <summary>CR 115.7b — an existing target position to change.</summary>
    TargetPosition,

    /// <summary>CR 603.7b — the occurrence that caused a one-shot delayed trigger.</summary>
    TriggerOccurrence,
}
