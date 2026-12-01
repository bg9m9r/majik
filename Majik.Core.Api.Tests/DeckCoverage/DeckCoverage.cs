using System.Text;
using System.Text.RegularExpressions;
using Majik.Bot.Decks;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;

namespace Majik.Core.Api.Tests.DeckCoverage;

/// <summary>One card's result in a real game.</summary>
public sealed record CardResult(string Name, string Status, string Detail, IReadOnlyList<LineVerdict> Lines);

/// <summary>
/// Runs every card of every built-in deck (main deck and sideboard) through
/// <see cref="RealGameProbe"/> and judges it:
/// <list type="number">
/// <item>it can be put where it is used: a land is offered as a land play
/// and enters; a spell is offered as a cast with mana and targets available
/// (in Alice's own main phase; an instant, a card with flash or a card with
/// a land face is also tried in response to three of Bob's spells and judged
/// on the better window), the cast is accepted and the spell reaches the
/// stack (CR 601.2i);</item>
/// <item>resolving it changes the game beyond the card moving and its mana
/// being spent (an instant or sorcery); a permanent enters with its printed
/// card types, power and toughness, and loyalty (CR 110.1, 208, 306.5b);</item>
/// <item>every printed ability line has an engine object
/// (<see cref="AbilityPresence"/>), and each non-mana activated ability of a
/// permanent on Alice's battlefield, activated once, resolves and changes
/// the game beyond its cost (CR 602).</item>
/// </list>
/// The first failed step is the card's status.
/// </summary>
public static class DeckCoverage
{
    public const string Works = "works";
    public const string CannotBeCast = "cannot be cast";
    public const string CannotBePlayed = "cannot be played";
    public const string ChangesNothing = "cast changes nothing";
    public const string EntersWrong = "enters wrong";
    public const string EngineFault = "engine fault";
    public const string MissingAbility = "missing ability";
    public const string CannotTell = "cannot tell";
    /// <summary>#3538 — bound by a template that drops part of its text (listed in
    /// <see cref="Majik.Core.CardData.SpellTemplates.PartialTemplateBinds"/>).</summary>
    public const string Partial = "partial";

    /// <summary>Statuses that are a known defect (not "works", not "cannot tell").</summary>
    public static bool IsDefect(string status) => status is not (Works or CannotTell);

    private static readonly EmbeddedCardRepository Repo = new();

    public sealed record DeckEntry(string Deck, string List, string Card, int Copies);

    /// <summary>Every built-in deck's cards, main deck then sideboard, in deck-list order of first appearance.</summary>
    public static IReadOnlyList<DeckEntry> Entries()
    {
        var entries = new List<DeckEntry>();
        foreach (var deck in BotDeckCatalog.Archetypes.OrderBy(a => a, StringComparer.Ordinal))
        {
            foreach (var (list, cards) in new[] { ("main", BotDeckCatalog.Get(deck)), ("sideboard", BotDeckCatalog.GetSideboard(deck)) })
                foreach (var g in cards.GroupBy(c => c).OrderBy(g => g.Key, StringComparer.Ordinal))
                    entries.Add(new DeckEntry(deck, list, g.Key, g.Count()));
        }
        return entries;
    }

    /// <summary>
    /// Cards that end the test process when played (a stack overflow cannot be
    /// caught). They are recorded as
    /// engine faults without being played; set
    /// <c>MAJIK_DECK_COVERAGE_PLAY_CRASHERS=1</c> to play them and see whether
    /// they still crash. Card name → issue.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, int> CrashesTheProcess = new Dictionary<string, int>(StringComparer.Ordinal)
    {
    };

