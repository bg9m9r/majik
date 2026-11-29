using FluentAssertions;
using Majik.Bot.Decks;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests;

/// <summary>
/// Every permanent card of every built-in deck (main deck and sideboard),
/// built the way a real game builds it (<see cref="GameFacade.Create"/> with
/// deck shells) and put onto an otherwise empty battlefield, has its printed
/// characteristics as the game computes them (CR 613): card types, supertypes
/// and subtypes of its front face (CR 205), colours (CR 105.2, 202.2, 702.114a
/// devoid), printed power and toughness (CR 208), starting loyalty (CR 306.5b)
/// and its printed keyword abilities (CR 702). An evergreen keyword it has
/// in play that it neither prints nor mentions is also a mismatch.
///
/// <para>Known mismatches are listed in <see cref="Known"/> with their issue.
/// The list is exact: a new mismatch fails, and a listed one that no longer
/// occurs fails until its entry is removed.</para>
/// </summary>
[Trait("Category", "PrintedCharacteristics")]
public sealed class PrintedCharacteristicsInPlayTests(ITestOutputHelper output)
{
    private static readonly ICardRepository Repo = new EmbeddedCardRepository();

    /// <summary>"card|aspect" → why it is tolerated.</summary>
    private static readonly IReadOnlyDictionary<string, string> Known = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        // TypeLineParser treats "Badger Mole" as one multi-word creature type
        // with no enum value and drops it; whether CR 205.3m lists it as one
        // type or as Badger and Mole is still to be checked against the rules text.
        ["Badgermole Cub|subtypes"] = "Badger Mole: one type or two (CR 205.3m), unverified",
    };

    /// <summary>Keywords a permanent has on the battlefield, checked both ways.</summary>
    private static readonly string[] Evergreen =
    {
        "Flying", "First strike", "Double strike", "Deathtouch", "Lifelink", "Trample", "Vigilance",
        "Haste", "Reach", "Menace", "Hexproof", "Indestructible", "Defender", "Flash", "Shadow", "Devoid",
        "Prowess",
    };

    private static readonly string[] Supertypes = { "Legendary", "Basic", "Snow", "World" };
    private static readonly string[] Types = { "Artifact", "Creature", "Enchantment", "Land", "Planeswalker", "Battle", "Kindred" };

    [Fact]
    public void EveryBuiltInDeckPermanent_HasItsPrintedCharacteristics_InPlay()
    {
        var names = BotDeckCatalog.Archetypes
            .SelectMany(a => BotDeckCatalog.Get(a).Concat(BotDeckCatalog.GetSideboard(a)))
            .Distinct().OrderBy(n => n, StringComparer.Ordinal).ToList();
        var found = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var checkedCount = 0;
        foreach (var name in names)
        {
            var entity = Repo.GetByName(name)!;
            var front = entity.TypeLine.Split(" // ")[0];
            var frontWords = front.Split(" — ")[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (!frontWords.Intersect(Types.Except(new[] { "Kindred" })).Any()) continue; // not a permanent card
            checkedCount++;
            foreach (var (aspect, detail) in Compare(entity, front, frontWords, InPlay(name)))
            {
                if (aspect == "unchecked") { UncheckedKeywords.Add(name); continue; }
                var key = $"{name}|{aspect}";
                found[key] = found.TryGetValue(key, out var prior) ? $"{prior}; {detail}" : detail;
            }
        }

        output.WriteLine($"PRINTED checked={checkedCount} mismatches={found.Count} keywords-unchecked={UncheckedKeywords.Count} ({string.Join(", ", UncheckedKeywords)})");
        foreach (var (k, v) in found)
            output.WriteLine($"PRINTED [{(Known.ContainsKey(k) ? "known" : "NEW")}] {k}: {v}");
        found.Keys.Except(Known.Keys).Should().BeEmpty("a permanent must enter play with its printed characteristics");
        Known.Keys.Except(found.Keys).Should().BeEmpty("a listed mismatch no longer occurs: remove its entry");
    }

    private static Permanent InPlay(string name)
    {
        var facade = GameFacade.Create("Alice", "Bob",
            new[] { DeckCardShellBuilder.Build(Repo.GetByName(name)!) }, Array.Empty<ICard>(), cardRepo: Repo);
        var alice = facade.Alice;
        foreach (var zone in new[] { ZoneType.Hand, ZoneType.Library })
        {
            var z = alice.Zones.GetZone(zone);
            if (z.GetCards().FirstOrDefault() is Permanent p)
            {
                z.RemoveCard(p);
                alice.Zones.Battlefield.AddCard(p);
                p.SetZone(ZoneType.Battlefield);
                Facades.AddOrUpdate(p, facade);
                return p;
            }
        }
        throw new InvalidOperationException($"{name} was not built as a permanent");
    }

    private static readonly SortedSet<string> UncheckedKeywords = new(StringComparer.Ordinal);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Permanent, GameFacade> Facades = new();

    private static IEnumerable<(string Aspect, string Detail)> Compare(
        CardEntity entity, string front, string[] frontWords, Permanent p)
    {
        Facades.TryGetValue(p, out var facade);
        var cc = facade!.ContinuousEffects.Compute(p);

        // CR 202.1 — printed mana cost (front face of a multi-faced card).
        var printedCost = (entity.ManaCost ?? "").Split(" // ")[0];
        if (!entity.TypeLine.Contains(" // ") || printedCost.Length > 0)
        {
            var hasCost = p.ManaCost?.ToString() ?? "";
            if (!string.Equals(printedCost.Replace("{", "").Replace("}", ""), hasCost.Replace("{", "").Replace("}", ""), StringComparison.OrdinalIgnoreCase))
                yield return ("mana cost", $"printed {(printedCost.Length == 0 ? "none" : printedCost)} in play {(hasCost.Length == 0 ? "none" : hasCost)}");
        }

        // CR 205.4 — supertypes; CR 205.2 — card types.
        foreach (var s in Supertypes)
        {
            var printed = frontWords.Contains(s);
            var has = cc.Supertypes.Any(x => x.ToString() == s);
            if (printed != has) yield return ("supertype", printed ? $"not {s}" : $"is {s} but does not print it");
        }
        foreach (var t in Types.Where(t => t != "Kindred"))
        {
            var printed = frontWords.Contains(t);
            var has = cc.Types.Any(x => x.ToString() == t);
            if (printed != has) yield return ("type", printed ? $"not a {t}" : $"is a {t} but does not print it");
        }

        // CR 205.3 — subtypes of the front face.
        var printedSub = front.Contains(" — ")
            ? front.Split(" — ")[1].Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Norm).ToHashSet()
            : new HashSet<string>();
        var hasSub = cc.Subtypes.Select(x => Norm(x.ToString())).ToHashSet();
        var changeling = (entity.OracleText ?? "").Contains("Changeling", StringComparison.Ordinal); // CR 702.73a
        if (changeling ? !hasSub.IsSupersetOf(printedSub) : !printedSub.SetEquals(hasSub))
            yield return ("subtypes", $"printed [{string.Join(",", printedSub.Order())}] in play [{string.Join(",", hasSub.Order())}]");

        // CR 105.2 / 202.2 — colours; a multi-faced row has no top-level colours.
        if (!entity.TypeLine.Contains(" // "))
        {
            var printedColors = CardColors.ParseScryfallColors(entity.Colors).Select(c => c.ToString()).ToHashSet();
            var hasColors = CardColors.GetColors(p).Select(c => c.ToString()).ToHashSet();
            if (!printedColors.SetEquals(hasColors))
                yield return ("colours", $"printed [{string.Join(",", printedColors.Order())}] in play [{string.Join(",", hasColors.Order())}]");
        }

        // CR 208.1 — printed power and toughness (numbers only; a * is a CDA).
        if (p is Creature creature && int.TryParse(entity.Power, out var pw) && int.TryParse(entity.Toughness, out var th))
        {
            var cr = facade.ContinuousEffects.Compute(creature);
            if (cr.Power != pw || cr.Toughness != th)
                yield return ("size", $"printed {pw}/{th} in play {cr.Power}/{cr.Toughness}");
        }

        // CR 306.5b — starting loyalty.
        if (p is Planeswalker pwk && entity.Loyalty is { } loyalty && pwk.StartingLoyalty != loyalty)
            yield return ("loyalty", $"printed {loyalty} in play {pwk.StartingLoyalty}");

        // CR 702 — printed keyword abilities, and no unprinted evergreen one.
        // A multi-faced row carries no oracle text of its faces, so its
        // keywords cannot be read here (counted in the output, not checked).
        if (entity.OracleText is null) { yield return ("unchecked", "no oracle text for the face"); yield break; }
        var printedKw = PrintedKeywords(entity.OracleText);
        var hasKw = new HashSet<string>(cc.Keywords, StringComparer.OrdinalIgnoreCase);
        if (p is Creature c2) hasKw.UnionWith(facade.ContinuousEffects.EffectiveKeywords(c2));
        hasKw.UnionWith(p.Abilities.OfType<Majik.Core.Abilities.KeywordAbility>().Select(k => k.Keyword));
        var oracle = entity.OracleText ?? "";
        foreach (var k in Evergreen)
        {
            var printed = printedKw.Contains(k);
            var has = hasKw.Contains(k);
            if (printed && !has) yield return ("keywords", $"lacks {k.ToLowerInvariant()}");
            if (!printed && has && !oracle.Contains(k, StringComparison.OrdinalIgnoreCase))
                yield return ("keywords", $"has {k.ToLowerInvariant()}, which it neither prints nor mentions");
        }
    }

    /// <summary>Keywords printed on keyword lines: a line made only of
    /// comma-separated keywords, reminder text aside (CR 702.1).</summary>
    private static HashSet<string> PrintedKeywords(string oracle)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in oracle.Split('\n'))
        {
            var line = System.Text.RegularExpressions.Regex.Replace(raw, @"\([^)]*\)", "").Trim();
            var parts = line.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var matched = parts.Select(p => Evergreen.FirstOrDefault(k => p.StartsWith(k, StringComparison.OrdinalIgnoreCase))).ToList();
            if (parts.Length > 0 && matched.All(m => m != null)) result.UnionWith(matched!);
        }
        return result;
    }

    private static string Norm(string s) => new string(s.Where(char.IsLetter).ToArray()).ToLowerInvariant();
}
