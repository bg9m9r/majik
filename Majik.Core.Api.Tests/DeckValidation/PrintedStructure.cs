using System.Text.Json;
using System.Text.RegularExpressions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Parsing;
using Majik.Core.CardText;
using Majik.Core.Definitions;
using Majik.Core.CardData.MDFCs;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Api.Tests.DeckValidation;

/// <summary>
/// Line 0, the structural comparison (#5378, step L4 of the line-shape proof
/// design, section 7.5): the printed characteristics of a card as the engine
/// builds it, face by face, against the card data. No game is played. The card
/// is built the way a player's game builds it (<see cref="GameFacade.Create"/>
/// on a deck: the one build path, whatever made the card: a definition, a
/// factory, a binder or a template). Compared for each face: name, mana cost,
/// colours, supertypes, types, subtypes, power, toughness and loyalty
/// (CR 109.3, 202, 205, 208, 306.5).
/// <list type="bullet">
/// <item>A face the built card carries and that differs from the card data is
/// a difference: the card is wrong (<see cref="Differences"/>).</item>
/// <item>A face the card data prints and the built card does not carry (a
/// transforming card built as its front face alone, a split card built as one
/// shell) is <see cref="FacesNotBuilt"/>: the card cannot claim line 0.</item>
/// </list>
/// </summary>
public static class PrintedStructure
{
    /// <summary>The printed characteristics of one face, in a form that two
    /// faces compare by equality of their <see cref="Describe"/> lines.</summary>
    public sealed record FaceChars(
        string Name, string ManaCost, IReadOnlyList<string> Colors, IReadOnlyList<string> Supertypes,
        IReadOnlyList<string> Types, IReadOnlyList<string> Subtypes, string Power, string Toughness, string Loyalty,
        bool Changeling = false)
    {
        /// <summary>One line, the same for two faces with the same characteristics.</summary>
        public string Describe() =>
            $"{ManaCost} [{string.Join("", Colors)}] {string.Join(" ", Supertypes)} {string.Join(" ", Types)} - {string.Join(" ", Subtypes)} {Power}/{Toughness} L{Loyalty}";
    }

    /// <summary>What the structural comparison found for one card.</summary>
    /// <param name="Differences">A face the built card carries differs from the card data, one entry for each field.</param>
    /// <param name="FacesNotBuilt">Names of the faces the card data prints that the built card does not carry.</param>
    public sealed record Result(string Card, IReadOnlyList<string> Differences, IReadOnlyList<string> FacesNotBuilt)
    {
        public IReadOnlyList<string> UnreadParagraphs { get; init; } = [];

        /// <summary>Every face is built and equal to the card data.</summary>
        public bool IsProved => Differences.Count == 0 && FacesNotBuilt.Count == 0 && UnreadParagraphs.Count == 0;
    }

    private static readonly Lazy<IReadOnlyDictionary<string, Result>> Pool = new(CompareThePool);

    /// <summary>The result for every card of the pool, by card name. Built once
    /// per process (about 3 seconds).</summary>
    public static IReadOnlyDictionary<string, Result> Results() => Pool.Value;

    /// <summary>The cards with a face the built card gets wrong, with what differs.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Differences() =>
        Results().Values.Where(r => r.Differences.Count > 0).ToDictionary(r => r.Card, r => r.Differences, StringComparer.Ordinal);

    /// <summary>The ledger of missing physical faces and incomplete printed permanent faces.</summary>
    public static IReadOnlyList<string> FacesNotBuilt() =>
        Results().Values.Where(r => r.FacesNotBuilt.Count > 0 || r.UnreadParagraphs.Count > 0).Select(r => r.Card).OrderBy(c => c, StringComparer.Ordinal).ToList();

