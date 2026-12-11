using Majik.Core.Players.Agents;
using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.Targeting;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for The Stone Brain (Kaldheim, {2}).
///
/// Legendary Artifact. Oracle text (verified against Scryfall 2026-06-02):
///   "{2}, {T}, Exile The Stone Brain: Choose a card name. Search target
///    opponent's graveyard, hand, and library for up to four cards with that
///    name and exile them. That player shuffles, then draws a card for each
///    card exiled from their hand this way. Activate only as a sorcery."
///
/// The card's base shape (name, Legendary supertype, Artifact card type, {2})
/// is materialised from the embedded JSON definition (<c>the-stone-brain.json</c>)
/// via <see cref="CardDefinitionLoader.FromEmbeddedResource"/> +
/// <see cref="CardDefinitionFactory.Build"/> — same posture as
/// <see cref="RenegadeMapFactory"/> / <see cref="GuardianIdolFactory"/>. The
/// {2}, {T}, Exile-self name-choose-and-search ability is layered on here
/// because the JSON schema doesn't express search / exile / draw effects.
///
/// ## Implemented (v1)
/// - Card identity (Legendary Artifact, mana cost {2}, owner / controller).
/// - <b>{2}, {T}, Exile ~: name-choose graveyard/hand/library exile + draw</b>
///   — single sorcery-speed <see cref="ActivatedAbility"/>
///   (<c>sorcerySpeed: true</c> ⇒ CR 117.1a / 307.5 "Activate only as a
///   sorcery") with two structural costs: a <see cref="ManaCostCost"/>("{2}")
///   and <see cref="AdditionalCost.Tap"/> on the artifact. The
///   <b>Exile The Stone Brain</b> portion of the cost is performed inside the
///   resolve effect (battlefield → owner's exile) rather than as a cost
///   primitive — the engine has no generic "exile this permanent as a cost"
///   <see cref="AdditionalCost"/> yet, identical posture to Renegade Map /
///   Expedition Map performing their sacrifice in the effect closure.
/// - <b>Resolution</b> (CR 701.19 search / 701.20a shuffle / 120 draw):
///   sweeps the target opponent's graveyard, hand, and library for up to four
///   cards whose name matches the chosen name (case-insensitive), exiles them,
///   shuffles that player's library, then the target opponent draws one card
///   for each card exiled <i>from their hand</i> this way. Self-exile of The
///   Stone Brain happens first so it is gone before the search resolves.
///
/// ## Deferred (v1 gaps)
/// - <b>Agent "choose a card name" prompt</b>:
///   <see cref="Majik.Core.Players.Agents.IPlayerAgent"/> doesn't yet declare a
///   ChooseCardName prompt (same gap noted on Meddling Mage / Pithing Needle).
///   Until that lands, the chosen name + target opponent are supplied to the
///   <see cref="Create(Player, Player, string)"/> overload; the shape-only
///   <see cref="Create(Player)"/> attaches the ability structurally with no
///   live target/name (its resolution is a no-op beyond the self-exile guard).
/// - <b>Opponent-targeting via TargetRequest</b>: the target opponent is
///   supplied directly rather than chosen through a player
///   <see cref="Majik.Core.Targeting.TargetRequest"/> (no player-target
///   request surface on activated abilities yet — same posture as other
///   opponent-targeting factories that capture the target in the closure).
/// - <b>Exile-as-cost primitive</b>: see the cost note above; remove the
///   in-effect self-exile once a generic exile-self <see cref="AdditionalCost"/>
///   lands.
/// </summary>
[CardName("The Stone Brain")]
public static class TheStoneBrainFactory
{
    public const string CardName = "The Stone Brain";
    public const string Slug = "the-stone-brain";

    /// <summary>The {2} mana pip of the activated ability's printed cost.</summary>
    public const string ActivationManaCost = "{2}";

    /// <summary>"up to four cards with that name" — the per-name exile cap.</summary>
    public const int ExileCap = 4;

    private static readonly CardDefinition Definition =
        CardDefinitionLoader.FromEmbeddedResource(Slug);

    /// <summary>
    /// The Stone Brain owned and controlled by <paramref name="owner"/>: its
    /// ability targets an opponent and asks for the card name as it resolves
    /// (#3983, the shared name prompt).
    /// </summary>
    public static Artifact Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var brain = (Artifact)CardDefinitionFactory.Build(Definition, owner);
        Permanent abilitySource = brain;
        brain.SetOwner(owner);
        brain.SetController(owner);

