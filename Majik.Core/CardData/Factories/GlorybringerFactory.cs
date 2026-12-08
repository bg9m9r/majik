using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Combat;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Glorybringer (Amonkhet, {3}{R}{R}). Creature —
/// Dragon 4/4. Oracle text:
///   "Flying, haste
///    You may exert this creature as it attacks. When you do, it deals 4
///    damage to target non-Dragon creature an opponent controls. (An
///    exerted creature won't untap during your next untap step.)"
///
/// The base shape comes from the embedded JSON definition
/// (<c>glorybringer.json</c>); flying (CR 702.9), haste (CR 702.10) and the
/// exert ability are added here.
///
/// <b>Exert (CR 701.43d, 508.1g)</b> — an optional cost to attack
/// (<see cref="ExertAsItAttacksAbility"/>): the attacking player chooses it as
/// Glorybringer is declared as an attacker, and it is paid through
/// <see cref="ExertAction"/>. The "When you do" is its linked triggered
/// ability (CR 607.2h): it goes on the stack with the declaration's other
/// triggers, its "target non-Dragon creature an opponent controls" is chosen
/// then (CR 603.3d: with none it is removed), and on resolution Glorybringer
/// deals 4 damage to it (CR 120.3).
/// </summary>
[CardName("Glorybringer")]
public static class GlorybringerFactory
{
    public const string CardName = "Glorybringer";
    public const string Slug = "glorybringer";
    public const int Power = 4;
    public const int Toughness = 4;

    /// <summary>CR 120.3 — damage dealt by the linked "When you do" ability.</summary>
    public const int ExertDamage = 4;

    private const string WhenYouDo = "Glorybringer deals 4 damage to target non-Dragon creature an opponent controls";

    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var definition = CardDefinitionLoader.FromEmbeddedResource(Slug);
        var card = (Creature)CardDefinitionFactory.Build(definition, owner);

        // CR 702.9 / 702.10 — Flying + Haste keyword markers.
        card.AddAbility(new KeywordAbility("Flying", card, owner));
        card.AddAbility(new KeywordAbility("Haste", card, owner));

        // CR 701.43d — the optional cost to attack and its linked ability.
        card.AddAbility(new ExertAsItAttacksAbility(card, owner,
            "When you do, it deals 4 damage to target non-Dragon creature an opponent controls.",
            BotIntent.Removal,
            whenYouDo: new IEffect[]
            {
                Effect.WithContext(WhenYouDo, static rc =>
                {
                    if (rc.Source is not { } source) return;
                    if (rc.ChosenTargets.Count == 0 || rc.ChosenTargets[0].Count == 0) return;
                    if (rc.ChosenTargets[0][0] is not Permanent target) return;
                    // CR 120.3 — through the damage funnel (#3991).
                    Majik.Core.Primitives.Fx.DealDamageFrom(source, target, ExertDamage);
                }),
            },
            whenYouDoTargets: static (_, player) => new[] { NonDragonOpponentCreatureRequest(player) }));

        return card;
    }

    /// <summary>CR 115.1 — "target non-Dragon creature an opponent controls".</summary>
    private static TargetRequest NonDragonOpponentCreatureRequest(Player controller) => new(
        Description: WhenYouDo,
        MinTargets: 1,
        MaxTargets: 1,
        LegalCandidates: Array.Empty<object>(),
        Intent: BotIntent.Removal,
        CandidateGatherer: gameCtx => gameCtx.AllPlayers
            .SelectMany(p => p.Zones.Battlefield.GetCards())
            .Creatures()
            .Where(c => !CurrentTypes.HasSubtype(c, CardSubtype.Dragon) && !ReferenceEquals(c.Controller, controller))
            .Cast<object>()
            .ToList());
}