    /// <summary>
    /// Spells whose only effect acts on attacking or blocking creatures, and
    /// whose face text is not in the card data (so the oracle-text check in
    /// <see cref="Status"/> cannot see it). The position has no combat, so
    /// such a spell has nothing to act on (CR 506.4, 601.2c); it is recorded
    /// as "cannot tell" with the reason. Card name → reason.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> CombatOnly = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Razorgrass Ambush"] = "its spell face deals damage to target attacking or blocking creature, and the position has no combat (the card data has no face text)",
    };

    /// <summary>
    /// The better of the two windows: a cast that reached the stack and
    /// changed the game (a permanent: reached the battlefield) beats one that
    /// only reached the stack, which beats one that was only offered. A window
    /// with an engine fault ranks below a clean one at the same level; a tie
    /// goes to the own main phase.
    /// </summary>
    private static RealGameProbe.Observation BestOf(RealGameProbe.Observation main, RealGameProbe.Observation response, bool isPermanent)
    {
        int Rank(RealGameProbe.Observation x)
        {
            var level = !x.Offered ? 0
                : !x.ReachedStack && !x.BeganOnBattlefield ? 1
                : (isPermanent ? x.OnBattlefield : x.LeftStack && x.Changes.Count > 0) ? 3
                : 2;
            return level * 2 + (x.Faults.Count == 0 ? 1 : 0);
        }
        return Rank(response) > Rank(main) ? response : main;
    }

    /// <summary>CR 602 — an activated ability line judged by activating it in
    /// play (<see cref="RealGameProbe.Activation"/>). It is "absent" only when
    /// it was offered, resolved and changed nothing.</summary>
    private static LineVerdict? ByActivation(LineVerdict v, RealGameProbe.Observation o)
    {
        if (v.Ability is not Majik.Core.Abilities.IActivatedAbility ability) return null;
        var a = v.OffBattlefieldOrdinal is { } ordinal
            ? o.OffBattlefieldActivations.ElementAtOrDefault(ordinal)
            : o.Activations.FirstOrDefault(x => x.Ability.Id == ability.Id);
        if (a is null) return null;
        var where = v.OffBattlefieldOrdinal is null ? "while it was on the battlefield" : "from the hand or graveyard";
        LineVerdict As(Presence p, string why) => new(v.Line, p, why) { Ability = v.Ability };
        if (!a.Offered && a.Problems.Count > 0) return As(Presence.CannotTell, "activated: not offered; " + string.Join("; ", a.Problems.Distinct()));
        var afterEarlier = v.OffBattlefieldOrdinal is null && o.Activations.TakeWhile(x => !ReferenceEquals(x, a)).Any(x => x.Submitted);
        if (!a.Offered && afterEarlier)
            return As(Presence.CannotTell, "activated: not offered after an earlier ability of it was activated (it was tapped, sacrificed or exiled)");
        if (!a.Offered) return As(Presence.CannotTell, a.ManaFloated
            ? "activated: not offered, even with mana for its cost in Alice's pool"
            : "activated: never offered " + where);
        if (a.Rejected is { } r) return As(Presence.CannotTell, "activated: activation rejected: " + Clean(r));
        if (a.Problems.Count > 0) return As(Presence.CannotTell, "activated: the test could not finish it: " + string.Join("; ", a.Problems.Distinct()));
        if (!a.ReachedStack) return As(Presence.CannotTell, a.ChangesWithoutStack.Count == 0
            ? "activated: accepted, but it never went on the stack and nothing changed (not even its cost)"
            : "activated: accepted, but it never went on the stack (changed: " + string.Join(", ", a.ChangesWithoutStack.Select(KeyKind).Distinct()) + ")");
        if (!a.LeftStack) return As(Presence.CannotTell, "activated: it did not resolve before the turn ended");
        return a.Changes.Count > 0
            ? As(Presence.Present, "activated: resolved and changed the game")
            : As(Presence.Absent, "activated: resolved with no change");
    }

    private static string KeyKind(string fingerprintKey) => Regex.Replace(fingerprintKey, "#[0-9a-f]{6}", "");

    public static async Task<CardResult> JudgeAsync(string name)
    {
        var entity = Repo.GetByName(name) ?? throw new InvalidOperationException("not in the card data: " + name);
        if (CrashesTheProcess.TryGetValue(name, out var crashIssue)
            && Environment.GetEnvironmentVariable("MAJIK_DECK_COVERAGE_PLAY_CRASHERS") != "1")
            return new CardResult(name, EngineFault,
                $"not played: playing it overflows the stack and ends the test process (#{crashIssue})", Array.Empty<LineVerdict>());
        var front = entity.TypeLine.Split(" // ")[0];
        var frontTypes = TypesOf(front);
        var isLand = frontTypes.Contains("Land");
        var isPermanent = frontTypes.Overlaps(new[] { "Artifact", "Creature", "Enchantment", "Land", "Planeswalker", "Battle" });
        var isSpell = !isPermanent;
        var oracleLines = OracleLines.Classify(entity.OracleText, isSpell);
        var instantSpeed = frontTypes.Contains("Instant") || oracleLines.Any(l => l.Kind == LineKind.Keyword && l.Keyword == "Flash");

        // An instant, a card with flash, or a card with a land face (whose
        // spell face may be offered in its own main phase through the land
        // face and still need a spell to target) is tried in both windows and
        // judged on the better one (BestOf).
        var landFace = entity.TypeLine.Split(" // ").Skip(1).Any(face => TypesOf(face).Contains("Land"));
        var o = await RealGameProbe.RunAsync(name, RealGameProbe.Window.OwnMainPhase);
        RealGameProbe.Observation? inResponse = null;
        if (!isLand && (instantSpeed || landFace))
        {
            inResponse = await RealGameProbe.RunAsync(name, RealGameProbe.Window.InResponse);
            o = BestOf(o, inResponse, isPermanent);
        }

        var lines = string.IsNullOrWhiteSpace(entity.OracleText) && entity.TypeLine.Contains(" // ")
            ? (IReadOnlyList<LineVerdict>)new[] { new LineVerdict(new OracleLine(1, LineKind.Static, "(no oracle text in the card data)"), Presence.CannotTell, "multi-faced card: the card data has no oracle text for its faces") }
            : AbilityPresence.Judge(oracleLines, o.Subject, o.Facade, o.CastOptionKinds, o.OnBattlefield, isPermanent);

        // CR 702.8a — a permanent card with flash: is it offered as a response?
        bool? flashOffered = null;
        if (isPermanent && !isLand && oracleLines.Any(l => l.Kind == LineKind.Keyword && l.Keyword == "Flash"))
            flashOffered = (inResponse ?? await RealGameProbe.RunAsync(name, RealGameProbe.Window.InResponse)).Offered;
        // CR 113.6 — each ability that works from the hand or a graveyard is
        // activated from there, in a game of its own (it discards or exiles
        // the card).
        var offCount = RealGameProbe.OffBattlefieldAbilities(o.Subject.Abilities).Count;
        for (var i = 0; i < offCount; i++)
        {
            var off = await RealGameProbe.RunAsync(name, RealGameProbe.Window.OffBattlefield, offBattlefieldAbility: i);
            o.OffBattlefieldActivations.Add(off.OffBattlefieldActivations.FirstOrDefault()
                ?? new RealGameProbe.Activation { Ability = RealGameProbe.OffBattlefieldAbilities(off.Subject.Abilities)[i] });
            foreach (var fault in off.Faults) o.Faults.Add(fault);
        }
        lines = lines.Select(v => Refine(v, o, flashOffered)).ToList();

        var (status, detail) = Status(entity, front, o, isLand, isPermanent, lines);
        // #3538 — a spell bound with part of its text dropped does not work,
        // whatever the probe saw.
        // #4014 — so does a card cast without its printed additional cost (#4147).
        if (status == Works && (Majik.Core.CardData.SpellTemplates.PartialTemplateBinds.Reason(name)
                                ?? Majik.Core.CardData.SpellTemplates.UnchargedAdditionalCosts.Reason(name)) is { } partial)
            (status, detail) = (Partial, partial);
        return new CardResult(name, status, detail, lines);
    }

    private static (string, string) Status(CardEntity entity, string front, RealGameProbe.Observation o, bool isLand,
        bool isPermanent, IReadOnlyList<LineVerdict> lines)
    {
        var subject = o.Subject;
        if (o.Faults.Count > 0) return (EngineFault, string.Join("; ", o.Faults));
        if (CombatOnly.TryGetValue(entity.Name.Split(" // ")[0], out var combatOnly) && !(o.LeftStack && o.Changes.Count > 0))
            return (CannotTell, combatOnly);

        var builtTypes = subject.CardTypes.Select(t => t.ToString()).ToHashSet();
        var printed = TypesOf(front);
        var wrongObject = !printed.Where(t => t != "Kindred" && t != "Tribal").All(builtTypes.Contains)
            ? $"built as {string.Join(" ", subject.CardTypes)}, printed {front}" : null;
        // #4156 — a card the engine does not implement is not offered: say why.
        if (!o.Offered && Majik.Core.Api.CardPlayability.Of(subject) is { IsPlayable: false, Reason: { } notPlayable })
            wrongObject ??= "not playable: " + notPlayable;

        if (isLand)
        {
            if (!o.Offered) return (CannotBePlayed, wrongObject ?? "not offered as a land play");
            if (o.Rejected is { } r) return (CannotBePlayed, "land play rejected: " + Clean(r));
            if (!o.OnBattlefield) return (CannotBePlayed, "the land did not reach the battlefield");
        }
        else
        {
            if (!o.Offered)
            {
                var why = wrongObject
                    ?? (string.IsNullOrWhiteSpace(entity.ManaCost) ? "it has no mana cost (CR 118.6) and no other way to cast it is offered"
                    : "not offered as a cast with mana and targets available");
                return (CannotBeCast, why);
            }
            if (o.Rejected is { } r) return (CannotBeCast, "cast rejected: " + Clean(r));
            if (o.BeganOnBattlefield) { }
            // CR 702.62a — suspended: exiled with time counters, cast at a
            // later upkeep, after this one-turn position ends.
            else if (subject is Majik.Core.Cards.Card { IsSuspended: true, SuspendTimeCounters: { } time })
                return (CannotTell, $"suspended with {time} time counter{(time == 1 ? "" : "s")} (CR 702.62a); it is cast at a later upkeep, after this one-turn position (SuspendInAGameTests plays it out)");
            else if (!o.ReachedStack) return (CannotBeCast, "the cast was accepted but the spell never reached the stack");
            else if (!o.LeftStack) return (CannotTell, "the spell did not leave the stack before the turn ended");
        }
        if (o.Problems.Count > 0) return (CannotTell, "the test could not finish the position: " + string.Join("; ", o.Problems.Distinct()));

        if (!isPermanent && o.Changes.Count == 0)
        {
            // The position has no combat: a spell about attacking or blocking
            // creatures has nothing to act on, which proves nothing.
            if (System.Text.RegularExpressions.Regex.IsMatch(entity.OracleText ?? "", @"\b(attacking|blocking|attacked|blocked)\b"))
                return (CannotTell, "resolved with no change, but it acts on attacking or blocking creatures and the position has no combat");
            return (ChangesNothing, "resolved with no change to the game");
        }
        if (isPermanent)
        {
            if (!o.OnBattlefield) return (EntersWrong, $"did not stay on the battlefield (it is in {subject.Zone})");
            if (EntryProblem(entity, front, subject) is { } p) return (EntersWrong, p);
        }

        var absent = lines.Where(l => l.Presence == Presence.Absent).ToList();
        if (absent.Count > 0)
            return (MissingAbility, string.Join("; ", absent.Select(l => $"line {l.Line.Number} {Short(l.Line)}")));
        var unknown = lines.Where(l => l.Presence == Presence.CannotTell).ToList();
        if (unknown.Count > 0)
            return (CannotTell, string.Join("; ", unknown.Select(l => $"line {l.Line.Number} {Short(l.Line)}")));
        return (Works, "");
    }

    private static readonly Regex EntersTapped = new(@"^This (land|creature|artifact|permanent) enters tapped\.$", RegexOptions.Compiled);
    private static readonly Regex UnlessYouControlA = new(@"^This land enters tapped unless you control an? (basic land|Plains|Island|Swamp|Mountain|Forest)( or an? (Plains|Island|Swamp|Mountain|Forest))?\.$", RegexOptions.Compiled);
    private static readonly Regex FastLand = new(@"^This land enters tapped unless you control two or fewer other lands\.$|^If you control two or more other lands, this land enters tapped\.$", RegexOptions.Compiled);
    private static readonly Regex ShockLand = new(@"^As this land enters, you may pay 2 life\. If you don't, it enters tapped\.$", RegexOptions.Compiled);
    private static readonly HashSet<string> Evergreen = new(StringComparer.OrdinalIgnoreCase)
    {
        "Flying", "First strike", "Double strike", "Deathtouch", "Lifelink", "Trample", "Vigilance",
        "Haste", "Reach", "Menace", "Hexproof", "Indestructible", "Defender", "Shadow",
    };
    private static readonly Regex SelfPowerToughness = new(
        @"gets \+\d+/\+\d+ as long as you control an? (Plains|Island|Swamp|Mountain|Forest)\.$" +
        @"|power (and toughness )?(is|are each) equal to (1 plus )?the number of (basic land types|lands)" +
        @"|gets \+\d+/\+\d+ for each other artifact you control\.$" +
        @"|^Delirium — As long as there are four or more card types among cards in your graveyard, \S.* gets \+\d+/\+\d+",
        RegexOptions.Compiled);
    private static readonly Regex AdditionalCost = new(@"^As an additional cost to cast this spell, (?<may>you may )?", RegexOptions.Compiled);

    /// <summary>
    /// Lines the check can settle by what happened in the game rather than by
    /// which objects exist. Alice controls 22 lands including every basic
    /// land type, and answers "yes" to "you may pay 2 life".
    /// </summary>
    private static LineVerdict Refine(LineVerdict v, RealGameProbe.Observation o, bool? flashOffered)
    {
        if (ByActivation(v, o) is { } activated) return activated;
        var text = v.Line.Text;
        LineVerdict By(bool ok, string present, string absent) =>
            new(v.Line, ok ? Presence.Present : Presence.Absent, ok ? present : absent);
        if (o.EnteredTapped is { } tapped)
        {
            if (EntersTapped.IsMatch(text)) return By(tapped, "entered tapped", "entered untapped");
            if (UnlessYouControlA.IsMatch(text)) return By(!tapped, "entered untapped (the condition holds)", "entered tapped although the condition holds");
            if (FastLand.IsMatch(text)) return By(tapped, "entered tapped (Alice has many lands)", "entered untapped although Alice has many lands");
            if (ShockLand.IsMatch(text))
                return By(!tapped && o.Changes.Contains("Alice life"), "2 life paid, entered untapped", "the 2 life was not asked for or not paid");
        }
        if (o.Live is { } live && o.Subject is Creature printed)
        {
            // CR 702 — an evergreen keyword the creature prints is on it as
            // the game computes it (CR 613), or it is missing.
            if (v.Line.Kind == LineKind.Keyword)
            {
                var words = v.Line.Keyword is { } kw ? new[] { kw } : text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                if (words.All(w => Evergreen.Contains(w)))
                {
                    var missing = words.Where(w => !live.Keywords.Contains(w)).ToList();
                    return By(missing.Count == 0, "on the creature in play", "the creature in play lacks " + string.Join(", ", missing).ToLowerInvariant());
                }
            }
            // CR 604.3 / 613.4 — a self power/toughness ability whose condition
            // Alice's position meets (she controls every basic land type, 22
            // lands, an artifact creature, and four card types in her graveyard).
            if (SelfPowerToughness.IsMatch(text))
                return By((live.Power, live.Toughness) != (printed.BasePower, printed.BaseToughness),
                    $"applied ({live.Power}/{live.Toughness})",
                    $"its condition holds but it is {live.Power}/{live.Toughness}, its printed size");
        }
        if (v.Line.Kind == LineKind.Keyword && v.Line.Keyword == "Flash" && flashOffered is { } offered)
            return By(offered, "offered as a response", "not offered as a response with mana available");
        if (v.Line.Kind == LineKind.Keyword && v.Line.Keyword == "Cascade" && o.ReachedStack)
            return By(o.Questions.Any(q => q.StartsWith("Cascade", StringComparison.Ordinal)), "cascade asked to cast the card it found", "casting it did not cascade");
        if (v.Line.Kind == LineKind.Keyword && v.Line.Keyword == "Devoid")
            return By(Majik.Core.Cards.CardColors.GetColors(o.Subject).Count == 0, "colourless", "has a colour");
        if (v.Line.Kind == LineKind.CastCost && AdditionalCost.Match(text) is { Success: true } ac && o.ReachedStack)
        {
            if (o.CostChanges.Count > 0) return new LineVerdict(v.Line, Presence.Present, "paid as it was cast");
            return ac.Groups["may"].Success
                ? new LineVerdict(v.Line, Presence.CannotTell, "optional cost, not paid")
                : new LineVerdict(v.Line, Presence.Absent, "cast without paying it");
        }
        return v;
    }

    /// <summary>CR 110.1 / 208 / 306.5b — printed types, power and toughness, loyalty.</summary>
    private static string? EntryProblem(CardEntity entity, string front, ICard card)
    {
        var problems = new List<string>();
        var printed = TypesOf(front);
        var built = card.CardTypes.Select(t => t.ToString()).ToHashSet();
        var missing = printed.Where(t => t is not ("Kindred" or "Tribal") && !built.Contains(t)).ToList();
        if (missing.Count > 0) problems.Add("missing type " + string.Join(", ", missing));
        if (front.Contains("Legendary") && !card.HasSupertype(CardSupertype.Legendary)) problems.Add("not legendary");
        if (card is Creature c && !entity.TypeLine.Contains("//"))
        {
            if (int.TryParse(entity.Power, out var pw) && c.BasePower != pw) problems.Add($"power {c.BasePower}, printed {pw}");
            if (int.TryParse(entity.Toughness, out var th) && c.BaseToughness != th) problems.Add($"toughness {c.BaseToughness}, printed {th}");
        }
        if (entity.Loyalty is { } loyalty && card is Planeswalker pwk && pwk.StartingLoyalty != loyalty)
            problems.Add($"starting loyalty {pwk.StartingLoyalty}, printed {loyalty}");
        return problems.Count > 0 ? string.Join("; ", problems) : null;
    }

    private static readonly string[] TypeWords = { "Artifact", "Creature", "Enchantment", "Land", "Planeswalker", "Battle", "Instant", "Sorcery", "Kindred", "Tribal" };

    private static HashSet<string> TypesOf(string typeLine)
    {
        var head = typeLine.Split('—')[0];
        return head.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(TypeWords.Contains).ToHashSet();
    }

    private static string Short(OracleLine l)
    {
        var t = l.Kind == LineKind.Keyword ? l.Keyword! : l.Text;
        return t.Length > 60 ? t[..57] + "..." : t;
    }

    private static readonly Regex GuidLike = new(@"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}", RegexOptions.Compiled);

    private static string Clean(string message)
    {
        var m = GuidLike.Replace(message, "<id>").Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');
        return m.Length > 140 ? m[..137] + "..." : m;
    }

    // ---- report ----------------------------------------------------------

    public static string DeckTable(IReadOnlyList<DeckEntry> entries, IReadOnlyDictionary<string, CardResult> results)
    {
        var sb = new StringBuilder();
        sb.Append("deck\tlist\tcard\tcopies\tstatus\tdetail\n");
        foreach (var e in entries)
        {
            var r = results[e.Card];
            sb.Append(e.Deck).Append('\t').Append(e.List).Append('\t').Append(e.Card).Append('\t').Append(e.Copies)
                .Append('\t').Append(r.Status).Append('\t').Append(r.Detail).Append('\n');
        }
        return sb.ToString();
    }

    public static string LineTable(IReadOnlyDictionary<string, CardResult> results)
    {
        var sb = new StringBuilder();
        sb.Append("card\tline\tkind\tverdict\twhy\ttext\n");
        foreach (var r in results.Values.OrderBy(r => r.Name, StringComparer.Ordinal))
            foreach (var v in r.Lines)
                sb.Append(r.Name).Append('\t').Append(v.Line.Number).Append('\t').Append(v.Line.Kind)
                    .Append(v.Line.Keyword is { } k ? ":" + k : "").Append('\t').Append(Verdict(v.Presence)).Append('\t')
                    .Append(v.Why).Append('\t').Append(v.Line.Text.Replace('\t', ' ')).Append('\n');
        return sb.ToString();
    }

    private static string Verdict(Presence p) => p switch
    {
        Presence.Present => "present",
        Presence.Absent => "absent",
        Presence.CannotTell => "cannot tell",
        _ => "judged by the cast",
    };

    public static string Summary(IReadOnlyList<DeckEntry> entries, IReadOnlyDictionary<string, CardResult> results)
    {
        var sb = new StringBuilder();
        sb.Append("# Built-in decks in a real game\n\n");
        sb.Append("Generated by `BuiltInDeckCoverageTests` (Majik.Core.Api.Tests/DeckCoverage). Do not edit by hand:\n");
        sb.Append("run the test with `MAJIK_UPDATE_DECK_COVERAGE=1` to regenerate it.\n\n");
        sb.Append("Each card of each deck (main deck and sideboard) is played in a real game through the game facade,\n");
        sb.Append("cards built by the dispatcher, the seat answered as a player's client answers it. Statuses:\n\n");
        sb.Append("- **works**: it can be cast (or played), it changes the game (or enters as printed), every printed ability line has an engine object, and each non-mana activated ability of the permanent, activated once, resolves and changes the game.\n");
        sb.Append("  An instant, a card with flash and a card with a land face are tried in their own main phase and in response to spells, and judged on the better window.\n");
        sb.Append("- **cannot be cast** / **cannot be played**: it is not offered, or the cast is rejected or never reaches the stack.\n");
        sb.Append("- **cast changes nothing**: an instant or sorcery that resolves without changing the game.\n");
        sb.Append("- **enters wrong**: a permanent that does not enter with its printed types, power and toughness, or loyalty.\n");
        sb.Append("- **missing ability**: a printed ability line has no engine object in a real game, or an activated ability resolves with no change.\n");
        sb.Append("- **engine fault**: the engine reported a fault while the card was played.\n");
        sb.Append("- **cannot tell**: the check could not decide (for example, the line is implemented in a way it cannot see). Not counted as working.\n\n");
        sb.Append("Per-card details: `deck-coverage.tsv`; per-line details: `card-lines.tsv`.\n\n");
        sb.Append("| Deck | Cards | Works | Defects | Cannot tell | Fully working |\n|---|---|---|---|---|---|\n");
        foreach (var deck in entries.GroupBy(e => e.Deck).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var cards = deck.Select(e => e.Card).Distinct().ToList();
            var works = cards.Count(c => results[c].Status == Works);
            var defects = cards.Count(c => IsDefect(results[c].Status));
            var unknown = cards.Count - works - defects;
            sb.Append($"| {BotDeckCatalog.Label(deck.Key)} | {cards.Count} | {works} | {defects} | {unknown} | {(works == cards.Count ? "yes" : "no")} |\n");
        }
        sb.Append("\nCounts are distinct cards (main deck and sideboard together), not copies.\n");
        return sb.ToString();
    }
}
