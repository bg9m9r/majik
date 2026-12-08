// TEMPORARY (#4602 migration instrument, not committed): for every implemented
// card's target request that carries its own pool or gatherer, compare the pool
// the legacy request offers with the pool the engine reads from its phrase, on
// three boards. Writes a TSV for the rewrite tool.
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Combat;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Targeting;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Tests.TargetingPipeline;

public sealed class ZzGathererVsPhraseHarness(ITestOutputHelper output)
{
    private static readonly string[] Battlefield =
    [
        "Grizzly Bears", "Serra Angel", "Typhoid Rats", "Shivan Dragon", "Ornithopter",
        "Thalia, Guardian of Thraben", "Llanowar Elves", "Vampire Nighthawk", "Baneslayer Angel",
        "Bloodbraid Elf", "Memnite", "Spellstutter Sprite", "Knight of the White Orchid", "Gurmag Angler",
        "Griselbrand", "Courser of Kruphix", "Goblin Guide", "Delver of Secrets", "Diregraf Ghoul",
        "Mind Stone", "Bonesplitter", "Smuggler's Copter", "Oblivion Ring", "Liliana of the Veil",
        "Forest", "Mountain", "Island", "Mutavault", "Darksteel Citadel", "Blinkmoth Nexus", "Seat of the Synod",
        "Stoneforge Mystic", "Wall of Omens", "Birds of Paradise", "Kalonian Tusker",
    ];

    private static readonly string[] Graveyard =
    [
        "Grizzly Bears", "Griselbrand", "Lightning Bolt", "Thoughtseize", "Forest", "Mutavault", "Mind Stone",
        "Oblivion Ring", "Snapcaster Mage", "Liliana of the Veil", "Memnite", "Thalia, Guardian of Thraben",
        "Serra Angel", "Mana Leak",
    ];

    private static readonly (string Name, bool Alice)[] StackSpells =
    [
        ("Tarmogoyf", false), ("Lightning Bolt", false), ("Counterspell", false), ("Thoughtseize", false),
        ("Mind Stone", false), ("Cruel Ultimatum", false), ("Mana Leak", true), ("Grizzly Bears", true),
        ("Terminate", true), ("Oblivion Ring", true), ("Memnite", false), ("Lightning Helix", false),
    ];

    private sealed record Board(TestGame Game, List<string> Skipped);

