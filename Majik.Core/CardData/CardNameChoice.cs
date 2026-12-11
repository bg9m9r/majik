using Majik.Core.Abilities;
using Majik.Core.Effects;
using Majik.Core.Services;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;

namespace Majik.Core.CardData;

/// <summary>
/// CR 614.12 / CR 201.4 — shared resolver for an "as this enters / as you cast
/// this, choose a card name" decision (Meddling Mage, Pithing Needle, Sorcerous
/// Spyglass, Sanctum Prelate, The Stone Brain, Cavern of Souls, Phyrexian
/// Revoker, …). Pays down the <c>choose-card-name-agent-surface</c> v1 deferral:
/// before this, the name-choosing cards relied on a test-only multi-arg factory
/// overload that handed in the chosen name directly, and the production
/// single-arg build attached the static structurally with NO live name (the
/// restriction was inert).
///
/// <para>
/// This helper closes that gap by routing the choice through the controller's
/// <see cref="IPlayerAgent.ChooseCardNameAsync"/> surface (added alongside the
/// existing <c>ChooseColorAsync</c> / <c>ChooseModeAsync</c> sinks), the same
/// way <see cref="ColorChoice"/> + <c>ChooseColorReplacement</c> thread a chosen
/// colour. It surveys the chooser's known information (the names of cards
/// currently visible on opponents' battlefields and the stack — the "known
/// threats" a hate piece wants to shut off), hands that ranked pool to the
/// agent as a SUGGESTION (CR 201.4 — the agent may still name any card), and
/// returns the chosen name.
/// </para>
/// </summary>
public static class CardNameChoice
{
    /// <summary>
    /// Default human-readable constraint label — most name-choosing cards say
    /// "choose a card name" with no restriction.
    /// </summary>
    public const string AnyCardNameLabel = "a card name";

    /// <summary>Meddling Mage's printed restriction (CR 201.4 — "nonland card name").</summary>
    public const string NonlandCardNameLabel = "a nonland card name";

    /// <summary>
    /// CR 201.4 — build the ranked SUGGESTION pool of card names for
    /// <paramref name="chooser"/> from the live game: the names of cards
    /// currently visible to the chooser on OPPONENTS' battlefields and on the
    /// stack, most-threatening-first (highest mana value first), de-duplicated.
    /// This is the "known threats" set — exactly what a name-a-card hate piece
    /// wants to turn off. The pool is advisory, never a legality restriction
    /// (the chooser may name any card).
    /// <para>
    /// When <paramref name="nonlandOnly"/> is true (Meddling Mage), land card
    /// names are filtered out so the suggestion respects the printed "nonland"
    /// rider. Returns an empty list when the game is null or no opposing cards
    /// are visible.
    /// </para>
    /// </summary>
    public static IReadOnlyList<string> SuggestNames(
        GameContext? game, Player chooser, bool nonlandOnly = false)
    {
        if (game is null || chooser is null) return Array.Empty<string>();

        // Rank by mana value descending (most threatening first), then name for
        // a stable tiebreak, de-duped by name (one suggestion per distinct card).
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var ranked = new List<(string Name, int Mv)>();

        void Consider(ICard card)
        {
            if (card is null) return;
            // A face-down card is hidden (CR 406.3, 708.2): a face-down exiled
            // card only its lookers may see, a face-down permanent no one but
            // its controller. Its name is not a card the chooser has seen.
            if (card is Card k && !k.MayLookAtFaceDownExile(chooser)) return;
            if (card is Permanent { IsFaceDown: true }) return;
            if (nonlandOnly && CurrentTypes.HasType(card, Majik.Core.Cards.Types.CardType.Land)) return;
            var mv = SafeManaValue(card);
            // CR 709.4a — a split card is suggested as each of its two names.
            foreach (var name in Majik.Core.Cards.CardNames.Of(card))
                if (!string.IsNullOrEmpty(name) && seen.Add(name)) ranked.Add((name, mv));
        }

        // Opponents' visible permanents (battlefield is public, CR 400.2).
        // #3983 — the bot's naming policy: a card it has seen. First the cards
        // of an opponent's hand it can see (a reveal or look, CR 701.20), then
        // the opponents' permanents (public, CR 400.2), then their graveyards
        // and exile (public); within each group, most threatening first.
        var opponents = game.AllPlayers.Where(p => !ReferenceEquals(p, chooser)).ToList();
        var groups = new List<List<(string Name, int Mv)>>();
        foreach (var zone in new Func<Player, IEnumerable<ICard>>[]
                 {
                     p => p.Zones.Hand.GetCards().Where(c => Majik.Core.Cards.HandReveals.IsVisibleTo(c, chooser)),
                     p => p.Zones.Battlefield.GetCards(),
                     p => p.Zones.Graveyard.GetCards().Concat(p.Zones.Exile.GetCards()),
                 })
        {
            ranked = new List<(string Name, int Mv)>();
            foreach (var opp in opponents)
                foreach (var card in zone(opp))
                    Consider(card);
            groups.Add(ranked);
        }

        return groups
            .SelectMany(g => g.OrderByDescending(t => t.Mv).ThenBy(t => t.Name, StringComparer.Ordinal))
            .Select(t => t.Name)
            .Where(n => IsNameable(n, nonlandOnly))
            .ToList();
    }

