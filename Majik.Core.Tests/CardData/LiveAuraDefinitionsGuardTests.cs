using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// #4191 guard: every implemented Aura in the pool, built the way a live
/// game builds it, gets a live cast definition. That definition has one
/// target request that offers a legal permanent (CR 303.4a), and its
/// resolution attaches the Aura to the chosen target (CR 303.4f). The
/// exceptions list is shrink-only, and each entry names an item.
/// </summary>
public class LiveAuraDefinitionsGuardTests
{
    /// <summary>Auras without a live definition yet. Shrink-only.</summary>
    private static readonly Dictionary<string, string> NotYet = new(StringComparer.Ordinal)
    {
        // "Enchant player": a Curse targets a player, not a permanent.
        ["Trespasser's Curse"] = "#4207",
    };

    private static IReadOnlyList<CardEntity> ImplementedAuras()
    {
        var repo = new EmbeddedCardRepository();
        return repo.Search(q: null, implementedOnly: true, limit: 100_000, types: new[] { "Enchantment" })
            .Where(e => e.TypeLine?.Contains("Aura", StringComparison.Ordinal) == true)
            .ToList();
    }

    [Fact]
    public async Task EveryImplementedAura_HasALiveDefinition_ThatAttachesToItsTarget()
    {
        var repo = new EmbeddedCardRepository();
        var auras = ImplementedAuras();
        auras.Should().NotBeEmpty();
        var missing = new List<string>();
        var attached = 0;

        foreach (var entity in auras)
        {
            var alice = new Player("Alice");
            var bob = new Player("Bob");
            var players = new[] { alice, bob };
            var factory = new ScryfallCardFactory(repo, players: () => players);

            // A board where any enchant restriction finds a candidate: a
            // creature, a Forest, an Island, an artifact creature, on each side.
            foreach (var p in players)
            {
                foreach (var name in new[] { "Grizzly Bears", "Forest", "Island", "Ornithopter", "Plains" })
                {
                    var c = factory.Create(name, p);
                    c.SetZone(ZoneType.Battlefield);
                    p.Zones.Battlefield.AddCard(c);
                }
            }

            var aura = factory.Create(entity.Name, alice);
            aura.SetZone(ZoneType.Stack);
            var definition = factory.LookupSpellDefinition(entity.Name, alice, raw => raw, stack: null, card: aura);
            if (definition is null || definition.TargetRequests.Count != 1)
            {
                missing.Add(entity.Name);
                continue;
            }
            // Some restrictions find nothing on this board (Daybreak Coronet:
            // a creature already enchanted); the target request still exists.
            if (definition.TargetRequests[0].LegalCandidates.Count == 0) continue;
            attached++;

            var target = definition.TargetRequests[0].LegalCandidates.OfType<Permanent>().First();
            var targets = new[] { (IReadOnlyList<object>)new object[] { target } };
            var effects = definition.EffectFactory(new Majik.Core.Game.ChosenSpellParams(
                ModeIndex: null, X: null, Targets: targets, Mana: Majik.Core.Players.Agents.ManaPayment.Empty));
            foreach (var e in effects)
                await e.ExecuteAsync(Majik.Core.Abilities.ResolutionContext.For(alice, agent: null, game: null, chosenTargets: targets));
            ((Permanent)aura).AttachedTo.Should().BeSameAs(target, $"{entity.Name} attaches to its target on resolution");
        }

        attached.Should().BeGreaterThan(20, "most Auras find a target on the board and are checked attaching");
        missing.Where(n => !NotYet.ContainsKey(n)).Should().BeEmpty("every implemented Aura is cast with its enchant target (CR 303.4a)");
        NotYet.Keys.Should().BeSubsetOf(missing, "an Aura that now has a live definition leaves the list (shrink-only)");
    }

