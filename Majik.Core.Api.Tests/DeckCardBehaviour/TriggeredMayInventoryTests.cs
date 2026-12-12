using Majik.TestSupport;
using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4370 — CR 603.5, 608.2d: a "you may" in a triggered ability is its
/// controller's choice, made as the ability resolves. Every implemented card
/// with a trigger line that says "you may" (reminder text aside) is run
/// through a real game: deck-built, cast or put on the battlefield, and made
/// to trigger by a real game action chosen from the line (it enters, it
/// attacks, it dies to Vindicate, a spell is cast, a land is played, an
/// upkeep or end step arrives). The check records whether a question (a
/// yes/no, a pick, a payment that can be declined) reached Alice's seat while
/// that card's triggered ability was resolving.
/// <para>
/// The measured inventory is checked in as <c>triggered-may-inventory.tsv</c>
/// (regenerate with <c>MAJIK_UPDATE_TRIGGERED_MAY_INVENTORY=1</c>). Verdicts:
/// "asks"; "not-asked" (it resolved and nothing was asked: fails unless the
/// card is in <see cref="NotAskedKnown"/>, shrink-only, each with its item or
/// its reason); "unmeasured" (no game action here made it trigger and
/// resolve); "permission" (every "you may" on the card grants permission to
/// play or cast later, which is used, not asked, CR 601.2, 305.1).
/// A "you may" that starts the instruction is also checked statically by
/// <c>OptionalTriggerGuardTests</c> (#4141).
/// </para>
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class TriggeredMayInventoryTests
{
    private readonly ITestOutputHelper _out;
    public TriggeredMayInventoryTests(ITestOutputHelper output) => _out = output;

    /// <summary>Cards whose trigger resolved here without asking. Shrink-only;
    /// each names its item, or why there was nothing to choose.</summary>
    private static readonly Dictionary<string, string> NotAskedKnown = new(StringComparer.Ordinal)
    {
        // Nothing to choose here: a cost that cannot be paid is not offered (CR 118.3, 602.2b); Alice has no energy.
        ["Glint-Sleeve Siphoner"] = "correct: no energy to pay {E}{E}",
        ["Guide of Souls"] = "correct: no energy to pay {E}{E}{E}",
        ["Voltaic Brawler"] = "correct: no energy to pay {E}",
        ["Ugin's Labyrinth"] = "correct: no colorless card with mana value 7 or greater in hand",
        ["Kraul Harpooner"] = "#4378: the fight is not built, so nothing is asked",
    };

    private static readonly string[] Lands =
    [
        "Plains", "Plains", "Plains", "Plains", "Island", "Island", "Island", "Island",
        "Swamp", "Swamp", "Swamp", "Swamp", "Mountain", "Mountain", "Mountain", "Mountain",
        "Forest", "Forest", "Forest", "Forest", "Wastes", "Wastes", "Wastes", "Wastes",
    ];

    /// <summary>Four card types and more in each graveyard (delirium, CR 702.105).</summary>
    private static readonly string[] Graveyard = ["Grizzly Bears", "Lightning Bolt", "Mind Stone", "Island", "Ghostly Prison"];

    /// <summary>Alice's library from the top: a permanent of mana value 0, an
    /// instant, a land, an artifact, a creature, … so a look-at or reveal has
    /// something to choose.</summary>
    private static readonly string[] Library =
        ["Memnite", "Lightning Bolt", "Mountain", "Mind Stone", "Grizzly Bears", "Counterspell", "Ghostly Prison", "Island", "Forest", "Swamp"];

    /// <summary>A card whose choice needs a different library top.</summary>
    private static readonly Dictionary<string, string[]> LibraryFor = new(StringComparer.Ordinal)
    {
        // "If it's a land card, you may put it onto the battlefield."
        ["Wickerfolk Thresher"] = ["Mountain", "Memnite", "Lightning Bolt", "Mind Stone", "Grizzly Bears", "Counterspell", "Ghostly Prison", "Island", "Forest", "Swamp"],
    };

    private static readonly Regex TriggerStart = new(
        @"^(?:[A-Z][A-Za-z' ]* — )?(When|Whenever|At the beginning)\b", RegexOptions.Compiled);

    private static readonly Regex YouMay = new(@"\byou may (?<rest>[^.]*)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>A "you may" that grants permission to play or cast later
    /// ("Until end of turn, you may play that card"), not a choice made as the
    /// ability resolves.</summary>
    private static readonly Regex Permission = new(
        @"^(?:play an additional land|(?:play|cast) (?:that card|those cards|it|them|the exiled card|that spell)\b)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static string WithoutReminder(string line) => Regex.Replace(line, @"\([^)]*\)", "").Trim();

    private static string SelfAsThis(string name, string text)
    {
        var shortName = name.Split(',')[0];
        return text.Replace(name, "this").Replace(shortName, "this");
    }

    /// <summary>The trigger lines of the card that say "you may" (reminder text aside).</summary>
    private static List<string> MayLines(string name, string? oracle) =>
        (oracle ?? "").Split('\n').Select(l => WithoutReminder(SelfAsThis(name, l.Trim())))
            .Where(l => TriggerStart.IsMatch(l) && YouMay.IsMatch(l))
            .ToList();

    private static bool IsPermissionOnly(string line)
    {
        foreach (var sentence in line.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (Match m in YouMay.Matches(sentence))
            {
                var rest = m.Groups["rest"].Value.Trim();
                var permission = Permission.IsMatch(rest)
                    && (Regex.IsMatch(sentence, @"\b(this turn|until|during)\b", RegexOptions.IgnoreCase) || rest.StartsWith("play an additional land", StringComparison.OrdinalIgnoreCase));
                if (!permission) return false;
            }
        }
        return true;
    }

    public static IEnumerable<(string Name, string Line)> Candidates()
    {
        var repo = new EmbeddedCardRepository();
        return repo.Search(null, implementedOnly: true, limit: 100_000)
            .Where(e => !e.Name.Contains("//", StringComparison.Ordinal))
            .Select(e => (e.Name, Lines: MayLines(e.Name, e.OracleText), e.TypeLine))
            .Where(c => c.Lines.Count > 0)
            .GroupBy(c => c.Name, StringComparer.Ordinal).Select(g => g.First())
            .OrderBy(c => c.Name, StringComparer.Ordinal)
            .Select(c => (c.Name, c.Lines.FirstOrDefault(l => !IsPermissionOnly(l)) ?? "permission:" + c.Lines[0]));
    }

    private enum Drive { Cast, Dies, OtherDies, Battlefield, EquipmentEnters, Unmeasured }

    private static Drive DriveFor(string line, string typeLine)
    {
        // The choice is made later, when the copy is made (CR 707.10c), not as this ability resolves.
        if (Regex.IsMatch(line, @"\bcopy the next\b")) return Drive.Unmeasured;
        if (Regex.IsMatch(line, @"^(?:[A-Z][A-Za-z' ]* — )?When you cast this spell")) return Drive.Cast;
        if (Regex.IsMatch(line, @"^(?:[A-Z][A-Za-z' ]* — )?When(?:ever)? this [a-z]+(?: or [a-z]+)? enters\b")) return Drive.Cast;
        if (Regex.IsMatch(line, @"^(?:[A-Z][A-Za-z' ]* — )?When(?:ever)? this [a-z]+ (?:enters or )?(?:dies|is put into a graveyard from the battlefield)")) return Drive.Dies;
        if (Regex.IsMatch(line, @"^Whenever (?:a|an|another) [^,]*(?:dies|is put into a graveyard from the battlefield)")) return Drive.OtherDies;
        if (Regex.IsMatch(line, @"^(?:[A-Z][A-Za-z' ]* — )?(Whenever this [a-z]+ (?:enters or )?attacks|Whenever you attack|Whenever this [a-z]+ deals combat damage to a player|Whenever (?:you|a player) casts?\b|Whenever a land you control enters|Whenever (?:another|a) (?:nontoken )?creature (?:you control )?[^,]*enters|At the beginning of (?:your|each) (?:upkeep|end step)|At the beginning of the end step)")) return Drive.Battlefield;
        if (Regex.IsMatch(line, @"^Whenever an Equipment you control enters,")) return Drive.EquipmentEnters;
        return Drive.Unmeasured;
    }

    private sealed record Measure(bool Resolved, bool Asked, string Problems, string Asks);

    private static readonly HashSet<string> NotAQuestion = new(StringComparer.Ordinal)
    {
        nameof(PassPriorityCommand), nameof(MulliganCommand), nameof(DeclareAttackersCommand),
        nameof(DeclareBlockersCommand), nameof(OrderTriggersCommand),
    };

    private static bool IsAQuestion(PromptDto p) =>
        p.ExpectedKinds.Any(k => !NotAQuestion.Contains(k) && k != nameof(ChooseManaCommand) && k != nameof(CancelCastCommand))
        // A payment the seat can back out of is a question ("you may pay").
        || (p.ExpectedKinds.Contains(nameof(ChooseManaCommand)) && p.ExpectedKinds.Contains(nameof(CancelCastCommand)));

    private static async Task<Measure> Play(string name, Drive drive, string typeLine)
    {
        var isLand = typeLine.Contains("Land", StringComparison.Ordinal);
        var inHand = drive == Drive.Cast;
        var hand = new List<string> { "Mountain", "Lightning Bolt", "Memnite", "Grizzly Bears", "Vindicate", "Mind Stone" };
        if (inHand) hand.Insert(0, name);
        if (drive == Drive.EquipmentEnters) hand.Add("Bonesplitter");
        // CR 118.3: the sacrifice payment is only offered with a Food available.
        string[] food = name == "Bristlebud Farmer" ? ["Gingerbrute"] : [];
        var t = LiveTable.Create(
            new Seat(Hand: [.. hand], Battlefield: inHand ? [.. Lands, "Grizzly Bears", "Mind Stone"] : [.. Lands, "Grizzly Bears", "Mind Stone", name, .. food],
                Graveyard: Graveyard, Library: LibraryFor.GetValueOrDefault(name, Library)),
            // Bob holds cards (a look at or reveal of his hand has a nonland card) and has a flyer.
            new Seat(Hand: ["Lightning Bolt", "Island", "Grizzly Bears"], Battlefield: ["Plains", "Island", "Ornithopter"],
                Library: ["Grizzly Bears", "Lightning Bolt", "Island", "Mountain"]));
        var card = t.In(t.Alice, inHand ? ZoneType.Hand : ZoneType.Battlefield, name);
        var bears = t.Alice.Zones.Battlefield.GetCards().First(c => c.Name == "Grizzly Bears");
        var stone = t.Alice.Zones.Battlefield.GetCards().First(c => c.Name == "Mind Stone");
        ICard H(string n) => t.In(t.Alice, ZoneType.Hand, n);

        var resolved = false;
        var asks = new List<string>();
        bool Mine(object? o) => o is ITriggeredAbility { Source: ICard src } && src.Name == name;
        t.Facade.EventBus.Subscribe<StackObjectResolvedEvent>(e => { if (Mine(e.StackObject)) resolved = true; });
        t.Observe = p =>
        {
            if (p.PlayerId == t.Alice.Id && IsAQuestion(p) && Mine(t.Facade.LiveStack.CurrentlyResolving))
                lock (asks) asks.Add(string.Join("/", p.ExpectedKinds));
        };

        void StackLibrary()
        {
            var order = LibraryFor.GetValueOrDefault(name, Library);
            var lib = t.Alice.Zones.Library;
            var placed = new HashSet<ICard>();
            for (var i = 0; i < order.Length; i++)
            {
                var c = lib.GetCards().FirstOrDefault(x => x.Name == order[i] && !placed.Contains(x));
                if (c is null) continue;
                placed.Add(c);
                lib.RemoveCard(c);
                lib.InsertCardAt(i, c);
            }
        }

        var steps = new List<Func<GameCommand?>>();
        switch (drive)
        {
            case Drive.Cast:
                steps.Add(() => { StackLibrary(); return isLand ? new PlayLandCommand(card.InstanceId) : LiveTable.Cast(card); });
                break;
            case Drive.Dies:
                t.PreferTargets.Add(card.InstanceId);
                steps.Add(() => { StackLibrary(); return LiveTable.Cast(H("Vindicate")); });
                break;
            case Drive.OtherDies:
                t.PreferTargets.Add(stone.InstanceId);
                t.PreferTargets.Add(bears.InstanceId);
                steps.Add(() => { StackLibrary(); return LiveTable.Cast(H("Vindicate")); });
                break;
            case Drive.Battlefield:
                // A land, an instant, a creature that is also an artifact, an
                // artifact; then an attack with everything that can.
                steps.Add(() => { StackLibrary(); return new PlayLandCommand(H("Mountain").InstanceId); });
                steps.Add(() => LiveTable.Cast(H("Lightning Bolt")));
                steps.Add(() => LiveTable.Cast(H("Memnite")));
                steps.Add(() => LiveTable.Cast(H("Mind Stone")));
                if (card is Creature) t.Attack.Add(card.InstanceId);
                t.Attack.Add(bears.InstanceId);
                break;
            case Drive.EquipmentEnters:
                steps.Add(() => { StackLibrary(); return LiveTable.Cast(H("Bonesplitter")); });
                break;
        }

        await t.RunAsync(t.InMain([.. steps]), maxTurns: drive == Drive.Battlefield ? 3 : 1);
        return new Measure(resolved, asks.Count > 0, string.Join(" / ", t.Problems).Replace('\t', ' ').Replace('\n', ' '), string.Join(",", asks.Distinct()));
    }

    [Fact]
    public async Task EveryTriggeredYouMay_AsksItsControllerAsItResolves()
    {
        var repo = new EmbeddedCardRepository();
        var rows = new List<string>();
        var notAsked = new List<string>();
        var measured = await GuardSweep.SelectAsync(Candidates(), async candidate =>
        {
            var (name, line) = candidate;
            if (line.StartsWith("permission:", StringComparison.Ordinal)) return (name, line, verdict: "permission", drive: Drive.Unmeasured, problems: "");
            var typeLine = repo.GetByName(name)?.TypeLine ?? "";
            var drive = DriveFor(line, typeLine);
            if (drive == Drive.Unmeasured) return (name, line, verdict: "unmeasured", drive, problems: "");
            var m = await Play(name, drive, typeLine);
            return (name, line, verdict: !m.Resolved ? "unmeasured" : m.Asked ? "asks" : "not-asked", drive, problems: m.Problems);
        });
        foreach (var (name, line, verdict, drive, problems) in measured)
        {
            if (verdict == "not-asked")
            {
                notAsked.Add(name);
                _out.WriteLine($"{name}: not asked ({drive}){(problems.Length > 0 ? " problems: " + problems : "")}\n  {line}");
            }
            rows.Add($"{name}\t{verdict}");
        }

        var path = Path.Combine(TestsRoot(), "DeckCardBehaviour", "triggered-may-inventory.tsv");
        if (Environment.GetEnvironmentVariable("MAJIK_UPDATE_TRIGGERED_MAY_INVENTORY") == "1")
            File.WriteAllLines(path, new[] { "# card\tverdict (#4370; MAJIK_UPDATE_TRIGGERED_MAY_INVENTORY=1)" }.Concat(rows));

        _out.WriteLine(string.Join("\n", rows.GroupBy(r => r.Split('\t')[1]).Select(g => $"{g.Key}: {g.Count()}")));
        rows.Should().NotBeEmpty();
        notAsked.Except(NotAskedKnown.Keys).Should().BeEmpty(
            "a triggered \"you may\" is the controller's choice as the ability resolves (CR 603.5, 608.2d); list a card in NotAskedKnown with its item only if it cannot ask yet");
        NotAskedKnown.Keys.Except(notAsked).Should().BeEmpty("a listed card now asks: remove its entry (shrink-only)");
        File.ReadAllLines(path).Where(l => l.Length > 0 && !l.StartsWith('#')).Should().Equal(rows,
            $"the checked-in inventory is what the cards do; {GeneratedTables.HowToRegenerate("maytriggers")}");
    }

    [Theory]
    [InlineData("When this creature dies, reveal the top card of your library. You may put that card onto the battlefield if it's a permanent card with mana value 3 or less.", false)]
    [InlineData("When this creature enters, exile the top card of your library. Until end of turn, you may play that card.", true)]
    [InlineData("Whenever equipped creature deals combat damage to a player, exile the top two cards of your library. You may play those cards this turn. You may play an additional land this turn.", true)]
    [InlineData("Whenever this creature attacks, exile up to one target instant or sorcery card from your graveyard. Copy it. You may cast the copy.", false)]
    [InlineData("Whenever you cast a spell, you may pay {1}. If you do, this enchantment deals 1 damage to target player or planeswalker.", false)]
    public void APermissionToPlayLater_IsNotAChoiceAtResolution(string line, bool permission) =>
        IsPermissionOnly(line).Should().Be(permission);

    private static string TestsRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.Core.Api.Tests.csproj"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.Core.Api.Tests project root not found");
    }
}