    // ── #3983: any card name (CR 201.3) ──────────────────────────────────

    /// <summary>Every name a player may choose: each card's name and, for a card
    /// with two faces or halves, each one's name, never the two joined
    /// (CR 201.3, 709.4a, 715.4), with whether that card or face is a land
    /// (for "a nonland card name").</summary>
    private static readonly Lazy<IReadOnlyDictionary<string, bool>> _names = new(() =>
    {
        var names = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in EmbeddedCardRepository.Shared.Search(null, implementedOnly: false, limit: int.MaxValue))
        {
            foreach (var face in e.Print.Faces)
            {
                var printed = face.Printed;
                var land = printed.Types.Contains(Majik.Core.Cards.Types.CardType.Land);
                names[printed.Name] = land && names.GetValueOrDefault(printed.Name, true);
            }
        }
        return names;
    });

    /// <summary>The name as the card pool spells it, or null when no card has
    /// that name or (with <paramref name="nonlandOnly"/>) it is a land's name
    /// (CR 201.3: the name of a card, not an arbitrary word).</summary>
    public static string? Nameable(string? name, bool nonlandOnly)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var key = name.Trim();
        if (!_names.Value.TryGetValue(key, out var isLand)) return null;
        if (nonlandOnly && isLand) return null;
        return _names.Value.Keys.First(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Whether <paramref name="name"/> may be chosen (see <see cref="Nameable"/>).</summary>
    public static bool IsNameable(string? name, bool nonlandOnly) => Nameable(name, nonlandOnly) is not null;

    /// <summary>#3983 — the names a person searching for <paramref name="query"/>
    /// is offered: names starting with it first, then names containing it,
    /// alphabetical, at most <paramref name="limit"/>.</summary>
    public static IReadOnlyList<string> SearchNames(string? query, bool nonlandOnly, int limit = 50)
    {
        var q = (query ?? string.Empty).Trim();
        var pool = _names.Value.Where(kv => !nonlandOnly || !kv.Value).Select(kv => kv.Key);
        if (q.Length == 0) return pool.OrderBy(n => n, StringComparer.Ordinal).Take(limit).ToList();
        return pool.Where(n => n.Contains(q, StringComparison.OrdinalIgnoreCase))
            .OrderBy(n => n.StartsWith(q, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(n => n, StringComparer.Ordinal)
            .Take(limit)
            .ToList();
    }

    /// <summary>
    /// #3983 — CR 201.3, 608.2d: ask <paramref name="chooser"/>'s seat to choose a
    /// card name while a spell or ability resolves (Cabal Therapist, The Stone
    /// Brain). A person may name any card (a searchable name prompt); a bot names
    /// a card it has seen (<see cref="SuggestNames"/>). Returns the name as the
    /// card pool spells it, or null when there is no seat to ask or nothing was
    /// named (the channel allows no other name).
    /// </summary>
    public static async ValueTask<string?> AskAsync(ResolutionContext ctx, Player chooser, bool nonlandOnly, string sourceCardName)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(chooser);
        if (ctx.DecisionsOf(chooser) is not { } decisions) return null;
        var name = await decisions.Ask(
            new Majik.Core.Decisions.ChooseName(
                chooser,
                new Majik.Core.Decisions.DecisionContext(
                    Majik.Core.Decisions.DecisionReason.CardName,
                    $"{sourceCardName}: choose {(nonlandOnly ? NonlandCardNameLabel : AnyCardNameLabel)}")
                {
                    View = ctx.Game,
                    SourceName = sourceCardName,
                },
                SuggestNames(ctx.Game, chooser, nonlandOnly),
                nonlandOnly)
            {
                // CR 614.12 - an entry always has a name to fall back on, also while nothing
                // has been seen yet.
                Default = ctx.EntryTarget is null ? string.Empty : SearchNames(null, nonlandOnly, limit: 1)[0],
            },
            ctx.Ct).ConfigureAwait(false);
        return Nameable(name, nonlandOnly);
    }

    /// <summary>The name chosen for <paramref name="card"/> as it entered, or null
    /// (public: what a client shows on the permanent).</summary>
    public static string? ChosenFor(ICard card) =>
        card is Card { Zone: Majik.Core.Zones.ZoneType.Battlefield } permanent ? permanent.ChoicesMade?.CardName : null;

    /// <summary>
    /// #3983 — "As this enters, [look at an opponent's hand, then] choose a [nonland]
    /// card name" for a card built for a game (CR 614.12): registers the
    /// replacement that asks the entering permanent's controller and returns the
    /// choice the card's abilities read while it is on the battlefield.
    /// </summary>
    public static ChosenCardName AskAsItEnters(CardBuildContext ctx, ICard card, bool nonlandOnly, bool lookAtAnOpponentsHand = false)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(card);
        var choice = new ChosenCardName(card);
        ctx.Services.Replacements.Register(new ChooseCardNameReplacement(card, choice, nonlandOnly, lookAtAnOpponentsHand,
            ctx.Services.Players, ctx.Services.Zones));
        return choice;
    }

    private static int SafeManaValue(ICard card)
    {
        // CR 202.3 — mana value of the card; use the already-parsed cost when
        // present (Card.ManaCostValue), else parse the raw cost string, else 0
        // (cards with no mana cost — lands).
        if (card is Card c && c.ManaCostValue is { } mv) return mv.TotalValue;
        if (string.IsNullOrEmpty(card.ManaCost)) return 0;
        try { return Majik.Core.ValueObjects.ManaCost.Parse(card.ManaCost).TotalValue; }
        catch { return 0; }
    }

    /// <summary>
    /// CR 601.2c / CR 614.12 — ask <paramref name="chooser"/> to name
    /// a card: a <see cref="Decisions.ChooseName"/> with the ranked suggestion
    /// pool (<see cref="SuggestNames"/>). Returns the chosen name,
    /// or <see cref="string.Empty"/> when nobody is seated (the shape-only
    /// path — the static stays inert, exactly the pre-surface posture). Land
    /// names are excluded from the suggestion pool when
    /// <paramref name="nonlandOnly"/> is set (Meddling Mage).
    /// </summary>
    public static async Task<string> ChooseAsync(
        GameContext? game,
        Player chooser,
        string constraintLabel,
        bool nonlandOnly = false,
        CancellationToken ct = default)
    {
        if (chooser is null) return string.Empty;
        var decisions = Decisions.PlayerDecisions.Of(chooser);
        if (!decisions.IsSeated(chooser)) return string.Empty;

        return await decisions.Ask(new Decisions.ChooseName(
            chooser,
            new Decisions.DecisionContext(Decisions.DecisionReason.CardName, constraintLabel) { View = game },
            SuggestNames(game, chooser, nonlandOnly),
            nonlandOnly), ct).ConfigureAwait(false);
    }
}