    /// <summary>Cards whose built card differs from the card data in a way that is not yet fixed: one entry
    /// for each, sorted by name, each value starting with its open item. They are not proved. The list only
    /// shrinks: a card that no longer differs must leave it.</summary>
    public static readonly IReadOnlyDictionary<string, string> KnownDifferences = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Invasion of Alara // Awaken the Maelstrom"] = "#5506 the back spell's all-colors ability is pending the transformed cast path",
        ["The Aetherspark"] = ShellItem,
        ["Unlicensed Hearse"] = ShellItem,
    };

    private const string ShellItem = "#5420 the built shell drops a printed loyalty or star power and toughness";

    /// <summary>The item of the cards whose built card lacks a face the card data prints.</summary>
    public const string FacesNotBuiltItem = "#5418 the built card carries no data for the other faces it prints";

    /// <summary>The card the pool holds under <paramref name="card"/>'s name (a printing's own name or a face's resolves to it).</summary>
    private static string? RowName(string card) => EmbeddedCardRepository.Shared.GetByName(card)?.Name;

    /// <summary>Whether the card's structure is proved: every face of the card data is built and equal.
    /// A card the pool does not hold is not proved.</summary>
    public static bool IsProved(string card) => RowName(card) is { } row && Results().TryGetValue(row, out var r) && r.IsProved;

    /// <summary>Why the card's structure is not proved, starting with its open item; null when it is proved.</summary>
    public static string? NotProvedBecause(string card)
    {
        if (RowName(card) is not { } row || !Results().TryGetValue(row, out var r)) return $"{card} is not in the card data";
        if (r.IsProved) return null;
        if (KnownDifferences.TryGetValue(row, out var known)) return known;
        if (r.Differences.Count > 0) return $"no item names: {string.Join("; ", r.Differences)}";
        if (r.UnreadParagraphs.Count > 0)
        {
            var issue = EmbeddedCardRepository.Shared.GetByName(row)?.Print.Faces[0].Printed.Subtypes.Contains(CardSubtype.Siege) == true
                ? 5525 : 5418;
            return $"#{issue} unread face text: {string.Join("; ", r.UnreadParagraphs)}";
        }
        return FacesNotBuiltItem;
    }

    // ── the pool ────────────────────────────────────────────────────────

    private static IReadOnlyDictionary<string, Result> CompareThePool()
    {
        // Building the pool reports a fault for each flashback cost the engine cannot pay;
        // that is no test's: the work runs where no test's flow can see it.
        using var _ = ExecutionContext.SuppressFlow();
        return Task.Run(() =>
        {
            var repo = EmbeddedCardRepository.Shared;
            var results = new Dictionary<string, Result>(StringComparer.Ordinal);
            var pool = repo.Search(null, implementedOnly: false, limit: int.MaxValue);
            var oracleRows = pool.Where(row => row.Layout != "reversible_card").ToLookup(row => row.OracleId);
            foreach (var chunk in pool.Chunk(2000))
            {
                // The cards as a player's game builds them: one card for each shell in the library, in deck order.
                var shells = chunk.Select(DeckCardShellBuilder.Build).ToList();
                var table = new List<SeatSetup>
                {
                    new("deck check", shells),
                    new("opponent", Array.Empty<ICard>()),
                };
                using var facade = GameFacade.Create(new GameSetup(table, repo, new GameOptions { UnprovedCardsArePlayable = false }));
                var built = facade.Seats[0].Zones.GetZone(ZoneType.Library).GetCards().ToList();
                if (built.Count != chunk.Length)
                    throw new InvalidOperationException($"The pool check built {built.Count} cards for {chunk.Length} names.");
                for (var i = 0; i < chunk.Length; i++)
                {
                    var row = chunk[i];
                    var canonical = row.Layout == "reversible_card" ? oracleRows[row.OracleId].Single() : row;
                    var runtime = Compare(row, built[i], facade.Seats[0]);
                    var physical = ComparePrint(canonical, (built[i] as Card)?.PrintedDefinition);
                    results.Add(row.Name, runtime with { Differences = [.. runtime.Differences, .. physical] });
                }
            }
            return (IReadOnlyDictionary<string, Result>)results;
        }).GetAwaiter().GetResult();
    }

    // ── comparison ──────────────────────────────────────────────────────

    /// <summary>The comparison of one built card with its row of the card data.</summary>
    public static Result Compare(CardEntity row, ICard built, Player? owner)
    {
        var differences = new List<string>();
        var notBuilt = new List<string>();
        var carried = BuiltFaces(built, owner);
        foreach (var expected in ExpectedFaces(row))
        {
            // A reversible printing prints the same face twice: the card it prints is built once.
            var match = carried.FirstOrDefault(c => c.Name == expected.Name);
            if (match is null)
            {
                notBuilt.Add(expected.Name);
                continue;
            }
            // The discrepant Regent printing's positions map to an ordinary Dragon and its Omen.
            // The raw printing is checked independently. Rules characteristics follow the canonical face.
            var canonical = row.CanonicalRow is { Faces.Count: > 1 } alias
                ? ExpectedFaces(alias).Single(f => f.Name == expected.Name) : expected;
            foreach (var d in Diff(canonical, match))
                differences.Add($"{expected.Name}: {d}");
        }
        var unread = new List<string>();
        if (row.Layout is "transform" or "flip" && row.Faces.Count > 1)
        {
            var definition = (built as Card)?.Definition;
            var record = CardRecords.All.GetValueOrDefault(row.Name);
            var proved = record?.TextHash == CardRecords.TextHash(row)
                ? record.Lines.Where(line => line.IsProved).ToDictionary(line => line.Line) : null;
            var number = 0;
            for (var ordinal = 0; ordinal < row.Faces.Count; ordinal++)
            {
                var face = row.Faces[ordinal];
                var matchesFace = definition is not null && definition.Layout == Layouts.FromSeed(row.Layout) && ordinal < definition.Faces.Count
                    && definition.Faces[ordinal].Printed.Name == face.Name;
                foreach (var line in CardText.LineSplitter.Lines(face.OracleText, face: face.Name))
                {
                    number++;
                    if (proved?.GetValueOrDefault(number)?.Text == line.RecordText) continue;
                    var registrations = matchesFace && built is Card card
                        ? card.PrintedAbilitiesOnFace(ordinal, new FaceParagraph(line.Number, line.Text)).ToList() : [];
                    if (matchesFace && built is Card permanent && permanent.BattlefieldRegistrationsMade.Any(entry =>
                        entry.FaceOrdinal == ordinal && entry.PrintedFrame?.SourceParagraph == new FaceParagraph(line.Number, line.Text)))
                        continue;
                    var rest = UnreadText(line.Text, face, registrations, row.Layout == "flip");
                    if (rest is not null) unread.Add($"{face.Name} [{line.Number}]: {rest}");
                }
            }
        }
        return new Result(row.Name, differences, notBuilt.Distinct(StringComparer.Ordinal).ToList())
        {
            UnreadParagraphs = unread,
        };
    }

    // CR 113.2c, 602.1. Compare the installed objects with the whole printed instruction.
    // A closure or a display label cannot tell us which costs, effects or riders it implements.
    private static string? UnreadText(string line, CardEntityFace face, List<IAbility> registrations, bool flip)
    {
        if (registrations.Count == 0) return line;
        var keywords = PrintedKeywordLines.Parse(line);
        if (keywords.Count > 0)
        {
            var missing = new List<string>();
            foreach (var keyword in keywords)
            {
                var marker = registrations.OfType<KeywordAbility>().FirstOrDefault(m =>
                    m.Keyword == keyword.Name && m.Parameter == keyword.Parameter && m.Arg == keyword.Arg);
                if (marker is not null && (KeywordMarkers.IsReadFromMarker(marker.Keyword)
                    || marker.Keyword is "Daybound" or "Nightbound" or "Devoid"))
                    registrations.Remove(marker);
                else
                {
                    var start = line.IndexOf(keyword.Printed, StringComparison.OrdinalIgnoreCase);
                    missing.Add(start >= 0 ? line.Substring(start, keyword.Printed.Length) : keyword.Printed);
                }
            }
            return missing.Count == 0 ? null : missing.Count == keywords.Count ? line : string.Join(", ", missing);
        }

        var printed = new CardEntity { Name = face.Name, TypeLine = face.TypeLine ?? "Creature" };
        if (flip)
        {
            var frames = PrintedFlipFaces.ReadLine(line, printed).ToList();
            if (frames.OfType<OracleTriggeredAbilityBinder.PrintedDiesTrigger>()
                    .Any(frame => frame.EffectText == OracleTriggeredAbilityBinder.ReturnFlipped.Wording) &&
                registrations.OfType<TriggeredAbility>().Any(a => a.Effects is [OracleTriggeredAbilityBinder.ReturnFlipped])) return null;
            if (registrations.OfType<TriggeredAbility>().Any(ability => ability.Effects is [PrintedFlipFaces.BoundTrigger bound]
                    && frames.Contains(bound.Frame with { SourceParagraph = null }))) return null;
            if (registrations.OfType<ActivatedAbility>().Any(ability => ability.Definition is ActivatedAbilityDef definition
                    && ability.Effects is [ActivatedAbilityDef.BoundEffect bound] && bound.Node == definition.Effect
                    && ability.Costs.Count == definition.Costs.Count && ability.IsSorcerySpeed == definition.Timing.SorcerySpeed
                    && frames.OfType<PrintedTransformCreatureFaces.PrintedActivation>().Any(frame => frame.Ability == definition))) return null;
            return line;
        }

        foreach (var ability in registrations.OfType<ActivatedAbility>())
        {
            if (ability.Definition is not ActivatedAbilityDef node
                || ability.Effects is not [ActivatedAbilityDef.BoundEffect bound]
                || bound.Node != node.Effect || ability.Costs.Count != node.Costs.Count
                || ability.IsSorcerySpeed != node.Timing.SorcerySpeed) continue;
            if (node == Grammar.Engine.ReadLine<ActivatedAbilityDef>(line, printed, out _)) return null;
            if (node is { Costs: [CostDef.Mana mana], Effect: EffectDef.TransformSelf, Targets.Count: 0 }
                && node.Timing == TimingDef.AnyTime
                && SelfReference.Normalise(line, printed) == $"{mana.Cost}: Transform ~.") return null;
        }
        var outputs = OracleManaBinder.ReadUnrestrictedTapManaLine(line);
        if (outputs.Count > 0 && registrations.OfType<ManaAbility>()
            .Where(a => a.TapsAsCost && !a.IsDynamic && !a.HasAdditionalCost)
            .Select(a => a.ManaGenerated).OrderBy(m => m.ToBraceString(), StringComparer.Ordinal)
            .SequenceEqual(outputs.OrderBy(m => m.ToBraceString(), StringComparer.Ordinal))) return null;
        return line;
    }

    // Independent of the compiler: compare the record on the returned instance, in seed order.
    // The runtime comparison above separately guards what the existing rules paths actually use.
    public static IEnumerable<string> ComparePrint(CardEntity row, Majik.Core.Definitions.CardDefinition? print)
    {
        if (print is null || print.DefinitionKey != row.OracleId || print.Name != row.Name)
        {
            yield return $"physical definition missing or replaced for {row.Name} ({row.OracleId})";
            yield break;
        }
        IReadOnlyList<CardEntityFace> expected = row.Faces.Count > 0 ? row.Faces :
            [new(row.Name, row.ManaCost, row.TypeLine, row.OracleText, row.Power, row.Toughness,
                 row.Loyalty, string.IsNullOrEmpty(row.PrintedColorsJson) ? null : JsonSerializer.Deserialize<string[]>(row.PrintedColorsJson),
                 row.ColorIndicator, row.Defense)];
        if (print.Faces.Count != expected.Count)
        {
            yield return $"physical face count {print.Faces.Count}, expected {expected.Count}";
            yield break;
        }
        for (var i = 0; i < expected.Count; i++)
        {
            var face = print.Faces[i].Printed;
            var seed = expected[i];
            var colors = face.PrintedColors?.Select(ColourLetter);
            if (face.Name != seed.Name || face.ManaCost != (seed.ManaCost ?? "") || face.TypeLine != seed.TypeLine
                || face.PrintedPower != seed.Power || face.PrintedToughness != seed.Toughness
                || face.Loyalty != seed.Loyalty || face.Defense != seed.Defense || face.OracleText != seed.OracleText
                || !face.ColorIndicator.Select(ColourLetter).SequenceEqual(seed.ColorIndicator ?? [])
                || (colors is null) != (seed.Colors is null) || !(colors ?? []).SequenceEqual(seed.Colors ?? []))
                yield return $"physical face {i} ({seed.Name}) differs from its seed record";
        }
    }

    private static IEnumerable<string> Diff(FaceChars expected, FaceChars built)
    {
        if (expected.ManaCost != built.ManaCost) yield return $"mana cost {built.ManaCost} (card data {expected.ManaCost})";
        if (!expected.Colors.SequenceEqual(built.Colors)) yield return $"colours {string.Join("", built.Colors)} (card data {string.Join("", expected.Colors)})";
        if (!expected.Supertypes.SequenceEqual(built.Supertypes)) yield return $"supertypes {string.Join(" ", built.Supertypes)} (card data {string.Join(" ", expected.Supertypes)})";
        if (!expected.Types.SequenceEqual(built.Types)) yield return $"types {string.Join(" ", built.Types)} (card data {string.Join(" ", expected.Types)})";
        // CR 702.73a: a changeling is every creature type, so the engine's card carries all of them besides the printed ones.
        var subtypesEqual = built.Changeling ? expected.Subtypes.All(built.Subtypes.Contains) : expected.Subtypes.SequenceEqual(built.Subtypes);
        if (!subtypesEqual) yield return $"subtypes {string.Join(" ", built.Subtypes)} (card data {string.Join(" ", expected.Subtypes)})";
        if (!SameStat(expected.Power, built.Power)) yield return $"power {built.Power} (card data {expected.Power})";
        if (!SameStat(expected.Toughness, built.Toughness)) yield return $"toughness {built.Toughness} (card data {expected.Toughness})";
        // A planeswalker that prints X for its loyalty (Nissa, Steward of Elements) has 0 until it enters (CR 107.3m, 306.5b).
        var loyaltyEqual = expected.Loyalty == built.Loyalty || (expected.Loyalty == "" && built.Loyalty == "0" && expected.Types.Contains("Planeswalker"));
        if (!loyaltyEqual) yield return $"loyalty {built.Loyalty} (card data {expected.Loyalty})";
    }

    /// <summary>A power or toughness printed as a number is that number. One printed with a star
    /// ("*", "1+*") is a characteristic-defining ability (CR 208.2, 604.3): the card carries the
    /// number before the star, or 0 (a card that carries only the star's placeholder), and the
    /// ability is the rules line the star belongs to, proved with that line.</summary>
    private static bool SameStat(string printed, string built) =>
        !printed.Contains('*', StringComparison.Ordinal) ? printed == built
        : built == "0" || (printed.EndsWith("+*", StringComparison.Ordinal) && built == printed[..^2]);

    // ── what the card data prints ───────────────────────────────────────

    private static readonly HashSet<string> SupertypeWords = new(StringComparer.Ordinal) { "Legendary", "Basic", "Snow", "World", "Ongoing" };
    private static readonly string[] ColourOrder = ["W", "U", "B", "R", "G"];

    /// <summary>The faces the card data prints: the card's own for a single-faced card, each face
    /// of <see cref="CardEntity.Faces"/> for any other. A face with no colour list has the colours of
    /// its mana cost (CR 202.2).</summary>
    public static IReadOnlyList<FaceChars> ExpectedFaces(CardEntity row)
    {
        if (row.Faces.Count == 0)
            return [Printed(row.Name, row.ManaCost, row.TypeLine, row.Power, row.Toughness, row.Loyalty, JsonSerializer.Deserialize<string[]>(row.Colors))];
        return row.Faces.Select(f => Printed(f.Name, f.ManaCost, f.TypeLine ?? "", f.Power, f.Toughness, f.Loyalty, f.Colors?.ToArray())).ToList();
    }

    private static FaceChars Printed(string name, string? manaCost, string typeLine, string? power, string? toughness, int? loyalty, string[]? colours)
    {
        // "Time Lord" is one subtype of two words (CR 205.3m).
        var halves = typeLine.Replace("Time Lord", "Time-Lord", StringComparison.Ordinal).Split('—', 2, StringSplitOptions.TrimEntries);
        var words = halves[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var subtypes = halves.Length > 1 ? halves[1].Split(' ', StringSplitOptions.RemoveEmptyEntries) : [];
        var cost = Normalise(manaCost);
        return new FaceChars(
            name, cost,
            Ordered(colours ?? ColoursOf(cost)),
            words.Where(SupertypeWords.Contains).OrderBy(w => w, StringComparer.Ordinal).ToList(),
            words.Where(w => !SupertypeWords.Contains(w)).OrderBy(w => w, StringComparer.Ordinal).ToList(),
            subtypes.Select(Label).OrderBy(w => w, StringComparer.Ordinal).ToList(),
            power ?? "", toughness ?? "", loyalty?.ToString() ?? "");
    }

    private static string Normalise(string? cost) => (cost ?? "").Replace(" ", "");

    private static IReadOnlyList<string> Ordered(IEnumerable<string> colours) =>
        ColourOrder.Where(colours.ToHashSet().Contains).ToList();

    private static IEnumerable<string> ColoursOf(string cost) =>
        Regex.Matches(cost, @"\{([^}]+)\}").SelectMany(m => m.Groups[1].Value.Split('/')).Where(ColourOrder.Contains);

    /// <summary>A subtype by its letters and digits: the engine's enum member for "Urza's" is
    /// "Urzas" and for "Power-Plant" "PowerPlant" (the label a client shows is #4373's).</summary>
    private static string Label(string subtype) => Regex.Replace(subtype, "[^A-Za-z0-9]", "");

    // ── what the built card carries ─────────────────────────────────────

    /// <summary>The faces a built card carries: the card itself (or each half of a split card), an
    /// adventure's, a modal double-faced card's castable back face and a transforming card's back face.</summary>
    public static IReadOnlyList<FaceChars> BuiltFaces(ICard card, Player? owner)
    {
        var faces = new List<FaceChars>();
        var split = card is Card { SplitSpec: { } spec } ? spec : null;
        if (split is not null)
        {
            faces.Add(OfHalf(split.Left));
            faces.Add(OfHalf(split.Right));
        }
        else
        {
            faces.Add(OfCard(card));
        }
        if (card is not Card c) return faces;
        if (c.AdventureSpec is { } adventure)
            faces.Add(new FaceChars(adventure.Name, Normalise(adventure.ManaCost.ToBraceString()),
                Ordered(ColoursOf(Normalise(adventure.ManaCost.ToBraceString()))), [], [adventure.AdventureType.ToString()], ["Adventure"], "", "", ""));
        if (c.MdfcState?.CastableBackFace is { } back)
            faces.Add(OfCard(back.BuildCard(owner ?? throw new ArgumentNullException(nameof(owner), "a modal double-faced card's back face is built for an owner"))));
        // A card built from its definition carries its second face there.
        if (c.Definition is { Layout: Layout.Flip or Layout.ModalDfc, Faces.Count: 2 } twoFaced)
        {
            var alternate = twoFaced.Faces[1].Printed;
            faces.Add(new(alternate.Name, Normalise(alternate.ManaCost),
                Ordered((alternate.PrintedColors ?? new Seq<Majik.Core.ValueObjects.ManaColor>(alternate.ToCharacteristics().Colors)).Select(ColourLetter)),
                alternate.Supertypes.Select(s => s.ToString()).Order(StringComparer.Ordinal).ToArray(),
                alternate.Types.Select(t => t.ToString()).Order(StringComparer.Ordinal).ToArray(),
                alternate.Subtypes.Select(s => Label(s.ToString())).Order(StringComparer.Ordinal).ToArray(),
                alternate.PrintedPower ?? "", alternate.PrintedToughness ?? "", alternate.Loyalty?.ToString() ?? ""));
        }
        if (c.MdfcState?.BackFaceCharacteristics is { } transformed)
            faces.Add(OfBack(transformed));
        return faces;
    }

    private static FaceChars OfHalf(SplitHalfSpec half) =>
        new(half.Name, Normalise(half.ManaCost), Ordered(ColoursOf(Normalise(half.ManaCost))), [], [half.Type.ToString()], [], "", "", "");

    private static FaceChars OfBack(BackFaceCharacteristics back) =>
        new(back.Name, "", Ordered(back.Colors.Select(ColourLetter)),
            back.Supertypes.Select(s => s.ToString()).OrderBy(w => w, StringComparer.Ordinal).ToList(),
            back.Types.Select(t => t.ToString()).OrderBy(w => w, StringComparer.Ordinal).ToList(),
            back.Subtypes.Select(s => Label(s.ToString())).OrderBy(w => w, StringComparer.Ordinal).ToList(),
            back.HasPrintedPowerToughness ? back.Power.ToString() : "", back.HasPrintedPowerToughness ? back.Toughness.ToString() : "",
            back.Loyalty?.ToString() ?? "");

    private static FaceChars OfCard(ICard card)
    {
        var cost = Normalise(card is Card c ? c.ManaCost : card.ManaCost);
        var types = card is Card printed ? printed.PrintedCardTypes : card.CardTypes;
        var subtypes = card is Card printedSubtypes ? printedSubtypes.PrintedSubtypes : card.Subtypes;
        var pt = (card as Permanent)?.PrintedPowerToughness;
        return new FaceChars(
            card.Name, cost,
            Ordered(CardColors.GetColors(card).Select(ColourLetter)),
            card.Supertypes.Select(s => s.ToString()).OrderBy(w => w, StringComparer.Ordinal).ToList(),
            types.Select(t => t.ToString()).OrderBy(w => w, StringComparer.Ordinal).ToList(),
            subtypes.Select(s => Label(s.ToString())).OrderBy(w => w, StringComparer.Ordinal).ToList(),
            pt?.Power.ToString() ?? "", pt?.Toughness.ToString() ?? "",
            (card as Permanent)?.PrintedLoyalty?.ToString() ?? "",
            Changeling: card.Abilities.OfType<Majik.Core.Abilities.KeywordAbility>()
                .Any(k => string.Equals(k.Keyword, "Changeling", StringComparison.OrdinalIgnoreCase)));
    }

    private static string ColourLetter(Majik.Core.ValueObjects.ManaColor colour) => colour switch
    {
        Majik.Core.ValueObjects.ManaColor.White => "W",
        Majik.Core.ValueObjects.ManaColor.Blue => "U",
        Majik.Core.ValueObjects.ManaColor.Black => "B",
        Majik.Core.ValueObjects.ManaColor.Red => "R",
        Majik.Core.ValueObjects.ManaColor.Green => "G",
        _ => "",
    };
}
