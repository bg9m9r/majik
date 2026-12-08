using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Oblivion Sower (Battle for Zendikar, {6}).
///
/// Creature — Eldrazi 5/8. Oracle text:
///   "When you cast this spell, target opponent exiles the top four cards of
///    their library, then you may put any number of land cards that player
///    owns from exile onto the battlefield under your control."
///
/// The base shape comes from the embedded JSON definition; the cast trigger
/// is added here.
/// <list type="bullet">
/// <item><b>Cast trigger</b> (CR 603.1): a triggered ability on the card's own
/// <see cref="SpellCastEvent"/>, live on the stack. It carries a real "target
/// opponent" request (CR 115.1, 603.3d), so at a table of three or more its
/// controller chooses which opponent; with no legal target on resolution it
/// does nothing (CR 608.2b).</item>
/// <item><b>Exile</b> (CR 701.13 wording "exiles the top four cards"): the
/// target's top four cards, or as many as the library has, through the zone
/// service.</item>
/// <item><b>Lands</b>: the controller chooses any number of the land cards
/// that player owns in exile, none included (CR 608.2d). The printed text
/// reads the whole exile zone, not only the four cards just exiled; a card
/// exiled face down is not a land card (CR 406.3). Each
/// chosen card enters under the controller's control; its owner does not
/// change (CR 108.3, 110.2).</item>
/// </list>
/// </summary>
[CardName("Oblivion Sower")]
public static class OblivionSowerFactory
{
    public const string CardName = "Oblivion Sower";

    /// <summary>JSON slug for the embedded base-shape definition.</summary>
    public const string Slug = "oblivion-sower";

    public const string PrintedManaCost = "{6}";
    public const int Power = 5;
    public const int Toughness = 8;
    public const int ExileCount = 4;

    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var definition = CardDefinitionLoader.FromEmbeddedResource(Slug);
        var built = CardDefinitionFactory.Build(definition, owner);
        if (BuiltCard.AsCreature(built) is not { } card)
        {
            throw new InvalidOperationException(
                $"Expected '{CardName}' to materialise as a Creature but got '{built.GetType().Name}'.");
        }

        card.AddAbility(new TriggeredAbility(
            source: card,
            controller: owner,
            // CR 603.2 — "when you cast this spell": this card's own cast.
            condition: new EventTriggerCondition<SpellCastEvent>(
                static (e, ability) => ReferenceEquals(e.Spell.Card, ability.Source)),
            effects: new IEffect[]
            {
                new Effect(
                    $"{CardName} — target opponent exiles top {ExileCount}, then you may put any " +
                    "number of land cards that player owns from exile onto the battlefield under your control",
                    static rc => ResolveCastTriggerAsync(rc)),
            },
            activeZones: new[] { ZoneType.Stack },
            targetRequests: new[]
            {
                new TargetRequest(
                    Description: "target opponent",
                    MinTargets: 1,
                    MaxTargets: 1,
                    LegalCandidates: Array.Empty<object>(),
                    Intent: BotIntent.Mill),
            }));

        return card;
    }

    private static async ValueTask ResolveCastTriggerAsync(ResolutionContext rc)
    {
        var controller = rc.Controller;
        // CR 608.2b — no opponent stands in for a target that is gone.
        if (ContextOpponents.Target(rc.ChosenTargets, controller) is not { } opponent) return;

        // "exiles the top four cards of their library": fewer if it is short.
        if (ResolvingGame.Services(rc)?.Zones is not { } zones) return;
        foreach (var top in opponent.Zones.Library.GetCards().Take(ExileCount).ToList())
        {
            await zones.MoveCardAsync(top, ZoneType.Library, ZoneType.Exile, rc).ConfigureAwait(false);
        }

        // "any number of land cards that player owns from exile": every land
        // card of theirs in exile, whatever exiled it.
        var lands = opponent.Zones.Exile.GetCards()
            // CR 406.3 — a card exiled face down has no characteristics: not a land card.
            .Where(c => c is not Card { IsExiledFaceDown: true })
            .Where(c => ReferenceEquals(c.Owner, opponent) && CurrentTypes.HasType(c, CardType.Land))
            .ToList();
        if (lands.Count == 0 || rc.AgentFor(controller) is not { } agent || rc.Game is null) return;

        var chosen = await agent.ChooseAsync(
            rc.Game,
            new ChoiceRequest(
                Kind: ChoiceKind.PickN,
                Description: $"{CardName}: put any number of these land cards onto the battlefield under your control",
                Min: 0,
                Max: lands.Count,
                Candidates: lands.Cast<object>().ToList(),
                Intent: BotIntent.Ramp,
                Optional: true),
            rc.Ct).ConfigureAwait(false);

        foreach (var land in chosen.OfType<ICard>().Distinct().Where(lands.Contains))
        {
            if (land.Zone != ZoneType.Exile) continue;
            await ZoneService.PutOntoBattlefieldAsync(land, controller, rc, zones).ConfigureAwait(false);
        }
    }
}