/// <summary>
/// #3983 — the card name chosen for one permanent as it entered (CR 614.12). It
/// is the permanent object's (<see cref="ChoiceSlots"/>): a card that leaves and
/// comes back is a new object (CR 400.7) and chooses again.
/// </summary>
public sealed class ChosenCardName
{
    private readonly Card _card;

    public ChosenCardName(ICard card) => _card = (Card)(card ?? throw new ArgumentNullException(nameof(card)));

    /// <summary>The name chosen for the object on the battlefield now, or null.</summary>
    public string? Name => CardNameChoice.ChosenFor(_card);

    internal void Choose(string name) => _card.ChoicesToWrite.CardName = name;

    internal void Clear()
    {
        if (_card.ChoicesMade is { } made) made.CardName = null;
    }
}

/// <summary>
/// #3983 / CR 614.12 — "As this enters, choose a card name": asks the entering
/// permanent's controller through <see cref="IPlayerAgent.ChooseCardNameAsync(GameContext?, CardNameRequest, CancellationToken)"/>
/// and records the answer. Sorcerous Spyglass and Anointed Peacekeeper look at
/// an opponent's hand first: it is shown to the chooser while they choose.
/// </summary>
public sealed class ChooseCardNameReplacement : IReplacementEffect<ZoneMoveIntent>
{
    private readonly ICard _card;
    private readonly ChosenCardName _choice;
    private readonly bool _nonlandOnly;
    private readonly bool _lookAtHand;
    private readonly Func<IReadOnlyList<Player>> _players;
    private readonly ZoneService? _zones;

