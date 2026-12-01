using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.Players.Agents;

/// <summary>
/// #4145, the class: every implemented activated ability whose cost
/// sacrifices a creature the player chooses is judged by
/// <see cref="CreatureSacrificeActivationPolicy"/>: what it gives up against
/// what its effect gains. The exception is an ability whose effect the policy
/// cannot read yet; those are listed here, and the bot's generic projection
/// scores them. The list is shrink-only.
/// </summary>
public sealed class CreatureSacrificeActivationPolicyGuardTests
{
    /// <summary>Abilities the policy does not read, by card, with what their
    /// effect does.</summary>
    private static readonly Dictionary<string, string> NotJudged = new(StringComparer.Ordinal)
    {
        // "Sacrifice an artifact": judged as a creature cost only on a board
        // whose artifacts are all creatures (here, itself).
        ["Arcbound Ravager"] = "a +1/+1 counter on itself, from an artifact",
        ["Goblin Trashmaster"] = "destroys target artifact",
        ["Pashalik Mons"] = "creates two Goblin tokens",
        ["Prime Speaker Vannifar"] = "tutors a creature onto the battlefield",
        ["Priest of Forgotten Gods"] = "edict, life loss, mana and a draw (two sacrifices)",
        ["Witch's Oven"] = "creates Food",
    };

    private static List<(string Card, ActivatedAbility Ability, Player Alice, Player[] Players)> Abilities()
    {
        var repo = new EmbeddedCardRepository();
        var found = new List<(string, ActivatedAbility, Player, Player[])>();
        foreach (var entity in repo.Search(q: null, implementedOnly: true, limit: 100_000))
        {
            var alice = new Player("Alice");
            var bob = new Player("Bob");
            var players = new[] { alice, bob };
            var services = GameServices.Scratch(() => players);
            ICard Build(string name, Player owner) => DeckCardBuilder.Build(name, owner, repo, services.Replacements,
                services.Effects, services.Triggers, services.Zones, services.EventBus,
                routeThroughNamedFactories: true, services: services);
            ICard card;
            try { card = Build(entity.Name, alice); }
            catch (ArgumentException) { continue; }
            var abilities = card.Abilities.OfType<ActivatedAbility>()
                .Where(a => a.Costs.OfType<ISacrificeChoiceCost>().Any()).ToList();
            if (abilities.Count == 0) continue;
            // Fodder of each creature type the pool's costs name.
            foreach (var name in new[] { "Grizzly Bears", "Goblin Guide", "Llanowar Elves" })
            {
                var c = Build(name, alice);
                c.SetZone(ZoneType.Battlefield);
                alice.Zones.Battlefield.AddCard(c);
            }
            card.SetZone(ZoneType.Battlefield);
            alice.Zones.Battlefield.AddCard(card);
            foreach (var a in abilities) found.Add((entity.Name, a, alice, players));
        }
        return found;
    }

    [Fact]
    public void EveryCreatureSacrificeAbility_IsJudgedByThePolicy_OrListed()
    {
        var creatureCosts = Abilities()
            .Where(x => CreatureSacrificeActivationPolicy.CreatureCost(x.Ability, x.Alice) != null)
            .ToList();
        creatureCosts.Select(x => x.Card).Should().Contain(["Yawgmoth, Thran Physician", "Goblin Bombardment", "Viscera Seer", "Vampiric Rites"]);

        var notJudged = creatureCosts
            .Where(x => CreatureSacrificeActivationPolicy.Net(x.Ability, x.Alice, x.Players) is null)
            .Select(x => x.Card).Distinct().OrderBy(n => n, StringComparer.Ordinal).ToList();

        notJudged.Except(NotJudged.Keys).Should().BeEmpty("a creature-sacrifice ability is weighed by the policy (#4145)");
        NotJudged.Keys.Except(notJudged).Should().BeEmpty("a listed ability now judged leaves the list (shrink-only)");
    }
}
