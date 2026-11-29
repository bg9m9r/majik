using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Tasigur, the Golden Fang (Khans of Tarkir, {5}{B}).
///
/// Legendary Creature — Human Shaman 4/5. Oracle text:
///   "Delve (Each card you exile from your graveyard while casting this
///    spell pays for {1}.)
///    {2}{G/U}{G/U}: Mill two cards, then return a nonland card of an
///    opponent's choice from your graveyard to your hand."
///
/// ## Implemented (v1)
/// - Legendary 4/5 Creature with Human + Shaman subtypes, printed mana
///   cost {5}{B}. (Delve reduces what you PAY at cast time per CR 702.66 —
///   it does not change the printed cost / mana value, which stays MV 6.)
/// - "Delve" marker keyword via <see cref="KeywordAbility"/> so downstream
///   code (UI, bot probes, action validator) can introspect the keyword.
///   The actual Delve mechanic (CR 702.66) lives in
///   <see cref="Costs.DelveCost"/> + <see cref="Game.SpellCastFlow"/>;
///   callers cast Tasigur via the cast-flow's <c>delveCost</c> parameter
///   when they want to substitute graveyard exiles for generic mana —
///   same wire-up as Treasure Cruise / Dig Through Time / Murktide Regent.
/// - Activated ability {2}{G/U}{G/U} (#3686): mill two, then an opponent
///   (<paramref name="opponentChooser"/>, else the first non-controller in
///   <paramref name="allPlayersResolver"/>, else the live game's opponent)
///   chooses a nonland card in the controller's graveyard through their own
///   seat (<see cref="AgentRegistry"/>,
///   <see cref="IPlayerAgent.ChooseFromRevealedAsync"/> over the public
///   graveyard, CR 113.3); it returns
///   to the controller's hand.
///
/// ## Deferred (v1 gaps)
/// - <b>Bot-side delve discovery</b>: now wired via
///   <see cref="Majik.Core.Players.Agents.DelveAltCostProbe"/>, which
///   surfaces Tasigur's Delve <see cref="KeywordAbility"/> marker to the
///   heuristic bot's
///   <see cref="Majik.Core.Players.Agents.IAlternativeCostProbe"/> stream
///   as a <see cref="Majik.Core.Costs.DelveAlternativeCost"/>.
/// </summary>
[CardName("Tasigur, the Golden Fang")]
public static class TasigurTheGoldenFangFactory
{
    public const string CardName = "Tasigur, the Golden Fang";

    /// <summary>
    /// Construct Tasigur with no all-players resolver (test / vanilla
    /// path). The activated ability's "target opponent chooses" effect
    /// reads the opponent from the live game as it resolves (the deck-build
    /// path).
    /// </summary>
    public static Creature Create(Player owner) =>
        Create(owner, allPlayersResolver: null, opponentChooser: null);

    /// <summary>
    /// Construct Tasigur fully wired against a runtime all-players
    /// resolver. When <paramref name="opponentChooser"/> is supplied,
    /// that opponent is asked to pick a card from the controller's
    /// graveyard; otherwise the first non-controller in
    /// <paramref name="allPlayersResolver"/> is used (deterministic
    /// auto-pick — same posture as Yawgmoth's opponent iteration).
    /// </summary>
    /// <param name="owner">Owner and initial controller of the card.</param>
    /// <param name="allPlayersResolver">
    /// Called at ability resolution time to obtain the list of all players
    /// (including the controller). May be null — the live game's opponent
    /// is used.
    /// </param>
    /// <param name="opponentChooser">
    /// Optional chooser for which opponent is the "target opponent".
    /// Null = first non-controller in the resolver's list.
    /// </param>
    public static Creature Create(
        Player owner,
        Func<IReadOnlyList<Player>>? allPlayersResolver,
        Func<Player>? opponentChooser)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            name: CardName,
            manaCost: "{5}{B}",
            power: 4,
            toughness: 5,
            supertypes: new[] { CardSupertype.Legendary },
            subtypes: new[] { CardSubtype.Human, CardSubtype.Shaman });

        card.SetOwner(owner);
        card.SetController(owner);

        // CR 702.66 — Delve marker. The behavior itself is in DelveCost +
        // SpellCastFlow; the marker is here so introspection (UI, bots)
        // can see the keyword on the card. Same pattern as Treasure
        // Cruise / Dig Through Time / Murktide Regent.
        card.AddAbility(new KeywordAbility("Delve", card, owner));

        // ----------------------------------------------------------------
        // Activated ability (current Oracle text):
        //   {2}{G/U}{G/U}: Mill two cards, then return a nonland card of an
        //   opponent's choice from your graveyard to your hand.
        //
        // CR 107.4e — hybrid pips. No timing restriction (CR 602.5d applies
        // only when printed). CR 701.13 — mill. The opponent makes the choice
        // through their own seat (their agent, never the controller's).
        // "Your graveyard" / "your hand" are the live source's controller's
        // (ResolutionContext.Source), so Agatha's Soul Cauldron can re-home
        // the ability (RebindSafe, CR 707.2 / 613.1f).
        // ----------------------------------------------------------------
        var returnEffect = new Effect(
            "Tasigur: mill two, then return a nonland card of an opponent's choice from your graveyard to your hand",
            async ctx =>
            {
                var you = ctx.Source?.Controller ?? card.Controller ?? owner;
                Majik.Core.Primitives.Fx.Mill(you, 2);

                var candidates = you.Zones.Graveyard.GetCards()
                    .Where(c => !c.HasType(CardType.Land))
                    .ToList();
                if (candidates.Count == 0) return;

                var opponent = opponentChooser?.Invoke()
                    ?? allPlayersResolver?.Invoke()?.FirstOrDefault(p => !ReferenceEquals(p, you))
                    ?? ContextOpponents.Of(ctx, you).FirstOrDefault();
                if (opponent == null || ReferenceEquals(opponent, you)) return;

                // CR 113.3 — the opponent chooses, through their own seat.
                var agent = AgentRegistry.Get(opponent);
                var pick = agent != null
                    ? await agent.ChooseFromRevealedAsync(ctx.Game,
                        revealed: you.Zones.Graveyard.GetCards().ToList(),
                        eligible: candidates,
                        optional: false,
                        label: $"Tasigur: choose a nonland card in {you.Name}'s graveyard for them to return to their hand",
                        ct: ctx.Ct).ConfigureAwait(false)
                    : null;
                // A player required to choose must (CR 113.3): an unanswered
                // or illegal pick falls back to the first candidate.
                if (pick == null || !candidates.Contains(pick)) pick = candidates[0];

                var zones = Majik.Core.Services.ZoneServiceRegistry.Get(you);
                if (zones != null)
                {
                    zones.MoveCard(pick, ZoneType.Graveyard, ZoneType.Hand, you);
                }
                else
                {
                    you.Zones.Graveyard.RemoveCard(pick);
                    you.Zones.Hand.AddCard(pick);
                    pick.SetZone(ZoneType.Hand);
                }
            });

        var activated = new ActivatedAbility(
            source: card,
            controller: owner,
            costs: new ICost[]
            {
                new ManaCostCost("{2}{G/U}{G/U}"),
            },
            effects: new IEffect[] { returnEffect },
            rebindSafe: true);

        card.AddAbility(activated);
        return card;
    }
}