    public ChooseCardNameReplacement(ICard card, ChosenCardName choice, bool nonlandOnly, bool lookAtAnOpponentsHand,
        Func<IReadOnlyList<Player>> players, ZoneService? zones = null)
    {
        _card = card ?? throw new ArgumentNullException(nameof(card));
        _choice = choice ?? throw new ArgumentNullException(nameof(choice));
        _nonlandOnly = nonlandOnly;
        _lookAtHand = lookAtAnOpponentsHand;
        _players = players ?? throw new ArgumentNullException(nameof(players));
        _zones = zones;
    }

    public ICard EntryAbilitySource => _card;
    public bool OneShot => false;
    public object? Tag => this;
    public bool RequiresChoice => true;

    public bool Applies(ZoneMoveIntent intent, IReadOnlyList<object> history) =>
        ReferenceEquals(intent.Card, _card)
        && intent.ToZone == ZoneType.Battlefield
        && intent.FromZone != ZoneType.Battlefield;

    /// <summary>No context to ask on: no name is chosen for anyone (a person's
    /// choice is never made for them), and the skip is reported (#3929).</summary>
    public ZoneMoveIntent? Replace(ZoneMoveIntent intent, IReadOnlyList<object> history)
    {
        _choice.Clear();
        _zones?.ReportChoiceSkipped(_card, this);
        return intent;
    }

    public async ValueTask<ZoneMoveIntent?> ReplaceAsync(ZoneMoveIntent intent, IReadOnlyList<object> history, ResolutionContext ctx)
    {
        _choice.Clear();
        var chooser = intent.Controller ?? _card.Owner;
        if (chooser is null || ctx.DecisionsOf(chooser) is null)
        {
            _zones?.ReportChoiceSkipped(_card, this);
            return intent;
        }
        // "look at an opponent's hand, then choose any card name": the chooser
        // picks whose hand (CR 102.3).
        var opponent = _lookAtHand
            ? await ContextOpponents.ChooseAsync(
                _players(), chooser, ctx.Decisions, ctx.Game,
                $"{_card.Name}: choose an opponent whose hand to look at", ct: ctx.Ct).ConfigureAwait(false)
            : null;
        using var looking = opponent is null
            ? null
            : Majik.Core.CardData.SpellTemplates.Templates.Bespoke.RevealHelper.LookAtHand(
                ResolvingGame.EventBus(ctx, null), chooser, opponent, _card.Name);
        var name = await CardNameChoice.AskAsync(ctx, chooser, _nonlandOnly, _card.Name).ConfigureAwait(false);
        if (name is null) _zones?.ReportChoiceSkipped(_card, this);
        else _choice.Choose(name);
        return intent;
    }
}