    private static Board Build(string kind)
    {
        var game = new TestGame();
        var skipped = new List<string>();
        Card? Make(Player p, string name, ZoneType zone)
        {
            try { return game.Place(p, name, zone); }
            catch (Exception e) { skipped.Add($"{name}: {e.GetType().Name}"); return null; }
        }

        foreach (var p in new[] { game.Alice, game.Bob })
        {
            foreach (var n in Battlefield) Make(p, n, ZoneType.Battlefield);
            foreach (var n in Graveyard) Make(p, n, ZoneType.Graveyard);
            var token = game.Place(p, new Creature("Soldier", "", 1, 1));
            token.MarkAsToken();
            var treasure = game.Place(p, new Artifact("Treasure", ""));
            treasure.MarkAsToken();
            if (Make(p, "Grizzly Bears", ZoneType.Battlefield) is Permanent tapped) tapped.Tap();
            if (Make(p, "Mind Stone", ZoneType.Battlefield) is Permanent tappedRock) tappedRock.Tap();
            if (Make(p, "Llanowar Elves", ZoneType.Battlefield) is Permanent countered)
                countered.Counters.Add(CounterType.PlusOnePlusOne, 1);
            if (Make(p, "Typhoid Rats", ZoneType.Battlefield) is Permanent stunned)
                stunned.Counters.Add(CounterType.Stun, 1);
        }
        foreach (var (name, alice) in StackSpells)
        {
            var who = alice ? game.Alice : game.Bob;
            try { game.PushSpell(who, game.Game.CreateCard(who, name)); }
            catch (Exception e) { skipped.Add($"stack {name}: {e.GetType().Name}"); }
        }

        if (kind == "animated")
        {
            foreach (var p in new[] { game.Alice, game.Bob })
            {
                var lands = p.Zones.Battlefield.GetCards().OfType<Land>().ToList();
                var mutavault = lands.First(l => l.Name == "Mutavault");
                AnimateLandEffect.Register(game.Services.Effects, mutavault, CardSubtype.Shapeshifter, 2, 2, grantsHaste: false);
                var forest = lands.First(l => l.Name == "Forest");
                EarthbendAction.Apply(forest, p, 1, game.Services.Effects);
                // A large animated land, and a tapped one (class Land, a creature now).
                var nexus = lands.First(l => l.Name == "Blinkmoth Nexus");
                AnimateLandEffect.Register(game.Services.Effects, nexus, CardSubtype.Shapeshifter, 5, 5, grantsHaste: false);
                var citadel = lands.First(l => l.Name == "Darksteel Citadel");
                AnimateLandEffect.Register(game.Services.Effects, citadel, CardSubtype.Shapeshifter, 4, 4, grantsHaste: false);
                citadel.Tap();
                // An artifact that is a creature now (a crewed Vehicle), class Artifact.
                var copter = p.Zones.Battlefield.GetCards().OfType<Permanent>().First(c => c.Name == "Smuggler's Copter");
                game.Services.Effects.Register(new AddCardTypeEffect(copter, CardType.Creature));
            }
        }
        if (kind == "layers")
        {
            var fx = game.Services.Effects;
            Permanent Of(Player p, string n) => p.Zones.Battlefield.GetCards().OfType<Permanent>().First(c => c.Name == n && !c.IsTapped);
            foreach (var p in new[] { game.Alice, game.Bob })
            {
                var other = ReferenceEquals(p, game.Alice) ? game.Bob : game.Alice;
                fx.Register(new PumpUntilEndOfTurnEffect((Creature)Of(p, "Grizzly Bears"), 3, 3));
                fx.Register(new PumpUntilEndOfTurnEffect((Creature)Of(p, "Griselbrand"), -4, -4));
                fx.Register(new GrantKeywordUntilEndOfTurnEffect((Creature)Of(p, "Kalonian Tusker"), "Flying"));
                var memnite = Of(p, "Memnite");
                fx.Register(new SetColorsEffect(memnite, x => ReferenceEquals(x, memnite), new[] { Majik.Core.ValueObjects.ManaColor.Black }));
                var goblin = Of(p, "Goblin Guide");
                fx.Register(new SetColorsEffect(goblin, x => ReferenceEquals(x, goblin), new[] { Majik.Core.ValueObjects.ManaColor.Blue }));
                fx.Register(new AddCardTypeEffect(Of(p, "Delver of Secrets"), CardType.Artifact));
                // A creature that is a land too (Ashaya), and one that is an enchantment too.
                fx.Register(new AddCardTypeEffect(Of(p, "Courser of Kruphix"), CardType.Land));
                fx.Register(new AddCardTypeEffect(Of(p, "Stoneforge Mystic"), CardType.Enchantment));
                Of(p, "Baneslayer Angel").ChangeController(other);
                Of(p, "Oblivion Ring").ChangeController(other);
            }
        }
        if (kind == "combat")
        {
            var reg = CombatMembershipRegistryProvider.Current;
            reg.BeginCombat(game.Bob, game.Alice, game.Players);
            Permanent Of(Player p, string n) => p.Zones.Battlefield.GetCards().OfType<Permanent>().First(c => c.Name == n && !c.IsTapped);
            reg.RecordAttacker(Of(game.Bob, "Serra Angel"));
            reg.RecordAttacker(Of(game.Bob, "Goblin Guide"));
            reg.RecordAttacker(Of(game.Bob, "Knight of the White Orchid"));
            reg.RecordBlocker(Of(game.Alice, "Wall of Omens"));
            // Alice's own attackers, for "attacking creature you control".
            reg.RecordAttacker(Of(game.Alice, "Kalonian Tusker"));
            reg.RecordAttacker(Of(game.Alice, "Knight of the White Orchid"));
            // An attacking animated land on each side (class Land).
            foreach (var p in new[] { game.Alice, game.Bob })
            {
                var vault = Of(p, "Mutavault");
                AnimateLandEffect.Register(game.Services.Effects, vault, CardSubtype.Shapeshifter, 2, 2, grantsHaste: false);
                reg.RecordAttacker(vault);
            }
        }
        return new Board(game, skipped);
    }

    private static IEnumerable<(TargetRequest Request, string Where)> RequestsOf(
        ICard card, Player caster, Func<ICard, Player, Majik.Core.Stack.Stack?, SpellDefinition?>? spells, Majik.Core.Stack.Stack stack)
    {
        var ai = 0;
        foreach (var a in card.Abilities)
        {
            IReadOnlyList<TargetRequest> reqs = a switch
            {
                ActivatedAbility x => x.TargetRequests,
                LoyaltyAbility l => l.TargetRequests,
                TriggeredAbility tr => tr.TargetRequests,
                _ => Array.Empty<TargetRequest>(),
            };
            var k = a switch { ActivatedAbility => "act", LoyaltyAbility => "loy", TriggeredAbility => "trig", _ => "?" };
            for (var i = 0; i < reqs.Count; i++) yield return (reqs[i], $"{k}{ai}.{i}");
            ai++;
        }
        if (card.HasType(CardType.Instant) || card.HasType(CardType.Sorcery))
        {
            SpellDefinition? def = null;
            try { def = spells?.Invoke(card, caster, stack); } catch { }
            var list = def?.TargetRequests ?? (IReadOnlyList<TargetRequest>)Array.Empty<TargetRequest>();
            for (var i = 0; i < list.Count; i++) yield return (list[i], $"spell.{i}");
        }
    }

    private static string Tag(object o, Player alice) => o switch
    {
        Player p => $"P:{p.Name}",
        Majik.Core.Spells.ISpell s => $"S:{s.Card.Name}/{(ReferenceEquals(s.Controller, alice) ? "A" : "B")}",
        Majik.Core.Stack.StackEntry e => $"E:{e.Object.GetType().Name}",
        Permanent c => $"{c.Name}/{(ReferenceEquals(c.Controller ?? c.Owner, alice) ? "A" : "B")}/{c.Zone}{(c.IsTapped ? "/T" : "")}{(c.IsToken ? "/tok" : "")}{(c.Counters.HasAny ? "/ctr" : "")}",
        ICard c => $"{c.Name}/{(ReferenceEquals(c.Owner, alice) ? "A" : "B")}/{c.Zone}",
        _ => o.GetType().Name,
    };

