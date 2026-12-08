using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Targeting;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4908 — the pool guard for the types a target requirement accepts (CR 115.1,
/// 205.2a, 205.4b, 601.2c). "Target artifact creature" names an object with
/// both types, "artifact or enchantment" one with either, "noncreature
/// artifact" one with the first and not the second. A reader that keeps one
/// word of the phrase offers targets the card forbids.
///
/// <para>Every playable card of the pool is built into a real game whose
/// battlefield, stack and graveyards hold one object of every combination of
/// types (<see cref="Zoo"/>). Each target requirement the built card carries
/// (its spell's, and its activated, loyalty and triggered abilities'), however
/// it finds its candidates (the engine's reading of the phrase, a template's
/// own gatherer, a filter key), is asked for its candidates, and what it is
/// offered is compared with what the card prints, read word by word by
/// <see cref="PrintedTargetPhrase"/>, which shares no code with the engine's
/// reader:</para>
/// <list type="bullet">
/// <item>nothing is offered that the printed phrase forbids;</item>
/// <item>when the phrase restricts by types and controller alone, everything
/// it allows is offered.</item>
/// </list>
/// <para>A requirement that fails makes its card refused
/// (<see cref="CardImplementation"/>): a card whose target cannot be read
/// exactly is not playable, a card of a built-in deck included (owner
/// decisions <c>Majik-Gaming/majik#4884</c> and <c>#4885</c>, 2026-12-07).
/// <see cref="KnownWrong"/> is empty and stays empty.</para>
/// <para>Target prompts raised inside an effect as it resolves are not on the
/// built card and are not seen here.</para>
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class TargetTypesMatchPrintedTextGuardTests(ITestOutputHelper output)
{
    /// <summary>"Card|description" of requirements that are offered something
    /// other than what the card prints. Empty: such a card is refused, never
    /// listed (Subtlety, Shadowspear and Umezawa's Jitte were refused under
    /// <c>Majik-Gaming/majik#4913</c>).</summary>
    private static readonly Dictionary<string, string> KnownWrong = new(StringComparer.Ordinal);

    /// <summary>"Card|description" of requirements this guard cannot judge from
    /// the type words alone, each checked by hand against the card's text.</summary>
    private static readonly Dictionary<string, string> JudgedByHand = new(StringComparer.Ordinal)
    {
        ["Echoing Return|target creature card and all other cards with the same name as that card from your graveyard"] =
            "the card prints \"target creature card ... from your graveyard\" with the graveyard after a second noun; only your graveyard is offered, as printed",
        ["O-Naginata|Attach to target creature you control"] =
            "\"Equip only to a creature with power 3 or greater\" narrows the equip target (CR 702.6a); the board has no such creature",
    };

    /// <summary>One object of the fixed board, and its printed characteristics.</summary>
    private sealed record Member(string Id, object Object, PrintedNoun Kind, bool Mine,
        HashSet<CardType> Types, HashSet<CardSupertype> Supertypes, HashSet<CardSubtype> Subtypes, bool Token);

    private static readonly string[] Permanents =
    {
        "Grizzly Bears", "Darksteel Relic", "Ornithopter", "Glorious Anthem", "Nyxborn Courser", "Forest",
        "Shivan Reef", "Darksteel Citadel", "Dryad Arbor", "Jace Beleren", "Isamaru, Hound of Konda",
        "Mox Opal", "Smuggler's Copter", "Bonesplitter",
    };

    private static readonly string[] Spells =
    {
        "Grizzly Bears", "Darksteel Relic", "Ornithopter", "Glorious Anthem", "Nyxborn Courser",
        "Jace Beleren", "Isamaru, Hound of Konda", "Shock", "Divination",
    };

    private static readonly string[] GraveyardCards =
    {
        "Grizzly Bears", "Darksteel Relic", "Ornithopter", "Glorious Anthem", "Nyxborn Courser", "Forest",
        "Shivan Reef", "Darksteel Citadel", "Jace Beleren", "Isamaru, Hound of Konda", "Shock", "Divination",
    };

    /// <summary>The fixed board: for each player, a permanent, a spell and a
    /// graveyard card of every combination of types the pool's target phrases
    /// tell apart, and a creature token.</summary>
    private static List<Member> Zoo(TestGame game)
    {
        var zoo = new List<Member>();
        foreach (var player in new[] { game.Alice, game.Bob })
        {
            var mine = ReferenceEquals(player, game.Alice);
            var who = mine ? "you" : "opp";
            foreach (var name in Permanents)
                zoo.Add(Describe($"{who}:permanent:{name}", game.Place(player, name), PrintedNoun.Permanent, mine));
            var token = (Permanent)game.Place(player, "Grizzly Bears");
            token.MarkAsToken();
            zoo.Add(Describe($"{who}:permanent:token Grizzly Bears", token, PrintedNoun.Permanent, mine));
            foreach (var name in GraveyardCards)
                zoo.Add(Describe($"{who}:card:{name}", game.Place(player, name, ZoneType.Graveyard), PrintedNoun.Card, mine));
            foreach (var name in Spells)
            {
                var spell = game.PushSpell(player, game.Game.CreateCard(player, name));
                zoo.Add(Describe($"{who}:spell:{name}", spell.Card, PrintedNoun.Spell, mine) with { Object = spell });
            }
            zoo.Add(new Member($"{who}:player", player, PrintedNoun.Player, mine, new(), new(), new(), false));
        }
        return zoo;
    }

    private static Member Describe(string id, ICard card, PrintedNoun kind, bool mine) => new(
        id, card, kind, mine,
        Enum.GetValues<CardType>().Where(card.HasType).ToHashSet(),
        Enum.GetValues<CardSupertype>().Where(card.HasSupertype).ToHashSet(),
        card.Subtypes.ToHashSet(),
        card is Permanent { IsToken: true });

    /// <summary>Whether the printed phrase allows <paramref name="m"/>, by its
    /// types and controller alone.</summary>
    private static bool Allows(PrintedTargetPhrase phrase, Member m)
    {
        foreach (var a in phrase.Alternatives)
        {
            var noun = a.Noun ?? PrintedNoun.Permanent;
            if (noun == PrintedNoun.AnyTarget)
            {
                // CR 115.4: a creature, a player, a planeswalker or a battle.
                if (m.Kind == PrintedNoun.Player) return true;
                if (m.Kind == PrintedNoun.Permanent
                    && (m.Types.Contains(CardType.Creature) || m.Types.Contains(CardType.Planeswalker))) return true;
                continue;
            }
            if (noun is PrintedNoun.Player or PrintedNoun.Opponent)
            {
                if (m.Kind == PrintedNoun.Player && (noun == PrintedNoun.Player || !m.Mine)) return true;
                continue;
            }
            if (noun != m.Kind) continue;
            if (phrase.Controller != 0 && m.Kind is PrintedNoun.Permanent or PrintedNoun.Spell
                && (phrase.Controller > 0) != m.Mine) continue;
            if (m.Kind == PrintedNoun.Card && phrase.GraveyardOwner != 0 && (phrase.GraveyardOwner > 0) != m.Mine) continue;
            if (a.Battle) continue;
            if (!a.Types.IsSubsetOf(m.Types) || a.NotTypes.Overlaps(m.Types)) continue;
            if (!a.Supertypes.IsSubsetOf(m.Supertypes) || a.NotSupertypes.Overlaps(m.Supertypes)) continue;
            if (!a.Subtypes.IsSubsetOf(m.Subtypes) || a.NotSubtypes.Overlaps(m.Subtypes)) continue;
            if ((a.Token && !m.Token) || (a.NotToken && m.Token)) continue;
            if (a.PermanentCard && (m.Types.Contains(CardType.Instant) || m.Types.Contains(CardType.Sorcery))) continue;
            return true;
        }
        return false;
    }

    public sealed record Finding(string Card, string Description, string How, string Verdict, string Detail, string Printed);

    private static IEnumerable<(string Kind, TargetRequest Request)> RequestsOf(ICard card, Player caster,
        Func<ICard, Player, Majik.Core.Stack.Stack?, Majik.Core.Game.SpellDefinition?>? spells,
        Majik.Core.Stack.Stack stack)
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
            foreach (var r in reqs) yield return (a.GetType().Name, r);
        }
        if (card.HasType(CardType.Instant) || card.HasType(CardType.Sorcery))
        {
            Majik.Core.Game.SpellDefinition? def = null;
            try { def = spells?.Invoke(card, caster, stack); } catch { /* not bound here: seen by the cast tests */ }
            foreach (var r in def?.TargetRequests ?? Array.Empty<TargetRequest>()) yield return ("Spell", r);
        }
    }

    /// <summary>Every target requirement of every playable card of the pool,
    /// judged against the card's printed target phrases.</summary>
    public static List<Finding> Judge()
    {
        var repo = EmbeddedCardRepository.Shared;
        var findings = new List<Finding>();
        var names = repo.Search(null, implementedOnly: false, int.MaxValue).Select(e => e.Name)
            .Where(n => NotRefusedForItsText(n) && Builds(repo.GetByName(n)!))
            .OrderBy(n => n, StringComparer.Ordinal).ToList();
        foreach (var chunk in names.Chunk(1500))
        {
            using var game = new TestGame(alice: new TestSeat(Deck: chunk));
            var zoo = Zoo(game);
            var spells = SpellDefinitionResolverFactory.Create(repo, game.Services);
            var ctx = game.Context(game.Alice);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var card in game.Alice.Zones.GetZone(ZoneType.Library).GetCards())
            {
                if (!seen.Add(card.Name) || !CardImplementation.IsPlayable(card, out _)) continue;
                var oracle = PrintedText(repo.GetByName(card.Name)!);
                var requests = RequestsOf(card, game.Alice, spells, game.Services.Stack).Where(r => r.Request.MaxTargets > 0).ToList();
                if (requests.Count == 0) continue;
                var phrases = PrintedTargetPhrase.AllIn(oracle);
                var printed = string.Join(" ; ", phrases.Select(p => p.TypeWords));

                var offered = new List<HashSet<string>>();
                foreach (var (_, request) in requests)
                {
                    IReadOnlyList<object> pool;
                    try { pool = TargetEvaluator.Candidates(request.Spec, ctx, new TargetChooser(game.Alice)); }
                    catch (Exception ex) { pool = Array.Empty<object>(); findings.Add(new(card.Name, request.Description, How(request), "THROWS", ex.GetType().Name, printed)); }
                    offered.Add(zoo.Where(m => pool.Any(o => Majik.Core.Stack.StackEntry.SameTarget(o, m.Object))).Select(m => m.Id).ToHashSet());
                }
                var allowed = phrases.Select(p => zoo.Where(m => Allows(p, m)).Select(m => m.Id).ToHashSet()).ToList();

                // Each requirement is one printed phrase, and no two the same one.
                bool Fits(int r, int p) => offered[r].IsSubsetOf(allowed[p]) && (phrases[p].AnyRider || offered[r].SetEquals(allowed[p]));
                var assignment = Assign(requests.Count, phrases.Count, Fits);
                for (var r = 0; r < requests.Count; r++)
                {
                    var request = requests[r].Request;
                    if (assignment is not null || Enumerable.Range(0, phrases.Count).Any(p => Fits(r, p)))
                    {
                        if (assignment is null)
                            findings.Add(new(card.Name, request.Description, How(request), "SHARED", "fits a phrase another requirement also needs", printed));
                        else findings.Add(new(card.Name, request.Description, How(request), "OK", string.Empty, printed));
                        continue;
                    }
                    if (phrases.Count == 0)
                    {
                        findings.Add(new(card.Name, request.Description, How(request), "NOPHRASE", string.Empty, printed));
                        continue;
                    }
                    // The nearest phrase says what is wrong.
                    var best = Enumerable.Range(0, phrases.Count)
                        .OrderBy(p => offered[r].Except(allowed[p]).Count() * 100 + allowed[p].Except(offered[r]).Count()).First();
                    var extra = offered[r].Except(allowed[best]).Order(StringComparer.Ordinal).ToList();
                    var missing = phrases[best].AnyRider ? new List<string>() : allowed[best].Except(offered[r]).Order(StringComparer.Ordinal).ToList();
                    findings.Add(new(card.Name, request.Description, How(request),
                        extra.Count > 0 ? "TOO-WIDE" : "TOO-NARROW",
                        $"vs \"{phrases[best].Text}\": " + (extra.Count > 0 ? "offered but forbidden: " + string.Join(", ", extra.Take(6)) : "allowed but not offered: " + string.Join(", ", missing.Take(6))),
                        printed));
                }
            }
        }
        return findings;
    }

    /// <summary>A card with no refusal but "not yet proved in a game" (#4884):
    /// it is judged here before anyone proves it, so a proof starts from a
    /// card whose targets are the printed ones.</summary>
    private static bool NotRefusedForItsText(string name) =>
        CardImplementation.RefusalOf(name) is not { } refusal
        || refusal == CardImplementation.NotProved(name)?.Refusal;

    /// <summary>Everything the card prints: its own text and each face's.</summary>
    private static string PrintedText(CardEntity row) =>
        string.Join("\n", new[] { row.OracleText }.Concat(row.Faces.Select(f => f.OracleText)).Where(t => !string.IsNullOrEmpty(t)).Distinct());

    /// <summary>A row the deck path cannot build is in no game (two rows with a
    /// negative printed power).</summary>
    private static bool Builds(CardEntity row)
    {
        try { DeckCardShellBuilder.Build(row); return true; }
        catch (ArgumentException) { return false; }
    }

    private static string How(TargetRequest r) =>
        r.ReadsItsPhrase ? "text" : r.CandidateGatherer is not null || r.RebindableGatherer is not null ? "gatherer" : "filter";

    /// <summary>An assignment of every requirement to a printed phrase of its
    /// own, or null when there is none.</summary>
    private static int[]? Assign(int requests, int phrases, Func<int, int, bool> fits)
    {
        var phraseOf = new int[requests];
        var taken = new bool[phrases];
        bool Place(int r)
        {
            if (r == requests) return true;
            for (var p = 0; p < phrases; p++)
            {
                if (taken[p] || !fits(r, p)) continue;
                taken[p] = true; phraseOf[r] = p;
                if (Place(r + 1)) return true;
                taken[p] = false;
            }
            return false;
        }
        return requests <= phrases && requests <= 12 && Place(0) ? phraseOf : null;
    }

    // Building every card's spell reports the flashback costs the engine cannot
    // pay (Conflagrate) as contained faults; they are not this guard's subject.
    [Fact]
    [ExpectsContainedFault]
    public void EveryTargetRequirementOfAPlayableCard_IsOfferedTheTypesItsCardPrints()
    {
        var findings = Judge();
        if (Environment.GetEnvironmentVariable("MAJIK_TARGET_TYPES_REPORT") is { Length: > 0 } path)
            File.WriteAllLines(path, findings.Select(f => string.Join('\t', f.Verdict, f.Card, f.How, f.Description, f.Detail, f.Printed)));

        foreach (var g in findings.GroupBy(f => f.Verdict).OrderBy(g => g.Key, StringComparer.Ordinal))
            output.WriteLine($"{g.Key} {g.Count()} requirements on {g.Select(f => f.Card).Distinct().Count()} cards");
        var wrong = findings.Where(f => f.Verdict is not ("OK" or "SHARED")
            && !JudgedByHand.ContainsKey($"{f.Card}|{f.Description}")).ToList();
        foreach (var f in wrong) output.WriteLine($"{f.Verdict} {f.Card}|{f.Description} [{f.How}] {f.Detail}");

        var keys = wrong.Select(f => $"{f.Card}|{f.Description}").Distinct().ToList();
        keys.Except(KnownWrong.Keys).Should().BeEmpty(
            "CR 115.1 / 205.2a — a target requirement is offered exactly the types its card prints; a card that cannot be read exactly is refused, not listed here");
        KnownWrong.Should().BeEmpty("a card whose target is not the printed one is refused, not listed (#4884, #4885)");
        JudgedByHand.Keys.Except(findings.Select(f => $"{f.Card}|{f.Description}")).Should().BeEmpty(
            "a requirement judged by hand is one the built card still carries");
    }
}
