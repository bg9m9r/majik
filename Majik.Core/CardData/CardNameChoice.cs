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
            var name = card.Name;
            if (string.IsNullOrEmpty(name)) return;
            if (nonlandOnly && card.HasType(Majik.Core.Cards.Types.CardType.Land)) return;
            if (!seen.Add(name)) return;
            var mv = SafeManaValue(card);
            ranked.Add((name, mv));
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
    /// with two faces, each face's name (CR 201.3, 709.4), with whether that
    /// card or face is a land (for "a nonland card name").</summary>
    private static readonly Lazy<IReadOnlyDictionary<string, bool>> _names = new(() =>
    {
        var names = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in new EmbeddedCardRepository().Search(null, implementedOnly: false, limit: int.MaxValue))
        {
            var faces = e.Name.Split(" // ");
            var lines = (e.TypeLine ?? string.Empty).Split(" // ");
            for (var i = 0; i < faces.Length; i++)
            {
                var line = i < lines.Length ? lines[i] : lines[0];
                names.TryAdd(faces[i], line.Contains("Land", StringComparison.Ordinal));
            }
            if (faces.Length > 1) names.TryAdd(e.Name, (e.TypeLine ?? string.Empty).Contains("Land", StringComparison.Ordinal));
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
    /// card pool spells it, or null when there is no seat to ask or the answer is
    /// not a card name the line allows.
    /// </summary>
    public static async ValueTask<string?> AskAsync(ResolutionContext ctx, Player chooser, bool nonlandOnly, string sourceCardName)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(chooser);
        if (ctx.AgentFor(chooser) is not { } agent) return null;
        var request = new CardNameRequest(
            Label: $"{sourceCardName}: choose {(nonlandOnly ? NonlandCardNameLabel : AnyCardNameLabel)}",
            Suggested: SuggestNames(ctx.Game, chooser, nonlandOnly),
            NonlandOnly: nonlandOnly,
            SourceCardName: sourceCardName);
        var name = await agent.ChooseCardNameAsync(ctx.Game, request, ctx.Ct).ConfigureAwait(false);
        return Nameable(name, nonlandOnly);
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ICard, ChosenCardName> _chosen = new();

    /// <summary>The name chosen for <paramref name="card"/> as it entered, or null
    /// (public: what a client shows on the permanent).</summary>
    public static string? ChosenFor(ICard card) =>
        _chosen.TryGetValue(card, out var c) ? c.Name : null;

    /// <summary>A simulated copy of a card keeps the name chosen for it.</summary>
    internal static void CarryOver(Card original, Card copy, Majik.Core.Simulation.SimRebinder rebinder)
    {
        if (_chosen.TryGetValue(original, out var choice))
            _chosen.AddOrUpdate(copy, (ChosenCardName)rebinder.Rebind(choice)!);
    }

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
        _chosen.AddOrUpdate(card, choice);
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
    /// CR 601.2c / CR 614.12 — prompt <paramref name="chooser"/>'s agent to name
    /// a card. Resolves the agent off <paramref name="game"/> (via
    /// <see cref="AgentRegistry"/>), builds the ranked suggestion pool
    /// (<see cref="SuggestNames"/>), and awaits
    /// <see cref="IPlayerAgent.ChooseCardNameAsync"/>. Returns the chosen name,
    /// or <see cref="string.Empty"/> when no agent is available (the shape-only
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
        var agent = AgentRegistry.Get(chooser);
        if (agent is null) return string.Empty;

        var suggested = SuggestNames(game, chooser, nonlandOnly);
        var name = await agent
            .ChooseCardNameAsync(game, suggested, constraintLabel, fallback: string.Empty, ct)
            .ConfigureAwait(false);
        return name ?? string.Empty;
    }

    /// <summary>
    /// Synchronous bridge over <see cref="ChooseAsync"/> for the v1 sync
    /// selector model used by the printed-static lifecycle effects
    /// (PithingNeedleStaticEffect / MeddlingMageCastRestrictionEffect attach a
    /// <c>Func&lt;Player, string&gt;</c> at resolution time). Mirrors the
    /// established <c>.GetAwaiter().GetResult()</c> bridge other hand-disruption
    /// factories use (Thoughtseize / Despise / Mind Rot). The bot / scripted
    /// agents resolve synchronously, so this never blocks for them; a remote
    /// (human) agent's name choice rides the async surface in a follow-up (same
    /// posture as <c>ChooseColorReplacement</c>'s sync path keeping the seeded
    /// default).
    /// </summary>
    public static string ChooseSync(
        GameContext? game,
        Player chooser,
        string constraintLabel,
        bool nonlandOnly = false)
        => ChooseAsync(game, chooser, constraintLabel, nonlandOnly).GetAwaiter().GetResult();
}

/// <summary>
/// #3983 — the card name chosen for one permanent as it entered (CR 614.12). A
/// new object each time it enters (CR 400.7), so the choice is made again.
/// </summary>
public sealed class ChosenCardName
{
    private readonly ICard _card;
    private string? _name;
    private int _entry = -1;

    public ChosenCardName(ICard card) => _card = card ?? throw new ArgumentNullException(nameof(card));

    /// <summary>The name chosen for the object on the battlefield now, or null.</summary>
    public string? Name => _name is not null && _card.Zone == ZoneType.Battlefield
        && (ZoneChanges() == _entry || ZoneChanges() == _entry + 1) ? _name : null;

    internal void Choose(string name)
    {
        _name = name;
        _entry = ZoneChanges();
    }

    internal void Clear()
    {
        _name = null;
        _entry = -1;
    }

    private int ZoneChanges() => (_card as Card)?.ZoneChangeCount ?? 0;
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
        if (chooser is null || ctx.AgentFor(chooser) is null)
        {
            _zones?.ReportChoiceSkipped(_card, this);
            return intent;
        }
        // "look at an opponent's hand, then choose any card name": in a
        // two-player game the opponent is the other player.
        var opponent = _lookAtHand ? _players().FirstOrDefault(p => !ReferenceEquals(p, chooser)) : null;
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
