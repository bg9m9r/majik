using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Dauthi Voidwalker (Modern Horizons 2, {B}{B}).
///
/// Creature — Dauthi Rogue 3/2. Oracle text:
///   "Shadow (This creature can block or be blocked by only creatures
///    with shadow.)
///    If a card would be put into an opponent's graveyard from anywhere,
///    instead exile it with a void counter on it.
///    {T}, Sacrifice this creature: Choose an exiled card an opponent owns
///    with a void counter on it. You may play it this turn without paying
///    its mana cost."
///
/// <para>The void counter is a counter on the exiled card (CR 122.1), not a
/// link to the Voidwalker that put it there: the activated ability of any
/// Voidwalker may choose any such card an opponent owns. The counter is the
/// exiled object's; the card that leaves exile is a new object without it
/// (CR 400.7, 122.2).</para>
///
/// <para>"You may play it this turn without paying its mana cost" is the
/// exile play permission (<see cref="ExilePlayPermission"/>) at
/// <see cref="ManaCost.Zero"/>, revoked at this turn's cleanup (CR 514.2).
/// A land is played under the same permission (CR 305.2).</para>
/// </summary>
[CardName("Dauthi Voidwalker")]
public static class DauthiVoidwalkerFactory
{
    public const string CardName = "Dauthi Voidwalker";

    /// <summary>
    /// Construct Dauthi Voidwalker with no replacement-bus wiring. The
    /// Shadow keyword + activated ability are wired, but the opponent-graveyard replacement does
    /// not fire because nothing is consulting the bus. Suitable for shape
    /// tests / dispatcher use.
    /// </summary>
    public static Creature Create(Player owner) => Create(owner, replacements: null).Card;

    /// <summary>The real game's build (#4006): the replacement effects of this permanent's static abilities are held on the game's bus while it is on the battlefield (CR 611.3a, 614).</summary>
    public static Creature Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return ctx.ReplacementsWhileOnBattlefield(bus => Create(ctx.Owner, bus).Card);
    }

    /// <summary>
    /// Construct Dauthi Voidwalker with an optional <see cref="ReplacementBus"/>.
    /// When the bus is supplied, the opponent-graveyard replacement is
    /// registered on it.
    /// </summary>
    internal static (Creature Card, VoidwalkerExileReplacement? Replacement) Create(
        Player owner,
        ReplacementBus? replacements)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            name: CardName,
            manaCost: "{B}{B}", // CR 202.1
            power: 3,
            toughness: 2,
            subtypes: new[] { CardSubtype.Dauthi, CardSubtype.Rogue });

        card.SetOwner(owner);
        card.SetController(owner);

        // CR 702.27 — Shadow.
        card.AddAbility(new KeywordAbility("Shadow", card, owner));

        // CR 614 — opponent's card to a graveyard → exile with a void counter.
        VoidwalkerExileReplacement? replacement = null;
        if (replacements != null)
        {
            replacement = new VoidwalkerExileReplacement(card);
            replacements.Register<ZoneMoveIntent>(replacement);
        }

        // {T}, Sacrifice this creature: choose an exiled card an opponent owns
        // with a void counter on it. You may play it this turn without paying
        // its mana cost. CR 605 — not a mana ability; the choice is made on
        // resolution (CR 608.2d), by the ability's controller.
        var activatedEffect = new Effect(
            "Dauthi Voidwalker: choose an exiled card an opponent owns with a void counter on it; "
            + "you may play it this turn without paying its mana cost",
            rc => GrantPlayAsync(rc));

        var activated = new ActivatedAbility(
            source: card,
            controller: owner,
            costs: new ICost[]
            {
                AdditionalCost.Tap(card),
                AdditionalCost.Sacrifice(card),
            },
            effects: new IEffect[] { activatedEffect });

        card.AddAbility(activated);

        return (card, replacement);
    }

    /// <summary>The exiled cards <paramref name="player"/>'s opponents own with
    /// a void counter on them, whichever Voidwalker exiled them.</summary>
    internal static IReadOnlyList<Card> CardsWithAVoidCounter(Player player, IEnumerable<Player> players) =>
        players.Where(p => !ReferenceEquals(p, player))
            .SelectMany(p => p.Zones.Exile.GetCards())
            .OfType<Card>()
            .Where(c => c.HasVoidCounter && c.Owner is { } o && !ReferenceEquals(o, player))
            .ToList();

    private static async ValueTask GrantPlayAsync(ResolutionContext rc)
    {
        var you = rc.Controller;
        var players = you.Game?.Players ?? (IEnumerable<Player>)new[] { you };
        var candidates = CardsWithAVoidCounter(you, players);
        if (candidates.Count == 0) return;

        var chosen = candidates[0];
        if (candidates.Count > 1 && rc.AgentFor(you) is { } agent && rc.Game is { } game)
        {
            var picked = await agent.ChooseAsync(game.AsSeenBy(you), new ChoiceRequest(
                ChoiceKind.PickN,
                "Dauthi Voidwalker: choose an exiled card with a void counter to play this turn for free",
                Min: 1,
                Max: 1,
                Candidates: candidates.Cast<object>().ToList(),
                Intent: BotIntent.CardAdvantage), rc.Ct).ConfigureAwait(false);
            if (picked.OfType<Card>().FirstOrDefault(candidates.Contains) is { } named) chosen = named;
        }

        // CR 118.9 / 514.2 — free, this turn, for the ability's controller.
        ExilePlayPermission.GrantUntil(
            chosen, you, ManaCost.Zero, ExilePlayExpiry.EndOfTurn, ResolvingGame.EventBus(rc, null));
    }
}

/// <summary>
/// Replacement effect: when an opponent's card would be put into a
/// graveyard from anywhere, exile it instead with a void counter on it
/// (CR 614, 122.1). Registered on the <see cref="ReplacementBus"/> and
/// consulted by <see cref="Services.ZoneService"/> on every move.
/// </summary>
public sealed class VoidwalkerExileReplacement : IReplacementEffect<ZoneMoveIntent>, IReplacementSource
{
    Majik.Core.Cards.ICard? IReplacementSource.Source => _voidwalker;

    public ZoneMoveIntent? Preview(ZoneMoveIntent intent, IReadOnlyList<object> history) =>
        intent with { ToZone = ZoneType.Exile };

    public string? Instead(ZoneMoveIntent intent) => "with a void counter";

    private readonly Card _voidwalker;

    public VoidwalkerExileReplacement(Card voidwalker)
    {
        _voidwalker = voidwalker ?? throw new ArgumentNullException(nameof(voidwalker));
    }

    public bool OneShot => false;
    public object? Tag => this;

    public bool Applies(ZoneMoveIntent intent, IReadOnlyList<object> history)
    {
        if (intent.ToZone != ZoneType.Graveyard) return false;
        // CR 113.6 / 614.12 — only while Voidwalker is on the battlefield.
        if (_voidwalker.Zone != ZoneType.Battlefield) return false;

        var cardOwner = intent.Card.Owner;
        if (cardOwner == null) return false;
        var controller = _voidwalker.Controller;
        if (controller == null) return false;

        // "Opponent's card" — anyone who is not Voidwalker's controller.
        return !ReferenceEquals(cardOwner, controller);
    }

    /// <summary>Rewrite the destination to exile; the void counter is put on
    /// the card once it is there (<see cref="ZoneMoveIntent.WithVoidCounter"/>).</summary>
    public ZoneMoveIntent? Replace(ZoneMoveIntent intent, IReadOnlyList<object> history) =>
        intent with { ToZone = ZoneType.Exile, WithVoidCounter = true };
}
