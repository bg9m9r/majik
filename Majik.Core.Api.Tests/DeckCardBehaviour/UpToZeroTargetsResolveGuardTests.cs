using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Dtos;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Targeting;
using Majik.Core.Zones;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4921 — the class guard for what "up to N target" does when no target is
/// chosen (CR 115.1b, 601.2c, 608.2b): the part of the effect that acts on the
/// target does nothing. <see cref="UpToTargetsGuardTests"/> proves the prompt
/// takes zero targets; this proves the resolution.
/// <para>Over every implemented card, built through the deck path and put in a
/// game with creatures, lands, an artifact, an enchantment, a planeswalker and
/// cards in every graveyard and hand on both sides: each spell, activated,
/// loyalty and triggered ability with an "up to …" / "any number of …" target
/// requirement resolves with that requirement answered with no target (a
/// required one beside it gets a legal target). Nothing that was a legal
/// candidate of the declined requirement may change: zone, controller,
/// counters, tapped, damage, power and toughness, keywords, life, hand.</para>
/// <para>A change that the card's other text makes is listed in
/// <see cref="ChangedByOtherText"/> with the printed words that make it.</para>
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class UpToZeroTargetsResolveGuardTests(ITestOutputHelper output)
{
    private static readonly EmbeddedCardRepository Repo = new();

    private static readonly Regex UpToWording = new(@"\b(?:up\s+to|any\s+number\s+of)\b", RegexOptions.IgnoreCase);

    /// <summary>Cases whose candidates change with no target chosen because of
    /// text that does not use the target ("card | ability"), with that text.
    /// An entry that no longer changes anything must leave.</summary>
    private static readonly Dictionary<string, string> ChangedByOtherText = new(StringComparer.Ordinal)
    {
    };

    private static readonly string[] BoardPermanents =
        ["Grizzly Bears", "Centaur Courser", "Ornithopter", "Forest", "Swamp", "Pithing Needle", "Oblivion Ring", "Jace Beleren"];
    private static readonly string[] BoardGraveyard =
        ["Grizzly Bears", "Lightning Bolt", "Forest", "Pithing Needle", "Oblivion Ring", "Divination"];
    private static readonly string[] BoardHand = ["Lightning Bolt", "Grizzly Bears"];

    private enum Kind { Spell, Activated, Loyalty, Triggered }

    /// <summary>One "up to" requirement: the card, where it sits, and which request.</summary>
    private sealed record Case(string Card, Kind Kind, int Ability, int Request, string Description)
    {
        public string Key => $"{Card} | {Kind} {Ability}: {Description}";
    }

    private sealed record Outcome(Case Case, string? NotJudged, IReadOnlyList<string> Changes);

    private static LiveTable TableWith(string card, out ICard built)
    {
        var shell = DeckCardShellBuilder.Build(Repo.GetByName(card)!);
        var spell = shell.HasType(CardType.Instant) || shell.HasType(CardType.Sorcery);
        // The card rides in the library and is found there as the one card
        // that is not a Wastes: a built card may not carry the name asked for
        // (a split or double-faced card).
        var t = LiveTable.Create(
            new Seat(Hand: BoardHand, Battlefield: BoardPermanents, Graveyard: BoardGraveyard, Library: [card], Wastes: 10),
            new Seat(Hand: BoardHand, Battlefield: BoardPermanents, Graveyard: BoardGraveyard, Wastes: 10));
        var library = t.Alice.Zones.Library.GetCards().ToList();
        built = library.FirstOrDefault(c => c.Name != "Wastes") ?? library[0];
        t.Alice.Zones.Library.RemoveCard(built);
        StartingPosition.Put(t.Facade, t.Alice, built, spell ? ZoneType.Hand : ZoneType.Battlefield);
        return t;
    }

    private static GameContext ContextOf(LiveTable t) =>
        new(t.Alice, new[] { t.Alice, t.Bob }, t.Alice, 1,
            Majik.Core.StateMachine.StepStateType.PreCombatMain, t.Alice.Game!.Services.Stack);

    private static bool IsUpTo(TargetRequest r) => UpToWording.IsMatch(r.Description ?? "") && r.MinTargets == 0 && r.MaxTargets > 0;

    private static IReadOnlyList<TargetRequest> RequestsOf(IAbility a) => a switch
    {
        ActivatedAbility x => x.TargetRequests,
        LoyaltyAbility l => l.TargetRequests,
        TriggeredAbility tr => tr.TargetRequests,
        _ => Array.Empty<TargetRequest>(),
    };

    private static Kind KindOf(IAbility a) => a switch
    {
        ActivatedAbility => Kind.Activated,
        LoyaltyAbility => Kind.Loyalty,
        _ => Kind.Triggered,
    };

    private static SpellDefinition? DefinitionOf(ICard card, Player caster)
    {
        if (!card.HasType(CardType.Instant) && !card.HasType(CardType.Sorcery)) return null;
        try { return SpellDefinitionResolverFactory.Create(Repo)?.Invoke(card, caster, null); }
        catch { return null; }
    }

    private static List<Case> CasesOf(string name)
    {
        var t = TableWith(name, out var card);
        var found = new List<Case>();
        for (var i = 0; i < card.Abilities.Count; i++)
        {
            var reqs = RequestsOf(card.Abilities[i]);
            for (var j = 0; j < reqs.Count; j++)
                if (IsUpTo(reqs[j])) found.Add(new Case(name, KindOf(card.Abilities[i]), i, j, reqs[j].Description));
        }
        if (DefinitionOf(card, t.Alice) is { } def)
            for (var j = 0; j < def.TargetRequests.Count; j++)
                if (IsUpTo(def.TargetRequests[j])) found.Add(new Case(name, Kind.Spell, 0, j, def.TargetRequests[j].Description));
        return found;
    }

    private static Guid? IdOf(object o) => o switch
    {
        ICard c => c.InstanceId,
        Player p => p.Id,
        _ => null,
    };

    /// <summary>Everything a client is told about each card and player, by id.</summary>
    private static Dictionary<Guid, string> Seen(LiveTable t)
    {
        var seen = new Dictionary<Guid, string>();
        foreach (var p in t.Facade.GetState().Players)
        {
            seen[p.Id] = $"{p.Name}: life {p.Life}, hand {p.Hand.Cards.Count}, library {p.Library.Cards.Count}, lost {p.HasLost}";
            foreach (var (zone, cards) in new[]
                     {
                         ("hand", p.Hand), ("battlefield", p.Battlefield), ("graveyard", p.Graveyard),
                         ("library", p.Library), ("exile", p.Exile),
                     })
                foreach (var c in cards.Cards)
                    seen[c.InstanceId] = $"{c.Name} in {p.Name}'s {zone}: {JsonSerializer.Serialize(c)}";
        }
        return seen;
    }

    private static async Task<Outcome> RunAsync(Case c)
    {
        var t = TableWith(c.Card, out var card);
        var ctx = ContextOf(t);
        var agent = new DeterministicBotAgent();
        var def = c.Kind == Kind.Spell ? DefinitionOf(card, t.Alice) : null;
        var ability = c.Kind == Kind.Spell ? null : card.Abilities[c.Ability];
        var requests = def?.TargetRequests ?? RequestsOf(ability!);
        var modal = def is { Modes.Count: > 0 };
        var mode = modal ? requests[c.Request].ModeIndex ?? c.Request : (int?)null;
        var chooser = new TargetChooser(t.Alice, card, SourceIsSpell: c.Kind == Kind.Spell);

        // The declined requirement gets no target; so does every other "up to"
        // one. A required one beside it gets its first legal candidates.
        var chosen = new List<IReadOnlyList<object>>();
        var declined = new HashSet<Guid>();
        for (var j = 0; j < requests.Count; j++)
        {
            var r = requests[j];
            var pool = TargetEvaluator.Candidates(r.Spec, ctx, chooser);
            if (IsUpTo(r) || (modal && j != c.Request))
            {
                chosen.Add(Array.Empty<object>());
                if (IsUpTo(r)) foreach (var o in pool) if (IdOf(o) is { } id) declined.Add(id);
                continue;
            }
            if (pool.Count < r.MinTargets) return new Outcome(c, $"no legal target on this board for required '{r.Description}'", []);
            chosen.Add(pool.Take(r.MinTargets).ToList());
        }
        if (declined.Count == 0) return new Outcome(c, "no candidate on this board", []);

        var before = Seen(t);
        try
        {
            switch (ability)
            {
                case ActivatedAbility aa:
                    aa.SetChosenTargets(chosen);
                    await aa.ResolveAsync(agent, ctx);
                    break;
                case TriggeredAbility ta:
                    ta.SetChosenTargets(chosen);
                    await ta.ResolveAsync(agent, ctx);
                    break;
                case LoyaltyAbility la:
                    foreach (var e in la.Effects)
                        await e.ExecuteAsync(ResolutionContext.For(t.Alice, agent, ctx, chosen, source: card as Permanent));
                    break;
                default:
                    var effects = def!.EffectFactory(new ChosenSpellParams(
                        mode, def.HasVariableX ? 1 : null, chosen, ManaPayment.Empty,
                        AllPlayers: new[] { t.Alice, t.Bob },
                        ModeIndexes: mode is { } m ? new[] { m } : null,
                        Caster: t.Alice));
                    foreach (var e in effects)
                        await e.ExecuteAsync(ResolutionContext.For(t.Alice, agent, ctx, chosen, chosenX: def.HasVariableX ? 1 : null, sourceCard: card));
                    break;
            }
        }
        catch (Exception ex)
        {
            return new Outcome(c, $"threw {ex.GetType().Name}: {ex.Message.Split('\n')[0]}", []);
        }
        var after = Seen(t);

        var changes = declined
            .Where(id => before.GetValueOrDefault(id) != after.GetValueOrDefault(id))
            .Select(id => $"{before.GetValueOrDefault(id) ?? "(not seen)"}  ==>  {after.GetValueOrDefault(id) ?? "(gone)"}")
            .Order(StringComparer.Ordinal).ToList();
        return new Outcome(c, null, changes);
    }

    [Fact]
    public async Task EveryUpToRequirement_ResolvedWithNoTarget_ChangesNoneOfItsCandidates()
    {
        var cases = ImplementedCardNames.All.Order(StringComparer.Ordinal)
            .Where(n => Repo.GetByName(n) != null)
            .SelectMany(CasesOf).ToList();
        var outcomes = new List<Outcome>();
        foreach (var c in cases) outcomes.Add(await RunAsync(c));

        var judged = outcomes.Where(o => o.NotJudged is null).ToList();
        output.WriteLine($"CLASS up-to requirements {cases.Count} on {cases.Select(c => c.Card).Distinct().Count()} cards; " +
            $"resolved with no target {judged.Count}; not judged {outcomes.Count - judged.Count}");
        foreach (var o in outcomes.Where(o => o.NotJudged is not null))
            output.WriteLine($"NOT JUDGED {o.Case.Key}: {o.NotJudged}");
        foreach (var o in judged.Where(o => o.Changes.Count > 0))
        {
            output.WriteLine($"CHANGED {o.Case.Key}");
            foreach (var line in o.Changes) output.WriteLine($"    {line}");
        }

        cases.Count.Should().BeGreaterThan(20, "the scan must reach the class");
        judged.Count.Should().BeGreaterThan(cases.Count * 2 / 3, "most of the class resolves on this board");

        var changed = judged.Where(o => o.Changes.Count > 0).Select(o => o.Case.Key).ToList();
        changed.Except(ChangedByOtherText.Keys).Should().BeEmpty(
            "CR 115.1b, 608.2b — with no target chosen, nothing is done to anything the requirement could have targeted");
        ChangedByOtherText.Keys.Except(changed).Should().BeEmpty("an entry that no longer changes anything leaves the list");
    }
}