        // #3983 — "{2}, {T}, Exile The Stone Brain: Choose a card name. Search
        // target opponent's graveyard, hand, and library for up to four cards
        // with that name and exile them. That player shuffles, then draws a card
        // for each card exiled from their hand this way." The target is chosen
        // as it is activated (CR 602.2b), the name as it resolves (CR 608.2d),
        // asked of the controller's seat: any card name (CR 201.3).
        var effect = new Effect(
            $"{CardName}: choose a card name; exile up to {ExileCap} with that name from target opponent's graveyard, hand and library",
            async rc =>
            {
                var controller = abilitySource.Controller ?? owner;
                await ExileSelfAsync(abilitySource, owner, rc).ConfigureAwait(false);
                if (rc.ChosenTargets.Count == 0 || rc.ChosenTargets[0].Count == 0
                    || rc.ChosenTargets[0][0] is not Player targetOpponent) return;
                var chosenName = await CardNameChoice.AskAsync(rc, controller, nonlandOnly: false, CardName).ConfigureAwait(false);
                if (string.IsNullOrEmpty(chosenName)) return;
                SearchAndExile(targetOpponent, chosenName);
            });

        var ability = new ActivatedAbility(
            source: brain,
            controller: owner,
            costs: new ICost[]
            {
                new ManaCostCost(ActivationManaCost),
                AdditionalCost.Tap(brain),
            },
            effects: new IEffect[] { effect },
            targetRequests: new[] { TargetRequest.For(TargetSpec.Opponent(), BotIntent.HandHate) },
            sorcerySpeed: true);
        brain.AddAbility(ability);

        return brain;
    }

    /// <summary>Exile up to <see cref="ExileCap"/> cards named
    /// <paramref name="chosenName"/> from <paramref name="targetOpponent"/>'s
    /// graveyard, hand and library; they shuffle, then draw one for each card
    /// exiled from their hand.</summary>
    internal static void SearchAndExile(Player targetOpponent, string chosenName)
    {
        var sweep = new List<ICard>();
        AddMatches(sweep, targetOpponent.Zones.Graveyard.GetCards(), chosenName);
        AddMatches(sweep, targetOpponent.Zones.Hand.GetCards(), chosenName);
        AddMatches(sweep, targetOpponent.Zones.Library.GetCards(), chosenName);
        var toExile = sweep.Take(ExileCap).ToList();
        var handExiled = 0;
        foreach (var card in toExile)
        {
            if (card.Zone == ZoneType.Hand) handExiled++;
            MoveToExile(targetOpponent, card);
        }
        LibraryShuffle.ShuffleLibrary(targetOpponent, Slug);
        if (handExiled > 0) Fx.DrawCards(targetOpponent, handExiled);
    }

    private static void AddMatches(List<ICard> sweep, IEnumerable<ICard> source, string name)
    {
        sweep.AddRange(source.Where(
            c => CardNames.Has(c, name)));
    }

    /// <summary>
    /// Move <paramref name="card"/> from its current zone (owned by
    /// <paramref name="owner"/>) to that owner's exile. Mirrors Extirpate's
    /// per-card exile move.
    /// </summary>
    private static void MoveToExile(Player owner, ICard card)
    {
        switch (card.Zone)
        {
            case ZoneType.Graveyard:
                owner.Zones.Graveyard.RemoveCard(card);
                break;
            case ZoneType.Hand:
                owner.Zones.Hand.RemoveCard(card);
                break;
            case ZoneType.Library:
                owner.Zones.Library.RemoveCard(card);
                break;
        }
        owner.Zones.Exile.AddCard(card);
        card.SetZone(ZoneType.Exile);
    }

    /// <summary>
    /// Exile The Stone Brain itself (cost portion). Battlefield → owner's
    /// exile. Idempotent — same posture as Renegade Map's SacrificeSelf.
    /// </summary>
    private static async ValueTask ExileSelfAsync(Permanent brain, Player owner, ResolutionContext rc)
    {
        if (brain.Zone != ZoneType.Battlefield) return;
        var holder = brain.Controller ?? owner;
        await Fx.MoveToExileAsync(brain, rc).ConfigureAwait(false);
    }
}