    [Fact]
    public void Compare()
    {
        var outPath = Environment.GetEnvironmentVariable("MAJIK_TSA_OUT");
        if (string.IsNullOrEmpty(outPath)) return;
        var only = Environment.GetEnvironmentVariable("MAJIK_TSA_ONLY");
        var spells = SpellDefinitionResolverFactory.Create(EmbeddedCardRepository.Shared);
        var lines = new List<string> { "card\twhere\tdesc\tkind\tmin\tmax\tunread\tcategory\tboard\tcountA\tcountB\tonlyA\tonlyB" };

        // Pass 1: which cards have a request with its own pool or gatherer.
        var names = new List<string>();
        using (var probe = new TestGame())
        {
            // Something in the graveyard so a build-time pool snapshot is seen.
            probe.Place(probe.Alice, "Grizzly Bears", ZoneType.Graveyard);
            foreach (var name in ImplementedCardNames.All.OrderBy(n => n, StringComparer.Ordinal))
            {
                if (!string.IsNullOrEmpty(only) && !only.Split('|').Contains(name)) continue;
                ICard card;
                try { card = probe.Game.CreateCard(probe.Alice, name); }
                catch (Exception e) { lines.Add($"{name}\t-\t-\tBUILDFAIL {e.GetType().Name}"); continue; }
                bool any;
                try { any = RequestsOf(card, probe.Alice, spells, probe.Services.Stack).Any(); }
                catch (Exception e) { lines.Add($"{name}\t-\t-\tREQFAIL {e.GetType().Name}"); continue; }
                if (any) names.Add(name);
            }
        }
        output.WriteLine($"cards with target requests: {names.Count}");

        foreach (var name in names)
        {
            foreach (var kind in new[] { "plain", "animated", "combat", "layers", "stolen" })
            {
                Board? board = null;
                try
                {
                    board = Build(kind);
                    var game = board.Game;
                    var alice = game.Alice;
                    var card = game.Game.CreateCard(alice, name);
                    var isSpell = card.HasType(CardType.Instant) || card.HasType(CardType.Sorcery);
                    game.Place(alice, card, isSpell ? ZoneType.Hand : ZoneType.Battlefield);
                    // "stolen": the permanent is Bob's now, so "you" is Bob (CR 109.5).
                    var you = alice;
                    if (kind == "stolen")
                    {
                        if (isSpell || card is not Permanent stolen) continue;
                        stolen.ChangeController(game.Bob);
                        you = game.Bob;
                    }
                    var ctx = game.Context(you);
                    foreach (var (req, where) in RequestsOf(card, you, spells, game.Services.Stack))
                    {
                        var k = (req.CandidateGatherer is not null ? "G" : "") + (req.LegalCandidates.Count > 0 ? "P" : "")
                            + (req.RebindableGatherer is not null ? "R" : "") + (req.Filter is not null ? "F" : "");
                        if (k.Length == 0) k = "text";
                        var chooser = new TargetChooser(you, card, SourceIsSpell: isSpell);
                        string a, b, onlyA, onlyB;
                        try
                        {
                            var poolA = TargetEvaluator.Candidates(req.Spec, ctx, chooser);
                            var poolB = TargetEvaluator.Candidates(
                                req.Spec with { Filter = Selector.Described(req.Description) }, ctx, chooser);
                            a = poolA.Count.ToString();
                            b = poolB.Count.ToString();
                            onlyA = string.Join(", ", poolA.Where(o => !poolB.Any(x => ReferenceEquals(x, o))).Select(o => Tag(o, alice)));
                            onlyB = string.Join(", ", poolB.Where(o => !poolA.Any(x => ReferenceEquals(x, o))).Select(o => Tag(o, alice)));
                        }
                        catch (Exception e)
                        {
                            a = b = "ERR"; onlyA = e.GetType().Name + ": " + e.Message.Replace('\n', ' ').Replace('\t', ' '); onlyB = "";
                        }
                        lines.Add(string.Join('\t', name, where, req.Description, k, req.MinTargets, req.MaxTargets,
                            TargetCandidateService.UnreadRestriction(req.Description) ?? "", TargetCandidateService.Classify(req.Description),
                            kind, a, b, onlyA, onlyB));
                    }
                    if (name == names[0]) foreach (var s in board.Skipped.Distinct()) output.WriteLine($"SKIPPED {kind} {s}");
                }
                catch (Exception e)
                {
                    lines.Add($"{name}\t-\t-\tBOARDFAIL {kind} {e.GetType().Name}: {e.Message.Replace('\n', ' ').Replace('\t', ' ')}");
                }
                finally { board?.Game.Dispose(); }
            }
        }
        File.WriteAllLines(outPath, lines);
        output.WriteLine($"wrote {lines.Count} lines");
    }
}
