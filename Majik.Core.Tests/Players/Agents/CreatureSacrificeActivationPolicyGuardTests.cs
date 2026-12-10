using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Majik.TestSupport;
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
[Trait("Category", "Guard")]
public sealed class CreatureSacrificeActivationPolicyGuardTests
{
    /// <summary>Abilities the policy does not read, by card, with what their
    /// effect does.</summary>
    private static readonly Dictionary<string, string> NotJudged = new(StringComparer.Ordinal)
    {
        // "Sacrifice an artifact": judged as a creature cost only on a board
        // whose artifacts are all creatures (here, itself).
        ["Arcbound Ravager"] = "a +1/+1 counter on itself, from an artifact",
        ["Bloodthrone Vampire"] = "gives itself +2/+2 until end of turn",
        ["Dross Hopper"] = "gives itself flying until end of turn",
        ["Goblin Sledder"] = "target creature gets +1/+1 until end of turn",
        ["Goblin Trashmaster"] = "destroys target artifact",
        ["Pashalik Mons"] = "creates two Goblin tokens",
        ["Prime Speaker Vannifar"] = "tutors a creature onto the battlefield",
        ["Priest of Forgotten Gods"] = "edict, life loss, mana and a draw (two sacrifices)",
        ["Witch's Oven"] = "creates Food",
    };

    /// <summary>Whether each creature-sacrifice ability of the pool is judged,
    /// by card: one game per card (built as a deck builds it), with fodder of
    /// each creature type the pool's costs name.</summary>
    private static List<(string Card, bool Judged)> CreatureSacrificeAbilities()
    {
        var repo = new EmbeddedCardRepository();
        var found = new List<(string, bool)>();
        foreach (var entity in repo.Search(q: null, implementedOnly: true, limit: 100_000))
        {
            using var game = new TestGame();
            var alice = game.Alice;
            ICard card;
            try { card = game.Game.CreateCard(alice, entity.Name); }
            catch (ArgumentException) { continue; }
            var abilities = card.Abilities.OfType<ActivatedAbility>()
                .Where(a => a.Costs.OfType<ISacrificeChoiceCost>().Any()).ToList();
            if (abilities.Count == 0) continue;
            foreach (var name in new[] { "Grizzly Bears", "Goblin Guide", "Llanowar Elves" })
                game.Place(alice, name, ZoneType.Battlefield);
            game.Place(alice, card, ZoneType.Battlefield);
            foreach (var a in abilities)
            {
                if (CreatureSacrificeActivationPolicy.CreatureCost(a, alice) is null) continue;
                found.Add((entity.Name, CreatureSacrificeActivationPolicy.Net(a, alice, game.Players) is not null));
            }
        }
        return found;
    }

    [Fact]
    public void EveryCreatureSacrificeAbility_IsJudgedByThePolicy_OrListed()
    {
        var creatureCosts = CreatureSacrificeAbilities();
        creatureCosts.Select(x => x.Card).Should().Contain(["Yawgmoth, Thran Physician", "Goblin Bombardment", "Viscera Seer", "Vampiric Rites"]);

        var notJudged = creatureCosts
            .Where(x => !x.Judged)
            .Select(x => x.Card).Distinct().OrderBy(n => n, StringComparer.Ordinal).ToList();

        notJudged.Except(NotJudged.Keys).Should().BeEmpty("a creature-sacrifice ability is weighed by the policy (#4145)");
        NotJudged.Keys.Except(notJudged).Should().BeEmpty("a listed ability now judged leaves the list (shrink-only)");
    }
}
