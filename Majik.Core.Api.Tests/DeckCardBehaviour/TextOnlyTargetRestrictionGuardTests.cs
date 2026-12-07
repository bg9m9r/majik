using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Targeting;
using Majik.Core.Zones;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4369 — the class guard for target requirements that carry their printed
/// restriction only as text (CR 115.1, 601.2c, 608.2b). A target request built
/// with no candidate pool and no gatherer is offered the pool
/// <see cref="TargetCandidateService.GatherCandidates"/> reads from its
/// description; a restriction word the reader does not understand ("power or
/// toughness 1 or less", "sorcery spell") was silently dropped, so every
/// creature or every spell was offered and the cast then did nothing (Warping
/// Wail). Over every implemented card, built through the deck path, every such
/// request of its spell, activated, loyalty and triggered abilities must be
/// fully read by <see cref="TargetCandidateService.UnreadRestriction"/>, or be
/// on the shrink-only list below with its open issue. Resolution-time prompts
/// raised inside an effect body are not on the built card and are not seen here.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class TextOnlyTargetRestrictionGuardTests(ITestOutputHelper output)
{
    private static readonly EmbeddedCardRepository Repo = new();

    /// <summary>"Card|description" of requests whose restriction the reader
    /// cannot express yet, each with its open issue. Shrink-only.</summary>
    private static readonly Dictionary<string, string> KnownUnread = new(StringComparer.Ordinal)
    {
        ["Misdirection|new target"] = "Majik-Gaming-LLC/majik#4797",
    };

    private static readonly Lazy<IReadOnlyDictionary<string, ICard>> Cards = new(() =>
    {
        var shells = new List<ICard>();
        foreach (var name in ImplementedCardNames.All.OrderBy(n => n, StringComparer.Ordinal))
        {
            var e = Repo.GetByName(name);
            if (e != null) shells.Add(DeckCardShellBuilder.Build(e));
        }
        var facade = GameFacade.Create("text-only-target-A", "text-only-target-B", shells, Array.Empty<ICard>(), cardRepo: Repo);
        var byName = new Dictionary<string, ICard>(StringComparer.Ordinal);
        foreach (var c in facade.Alice.Zones.GetZone(ZoneType.Library).GetCards()) byName.TryAdd(c.Name, c);
        return byName;
    });

    private static IEnumerable<TargetRequest> RequestsOf(ICard card, Player caster,
        Func<ICard, Player, Majik.Core.Stack.Stack?, Majik.Core.Game.SpellDefinition?>? spells)
    {
        foreach (var a in card.Abilities)
        {
            IReadOnlyList<TargetRequest> reqs = a switch
            {
                ActivatedAbility x => x.TargetRequests,
                LoyaltyAbility l => l.TargetRequests,
                TriggeredAbility tr => tr.TargetRequests,
                _ => Array.Empty<TargetRequest>(),
            };
            foreach (var r in reqs) yield return r;
        }
        if (card.HasType(CardType.Instant) || card.HasType(CardType.Sorcery))
        {
            Majik.Core.Game.SpellDefinition? def = null;
            try { def = spells?.Invoke(card, caster, null); } catch { /* not bound here: seen by the cast tests */ }
            foreach (var r in def?.TargetRequests ?? Array.Empty<TargetRequest>()) yield return r;
        }
    }

    /// <summary>The class: every request with no pool of its own and no
    /// gatherer, so its pool is read from its description, as "Card|description".</summary>
    public static List<(string Card, string Description)> Inventory()
    {
        var cards = Cards.Value;
        var caster = cards.Values.First().Owner!;
        var spells = SpellDefinitionResolverFactory.Create(Repo);
        return cards.Values
            .SelectMany(c => RequestsOf(c, caster, spells).Select(r => (Card: c.Name, Request: r)))
            .Where(x => x.Request.LegalCandidates.Count == 0
                && x.Request.CandidateGatherer is null && x.Request.RebindableGatherer is null
                && x.Request.MaxTargets > 0)
            .Select(x => (x.Card, x.Request.Description ?? string.Empty))
            .Distinct()
            .OrderBy(x => x.Card, StringComparer.Ordinal)
            .ToList();
    }

    [Fact]
    public void EveryTextOnlyTargetRestriction_IsReadIntoTheCandidatePool()
    {
        var all = Inventory();
        var unread = all
            .Select(x => (x.Card, x.Description, Unread: TargetCandidateService.UnreadRestriction(x.Description)))
            .Where(x => x.Unread != null)
            .ToList();

        output.WriteLine($"CLASS text-only target requests {all.Count} on {all.Select(x => x.Card).Distinct().Count()} cards; unread {unread.Count}");
        foreach (var x in unread) output.WriteLine($"UNREAD {x.Card}|{x.Description}  [{x.Unread}]");

        var keys = unread.Select(x => $"{x.Card}|{x.Description}").ToList();
        keys.Except(KnownUnread.Keys).Should().BeEmpty(
            "CR 115.1 / 601.2c — a printed target restriction is applied to the candidate pool, not only at resolution");
        KnownUnread.Keys.Except(keys).Should().BeEmpty("a fixed request leaves the shrink-only list");
    }
}