    /// <summary>
    /// The Aura gap list the playability predicate reads (#4202) names only
    /// implemented Auras, quotes a line of each one's printed text, and keeps
    /// the curse that has no live cast (#4207) in step with the list above.
    /// </summary>
    [Fact]
    public void AuraGaps_NameImplementedAuras_ByAPrintedLine()
    {
        var auras = ImplementedAuras().ToDictionary(e => e.Name, StringComparer.Ordinal);
        foreach (var (name, gap) in AuraGaps.Lines)
        {
            auras.Should().ContainKey(name, "a gap names an implemented Aura");
            var quoted = gap.Text.Split('"')[0].Trim().TrimEnd('.');
            (auras[name].OracleText ?? "").Should().Contain(quoted, $"{name}'s gap quotes its printed text");
            gap.Issue.Should().BeOneOf(4206, 4207);
        }
        NotYet.Keys.Should().BeSubsetOf(AuraGaps.Lines.Keys, "an Aura with no live cast is also refused by name");
    }

    /// <summary>
    /// The implemented Auras that are playable, each with the real-game test
    /// in <c>Majik.Core.Api.Tests/DeckCardBehaviour/AuraSpellsInAGameTests</c>
    /// that proves every printed line. An Aura is here only with such a test.
    /// </summary>
    private static readonly Dictionary<string, string> ProvenInARealGame = new(StringComparer.Ordinal)
    {
        ["All That Glitters"] = "AllThatGlitters_PumpsPerArtifactAndEnchantment",
        ["Curiosity"] = "Curiosity_AsksYouMay_AndDrawsOnYes + Curiosity_OnAnOpponentsCreature_DoesNotTriggerWhenItDamagesYou",
        ["Dead Weight"] = "DeadWeight_KillsATwoTwo",
        ["Ethereal Armor"] = "EtherealArmor_PumpsPerEnchantment_AndGrantsFirstStrike",
        ["Madcap Skills"] = "MadcapSkills_PumpsAndGrantsMenace",
    };

    /// <summary>
    /// Owner rule (a card run only in part is refused): every implemented
    /// Aura is either refused by name (<see cref="AuraGaps.Lines"/>) or proved
    /// line by line in a real game, never both and never neither. A new Aura
    /// factory fails here until it is listed or proved.
    /// </summary>
    [Fact]
    public void EveryImplementedAura_IsRefusedByName_OrProvedInARealGame()
    {
        var implemented = ImplementedAuras().Select(e => e.Name).ToHashSet(StringComparer.Ordinal);
        var neither = implemented.Where(n => !AuraGaps.Lines.ContainsKey(n) && !ProvenInARealGame.ContainsKey(n)).ToList();
        neither.Should().BeEmpty("an Aura is playable only when every printed line is proved in a real game");
        AuraGaps.Lines.Keys.Intersect(ProvenInARealGame.Keys).Should().BeEmpty("a proved Aura leaves the gap list");
        ProvenInARealGame.Keys.Should().BeSubsetOf(implemented);
    }

    /// <summary>Every Aura factory with a cast-time definition
    /// (<c>BuildSpellDefinition</c>) and a card in the pool is used by the
    /// live cast path. (Animate Dead has a factory but is not in the Modern
    /// pool.)</summary>
    [Fact]
    public void EveryAuraFactoryWithASpellDefinition_IsInTheLiveRegistry()
    {
        var repo = new EmbeddedCardRepository();
        var missing = typeof(LiveAuraDefinitions).Assembly.GetTypes()
            .Where(t => t.Namespace == "Majik.Core.CardData.Factories"
                && t.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
                    .Any(m => m.Name == "BuildSpellDefinition" && m.GetParameters().FirstOrDefault()?.ParameterType == typeof(Enchantment)))
            .SelectMany(t => t.GetCustomAttributes(typeof(Majik.Core.CardData.Factories.CardNameAttribute), false)
                .Cast<Majik.Core.CardData.Factories.CardNameAttribute>().Select(a => a.Name))
            .Where(n => repo.GetByName(n) is not null && !LiveAuraDefinitions.Names.Contains(n))
            .ToList();
        missing.Should().BeEmpty();
    }
}
