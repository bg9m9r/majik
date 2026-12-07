using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4349 — the class guard for "up to N target" (CR 115.1b, 601.2c, 602.2b):
/// over every implemented card, built through the deck path, every target
/// requirement of its spell, activated, loyalty and triggered abilities that
/// reads "up to …" or "any number of …" takes zero targets, and the targets
/// prompt the engine raises for it says so (<see cref="Dtos.TargetsViewDto.MinTargets"/>
/// = 0). And every implemented card whose printed text says "up to N target"
/// has at least one such requirement. Resolution-time target prompts raised
/// inside an effect body are not on the built card and are not seen here.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class UpToTargetsGuardTests(ITestOutputHelper output)
{
    private static readonly EmbeddedCardRepository Repo = new();

    private static readonly Regex UpToWording = new(@"\b(?:up\s+to|any\s+number\s+of)\b", RegexOptions.IgnoreCase);

    /// <summary>"up to one target", "up to two other target", "up to X target", "any number of target".</summary>
    private static readonly Regex PrintedUpTo = new(
        @"\b(?:up\s+to\s+(?:one|two|three|four|five|six|seven|eight|nine|ten|x|\d+)|any\s+number\s+of)\s+(?:other\s+)?target",
        RegexOptions.IgnoreCase);

    /// <summary>Cards that print "up to N target" but are known not to carry an
    /// optional requirement yet, each with its open issue. Shrink-only.</summary>
    private static readonly Dictionary<string, string> KnownGaps = new(StringComparer.Ordinal)
    {
        // Requirement built with a minimum of 1 (or below the printed maximum).
        ["Brago, King Eternal"] = "Majik-Gaming-LLC/majik#4797",
        ["Pyrokinesis"] = "Majik-Gaming-LLC/majik#4797",
        ["Conjurer's Bauble"] = "Majik-Gaming-LLC/majik#4353",
        ["Life from the Loam"] = "Majik-Gaming-LLC/majik#4353",
        ["Phelia, Exuberant Shepherd"] = "Majik-Gaming-LLC/majik#4353",
        ["Subtlety"] = "Majik-Gaming-LLC/majik#4353",
        ["Sword of Hearth and Home"] = "Majik-Gaming-LLC/majik#4353",
        ["Thraben Charm"] = "Majik-Gaming-LLC/majik#4353",
        // Not chosen through a target requirement on the built card.
        ["Demilich"] = "Majik-Gaming-LLC/majik#4353",
        ["Kraul Harpooner"] = "Majik-Gaming-LLC/majik#4353",
        ["Priest of Forgotten Gods"] = "Majik-Gaming-LLC/majik#4353",
        ["Slogurk, the Overslime"] = "Majik-Gaming-LLC/majik#4353",
        ["Territorial Kavu"] = "Majik-Gaming-LLC/majik#4353",
        ["The Huntsman's Redemption"] = "Majik-Gaming-LLC/majik#4353",
        ["Ugin, Eye of the Storms"] = "Majik-Gaming-LLC/majik#4353",
        ["Wicked Wolf"] = "Majik-Gaming-LLC/majik#4353",
        ["Wrenn and Realmbreaker"] = "Majik-Gaming-LLC/majik#4353",
        // A modal mode's "up to one target" asked with a minimum of 1 once the
        // mode is chosen (its request does not read "up to", so AsChosenMode
        // raises it).
        ["Heritage Reclamation"] = "Majik-Gaming-LLC/majik#4353",
    };

    /// <summary>"Any number of targets" that must still be at least one, with
    /// the rule. Not gaps.</summary>
    private static readonly Dictionary<string, string> AtLeastOne = new(StringComparer.Ordinal)
    {
        // Damage divided among the targets: each gets at least 1, so there is at
        // least one target (CR 601.2d).
        ["Avacyn's Judgment"] = "CR 601.2d",
    };

    /// <summary>One target requirement of a built card. <paramref name="Modal"/>:
    /// it belongs to a modal spell's mode, whose request carries 0 until the
    /// mode is chosen and then demands <see cref="TargetRequest.AsChosenMode"/>'s
    /// minimum (SpellCastFlow).</summary>
    private sealed record Found(string Card, TargetRequest Request, bool Modal = false)
    {
        /// <summary>The fewest targets the requirement takes when it is asked.</summary>
        public TargetRequest Asked => Modal ? Request.AsChosenMode() : Request;
    }

    private static readonly Lazy<(IReadOnlyDictionary<string, ICard> Cards, Player Alice, Player Bob)> Live = new(() =>
    {
        var shells = new List<ICard>();
        foreach (var name in ImplementedCardNames.All.OrderBy(n => n, StringComparer.Ordinal))
        {
            var e = Repo.GetByName(name);
            if (e != null) shells.Add(DeckCardShellBuilder.Build(e));
        }
        var facade = GameFacade.Create("up-to-guard-A", "up-to-guard-B", shells, Array.Empty<ICard>(), cardRepo: Repo);
        var byName = new Dictionary<string, ICard>(StringComparer.Ordinal);
        foreach (var c in facade.Alice.Zones.GetZone(ZoneType.Library).GetCards()) byName.TryAdd(c.Name, c);
        return (byName, facade.Alice, facade.Bob);
    });

    private static IEnumerable<(TargetRequest Request, bool Modal)> RequestsOf(ICard card, Player caster,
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
            foreach (var r in reqs) yield return (r, false);
        }
        if (card.HasType(CardType.Instant) || card.HasType(CardType.Sorcery))
        {
            Majik.Core.Game.SpellDefinition? def = null;
            try { def = spells?.Invoke(card, caster, null); } catch { /* not bound here: seen by the cast tests */ }
            if (def != null) Interlocked.Increment(ref _spellsBound);
            foreach (var r in def?.TargetRequests ?? Array.Empty<TargetRequest>()) yield return (r, def!.Modes.Count > 0);
        }
    }

    private static int _spellsBound;

    private List<Found> AllRequests()
    {
        var (cards, alice, _) = Live.Value;
        var spells = SpellDefinitionResolverFactory.Create(Repo);
        _spellsBound = 0;
        var all = cards.Values.SelectMany(c => RequestsOf(c, alice, spells).Select(r => new Found(c.Name, r.Request, r.Modal))).ToList();
        output.WriteLine($"cards {cards.Count}, instants and sorceries bound {_spellsBound} of " +
            $"{cards.Values.Count(c => c.HasType(CardType.Instant) || c.HasType(CardType.Sorcery))}, target requirements {all.Count}");
        return all;
    }

    [Fact]
    public void EveryUpToRequirement_TakesZeroTargets_AndItsPromptSaysMinimumZero()
    {
        var (_, alice, bob) = Live.Value;
        var upTo = AllRequests().Where(f => UpToWording.IsMatch(f.Request.Description ?? "")).ToList();
        output.WriteLine($"CLASS up-to target requirements {upTo.Count} on {upTo.Select(f => f.Card).Distinct().Count()} cards");
        upTo.Count.Should().BeGreaterThan(20, "the scan must reach the class");

        // A modal mode's request is checked as it is asked once its mode is
        // chosen (Found.Asked): a PrintedMinTargets of 1 on an "up to" mode is
        // the same defect.
        var wrongMin = upTo.Where(f => f.Asked.MinTargets != 0 && !AtLeastOne.ContainsKey(f.Card))
            .Select(f => $"{f.Card}: '{f.Request.Description}' min {f.Asked.MinTargets}" +
                (f.Modal ? " when its mode is chosen" : "")).ToList();
        wrongMin.Should().BeEmpty("CR 115.1b — \"up to N\" and \"any number of\" targets allow zero");

        var badPrompt = new List<string>();
        foreach (var f in upTo)
        {
            var agent = new RemoteAgent(alice, _ => null, _ => null);
            var ctx = new Majik.Core.Game.GameContext(alice, new[] { alice, bob }, alice, 1,
                Majik.Core.StateMachine.StepStateType.PreCombatMain,
                alice.Game!.Services.Stack);
            // The prompt the engine raises offers the filtered live pool
            // (TargetCollection.OfferOnly); the count is the requirement's own.
            var req = f.Asked.OfferOnly(new object[] { bob });
            Majik.Core.Api.Dtos.TargetsViewDto? view = null;
            try
            {
                _ = agent.ChooseTargetsAsync(ctx, req);
                view = agent.PendingPayload?.TargetsView;
                agent.Submit(new ChooseTargetsCommand(Array.Empty<Guid>()) { PlayerId = alice.Id });
            }
            catch (Exception ex)
            {
                badPrompt.Add($"{f.Card}: '{f.Request.Description}' prompt or empty answer failed: {ex.Message}");
                continue;
            }
            var min = AtLeastOne.ContainsKey(f.Card) ? req.MinTargets : 0;
            if (view is null || view.MinTargets != min || view.MaxTargets != f.Request.MaxTargets)
                badPrompt.Add($"{f.Card}: '{f.Request.Description}' prompt says {view?.MinTargets}..{view?.MaxTargets}");
        }
        badPrompt.Should().BeEmpty("the targets prompt says the requirement may take zero targets, and accepts none");
    }

    [Fact]
    public void EveryImplementedCardPrintingUpToNTarget_HasAnOptionalRequirement()
    {
        var byCard = AllRequests().GroupBy(f => f.Card).ToDictionary(g => g.Key, g => g.Select(f => f.Asked).ToList());
        var printed = Live.Value.Cards.Keys
            .Where(n => PrintedUpTo.IsMatch(Repo.GetByName(n)?.OracleText ?? ""))
            .Order(StringComparer.Ordinal).ToList();
        output.WriteLine($"CLASS implemented cards printing \"up to N target\": {printed.Count}");
        printed.Count.Should().BeGreaterThan(20, "the scan must reach the class");

        bool Optional(string n) => byCard.TryGetValue(n, out var reqs) && reqs.Any(r => r.MinTargets == 0 && r.MaxTargets > 0);
        var missing = printed
            .Where(n => !KnownGaps.ContainsKey(n) && !AtLeastOne.ContainsKey(n) && !Optional(n))
            .ToList();
        foreach (var n in missing)
            output.WriteLine($"MISSING {n}: " + string.Join("; ", byCard.GetValueOrDefault(n)?.Select(r => $"'{r.Description}' {r.MinTargets}..{r.MaxTargets}") ?? ["no requirement on the built card"]));
        missing.Should().BeEmpty("a card printing \"up to N target\" carries a requirement that takes zero targets");
        KnownGaps.Keys.Except(printed).Should().BeEmpty("an entry for a card no longer in the class leaves the list");
        KnownGaps.Keys.Where(Optional).Should().BeEmpty("a fixed gap leaves the list (shrink-only)");
    }
}
