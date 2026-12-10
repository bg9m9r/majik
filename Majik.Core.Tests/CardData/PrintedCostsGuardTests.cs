using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Api;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Zones;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// #3829 — a card's mana cost is the card data's (CR 202.1). Every implemented
/// card is built the way a game builds it (one <see cref="GameFacade"/>, named
/// factories routed) and its mana cost must equal its printed cost: the front
/// face's for a double-faced, modal or adventure card. A split card's cost off
/// the stack is both halves' (CR 709.4b) and is checked against both.
/// </summary>
[Trait("Category", "Guard")]
public sealed class PrintedCostsGuardTests(ITestOutputHelper output)
{
    private static readonly EmbeddedCardRepository Repo = new();
    private static readonly Regex Symbol = new(@"\{[^}]+\}");

    /// <summary>The symbols of a cost, as a sorted multiset ("{U}{R}{W}" and
    /// "{W}{U}{R}" are the same cost).</summary>
    internal static string Canonical(string? cost)
    {
        var symbols = Symbol.Matches(cost ?? "").Select(m => m.Value.ToUpperInvariant()).ToList();
        var generic = symbols.Select(s => int.TryParse(s.Trim('{', '}'), out var n) ? n : 0).Sum();
        var rest = symbols.Where(s => !int.TryParse(s.Trim('{', '}'), out _)).OrderBy(s => s, StringComparer.Ordinal);
        return (generic > 0 ? $"{{{generic}}}" : "") + string.Concat(rest);
    }

    /// <summary>The comparison keeps every symbol: a Phyrexian or hybrid pip is
    /// not its plain colour (CR 107.4e-f), and only the order of symbols and
    /// the split of generic mana are ignored.</summary>
    [Theory]
    [InlineData("{R/P}", "{R}", false)]
    [InlineData("{1}{B/P}{B/P}", "{1}{B}{B}", false)]
    [InlineData("{B/R}{B/R}", "{B}{R}", false)]
    [InlineData("{2/W}", "{2}{W}", false)]
    [InlineData("{W}{U}{R}", "{U}{R}{W}", true)]
    [InlineData("{1}{1}{G}", "{2}{G}", true)]
    public void Canonical_KeepsEverySymbol(string a, string b, bool same)
        => (Canonical(a) == Canonical(b)).Should().Be(same);

    /// <summary>Cards whose printed cost this guard cannot check, each with its
    /// reason and item. Shrink-only: a card leaves when it can be checked, and
    /// no card joins.</summary>
    internal static readonly Dictionary<string, string> Unchecked = new(StringComparer.Ordinal)
    {
        ["Agadeem's Awakening // Agadeem, the Undercrypt"] = NoFaceCosts,
        ["Ajani, Nacatl Pariah // Ajani, Nacatl Avenger"] = NoFaceCosts,
        ["Akoum Warrior // Akoum Teeth"] = NoFaceCosts,
        ["Anointed Procession // Anointed Procession"] = SameNameFaces,
        ["Bala Ged Recovery // Bala Ged Sanctuary"] = NoFaceCosts,
        ["Birds of Paradise // Birds of Paradise"] = SameNameFaces,
        ["Birgi, God of Storytelling // Harnfel, Horn of Bounty"] = NoFaceCosts,
        ["Blackbloom Rogue // Blackbloom Bog"] = NoFaceCosts,
        ["Blood Crypt // Blood Crypt"] = SameNameFaces,
        ["Boggart Trawler // Boggart Bog"] = NoFaceCosts,
        ["Brutal Cathar // Moonrage Brute"] = NoFaceCosts,
        ["Command Tower // Command Tower"] = SameNameFaces,
        ["Death Baron // Death Baron"] = SameNameFaces,
        ["Delver of Secrets // Insectile Aberration"] = NoFaceCosts,
        ["Emeria's Call // Emeria, Shattered Skyclave"] = NoFaceCosts,
        ["Etali, Primal Storm // Etali, Primal Storm"] = SameNameFaces,
        ["Fable of the Mirror-Breaker // Reflection of Kiki-Jiki"] = NoFaceCosts,
        ["Fell the Profane // Fell Mire"] = NoFaceCosts,
        ["Forest // Forest"] = SameNameFaces,
        ["Ghalta, Primal Hunger // Ghalta, Primal Hunger"] = SameNameFaces,
        ["Glasspool Mimic // Glasspool Shore"] = NoFaceCosts,
        ["Graveyard Trespasser // Graveyard Glutton"] = NoFaceCosts,
        ["Hagra Mauling // Hagra Broodpit"] = NoFaceCosts,
        ["Hallowed Fountain // Hallowed Fountain"] = SameNameFaces,
        ["Hydroelectric Specimen // Hydroelectric Laboratory"] = NoFaceCosts,
        ["Island // Island"] = SameNameFaces,
        ["Jwari Disruption // Jwari Ruins"] = NoFaceCosts,
        ["Kabira Takedown // Kabira Plateau"] = NoFaceCosts,
        ["Kazandu Mammoth // Kazandu Valley"] = NoFaceCosts,
        ["Kazuul's Fury // Kazuul's Cliffs"] = NoFaceCosts,
        ["Khalni Ambush // Khalni Territory"] = NoFaceCosts,
        ["Legion Leadership // Legion Stronghold"] = NoFaceCosts,
        ["Magmatic Hellkite // Magmatic Hellkite"] = SameNameFaces,
        ["Malakir Rebirth // Malakir Mire"] = NoFaceCosts,
        ["Mountain // Mountain"] = SameNameFaces,
        ["Ondu Inversion // Ondu Skyruins"] = NoFaceCosts,
        ["Overgrown Tomb // Overgrown Tomb"] = SameNameFaces,
        ["Pelakka Predation // Pelakka Caverns"] = NoFaceCosts,
        ["Pinnacle Monk // Mystic Peak"] = NoFaceCosts,
        ["Plains // Plains"] = SameNameFaces,
        ["Propaganda // Propaganda"] = SameNameFaces,
        ["Ral, Monsoon Mage // Ral, Leyline Prodigy"] = NoFaceCosts,
        ["Razorgrass Ambush // Razorgrass Field"] = NoFaceCosts,
        ["Reckoner Bankbuster // Reckoner Bankbuster"] = SameNameFaces,
        ["Sea Gate Restoration // Sea Gate, Reborn"] = NoFaceCosts,
        ["Sejiri Shelter // Sejiri Glacier"] = NoFaceCosts,
        ["Shatterskull Smashing // Shatterskull, the Hammer Pass"] = NoFaceCosts,
        ["Silundi Vision // Silundi Isle"] = NoFaceCosts,
        ["Sink into Stupor // Soporific Springs"] = NoFaceCosts,
        ["Skyclave Cleric // Skyclave Basilica"] = NoFaceCosts,
        ["Smuggler's Copter // Smuggler's Copter"] = SameNameFaces,
        ["Song-Mad Treachery // Song-Mad Ruins"] = NoFaceCosts,
        ["Spikefield Hazard // Spikefield Cave"] = NoFaceCosts,
        ["Steam Vents // Steam Vents"] = SameNameFaces,
        ["Sundering Eruption // Volcanic Fissure"] = NoFaceCosts,
        ["Suppression Ray // Orderly Plaza"] = NoFaceCosts,
        ["Swamp // Swamp"] = SameNameFaces,
        ["Tamiyo, Inquisitive Student // Tamiyo, Seasoned Scholar"] = NoFaceCosts,
        ["Temple Garden // Temple Garden"] = SameNameFaces,
        ["Terror // Terror"] = SameNameFaces,
        ["The Legend of Roku // Avatar Roku"] = NoFaceCosts,
        ["The Restoration of Eiganjo // Architect of Restoration"] = NoFaceCosts,
        ["Turntimber Symbiosis // Turntimber, Serpentine Wood"] = NoFaceCosts,
        ["Ugin, Eye of the Storms // Ugin, Eye of the Storms"] = SameNameFaces,
        ["Ulamog, the Ceaseless Hunger // Ulamog, the Ceaseless Hunger"] = SameNameFaces,
        ["Valakut Awakening // Valakut Stoneforge"] = NoFaceCosts,
        ["Vastwood Fortification // Vastwood Thicket"] = NoFaceCosts,
        ["Waterlogged Teachings // Inundated Archive"] = NoFaceCosts,
        ["Witch Enchanter // Witch-Blessed Meadow"] = NoFaceCosts,
        ["Yargle, Glutton of Urborg // Yargle, Glutton of Urborg"] = SameNameFaces,
        ["Zof Consumption // Zof Bloodbog"] = NoFaceCosts,
    };

    private const string NoFaceCosts =
        "the card data carries no face costs for this double-faced card (#3869); its characteristics: #4212";
    private const string SameNameFaces =
        "a row whose two faces are the same card; the card data carries no faces (#3869)";

    [Fact]
    public void EveryImplementedCard_IsBuiltWithItsPrintedManaCost()
    {
        var entities = Repo.Search(null, implementedOnly: true, limit: int.MaxValue)
            .Where(c => c.IsImplemented).OrderBy(c => c.Name, StringComparer.Ordinal).ToList();
        var shells = entities.Select(e => DeckCardShellBuilder.Build(e)).ToList();
        var facade = GameFacade.Create("Alice", "Bob", shells, Array.Empty<ICard>(),
            cardRepo: Repo, routeThroughNamedFactories: true);
        var built = new Dictionary<string, ICard>(StringComparer.Ordinal);
        foreach (var c in facade.Alice.Zones.GetZone(ZoneType.Library).GetCards())
        {
            built.TryAdd(c.Name, c);
            if (c is Card card) built.TryAdd(card.PrintedName, c);
        }

        var wrong = new List<string>();
        var unchecked_ = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var checkedCount = 0;
        foreach (var e in entities)
        {
            var names = e.Name.Split(" // ");
            // A card is built under its name, or its front face's (CR 712.8a, 715.4).
            if (!built.TryGetValue(e.Name, out var card) && !built.TryGetValue(names[0], out card))
            {
                unchecked_[e.Name] = "not built by its name or its front face's";
                continue;
            }
            var faces = e.Print is { Layout: Majik.Core.Definitions.Layout.Transform, Faces.Count: 2 } print
                && !Unchecked.ContainsKey(e.Name)
                ? print.Faces.Select(face => face.Printed.ManaCost).ToArray()
                : (e.ManaCost ?? "").Split(" // ");
            var problems = CheckFaces(card, e, names, faces);
            if (problems is null)
            {
                unchecked_[e.Name] = names.Length > 1 && names.Distinct().Count() == 1
                    ? SameNameFaces
                    : names.Length > 1 && faces.Length == 1 && faces[0].Length == 0
                        ? NoFaceCosts
                        : "its faces are not modelled as split, adventure or modal faces";
                continue;
            }
            checkedCount++;
            foreach (var pr in problems) wrong.Add($"{e.Name}	{pr}");
        }
        foreach (var w in wrong) output.WriteLine(w);
        output.WriteLine($"checked {checkedCount} of {entities.Count}; unchecked {unchecked_.Count}");
        foreach (var (n, why) in unchecked_) output.WriteLine($"UNCHECKED	{n}	{why}");

        wrong.Should().BeEmpty("a card's mana cost is the card data's (CR 202.1); a factory does not restate it");
        unchecked_.Keys.Except(Unchecked.Keys).Should().BeEmpty("every card's cost is checked, or listed with a reason");
        Unchecked.Keys.Except(unchecked_.Keys).Should().BeEmpty("a card that can be checked leaves the list (shrink-only)");
    }

    /// <summary>Compare each face's cost the game charges with the data's
    /// face; null when the faces cannot be compared.</summary>
    private static List<string>? CheckFaces(ICard card, Majik.Core.CardData.CardEntity e, string[] names, string[] faces)
    {
        var problems = new List<string>();
        void Check(string what, string? built, string printed)
        {
            // "1G" is not a cost: every symbol is in braces (CR 107.4).
            if (Canonical(built) != Canonical(printed) || Symbol.Replace(built ?? "", "").Length > 0)
                problems.Add($"{what}	built {built}	printed {printed}");
        }
        var c = card as Card;
        if (faces.Length == 1)
        {
            if (names.Length > 1 && faces[0].Length == 0)
            {
                // Every face a land (a Pathway): no face has a cost (CR 305.1).
                var types = (e.TypeLine ?? "").Split(" // ");
                if (types.Length != names.Length || !types.All(t => t.Contains("Land", StringComparison.Ordinal))) return null;
            }
            // A card with no cost (a land, Living End) is built with none (CR 202.1b).
            Check("cost", c?.SplitSpec is { } whole ? whole.FusedCost.ToBraceString() : card.ManaCost, faces[0]);
            return problems;
        }
        if (c is not null && Majik.Core.Definitions.SelectedFaces.Physical(c) is { IsRoom: true } room)
        {
            Check(names[0], room.Definition.Faces[0].Printed.ManaCost, faces[0]);
            Check(names[1], room.Definition.Faces[1].Printed.ManaCost, faces[1]);
            return problems;
        }
        if (c?.SplitSpec is { } split)
        {
            // CR 709.3a — each half is cast for its own cost.
            Check(split.Left.Name, split.Left.ManaCost, faces[0]);
            Check(split.Right.Name, split.Right.ManaCost, faces[1]);
            return problems;
        }
        if (c?.AdventureSpec is { } adventure)
        {
            // CR 715.3a — the adventure is cast for its own cost.
            Check(names[0], card.ManaCost, faces[0]);
            Check(adventure.Name, adventure.ManaCost.ToBraceString(), faces[1]);
            return problems;
        }
        if (c?.MdfcState is { } dfc)
        {
            // CR 712.8a — the front face's cost; a castable back face's own (CR 712.11).
            Check(names[0], card.ManaCost, faces[0]);
            if (dfc.CastableBackFace is { } back && !back.IsLand)
                Check(back.Name, back.ManaCost, faces[1]);
            else if (faces[1].Length > 0 && !(e.TypeLine ?? "").Split(" // ").Last().Contains("Land"))
                return null;
            return problems;
        }
        // A transforming card's back face has no mana cost (CR 712.4): the front's is charged.
        if (faces[1].Length == 0)
        {
            Check(names[0], card.ManaCost, faces[0]);
            return problems;
        }
        return null;
    }

    /// <summary>Every implemented card, built once the way a deck builds it
    /// (one <see cref="GameFacade"/>, named factories routed).</summary>
    private static readonly Lazy<(List<CardEntity> Entities, Dictionary<string, ICard> Built)> Built = new(() =>
    {
        var entities = Repo.Search(null, implementedOnly: true, limit: int.MaxValue)
            .Where(c => c.IsImplemented).OrderBy(c => c.Name, StringComparer.Ordinal).ToList();
        var shells = entities.Select(e => DeckCardShellBuilder.Build(e)).ToList();
        var facade = GameFacade.Create("Alice", "Bob", shells, Array.Empty<ICard>(),
            cardRepo: Repo, routeThroughNamedFactories: true);
        var built = new Dictionary<string, ICard>(StringComparer.Ordinal);
        foreach (var c in facade.Alice.Zones.GetZone(ZoneType.Library).GetCards())
        {
            built.TryAdd(c.Name, c);
            if (c is Card card) built.TryAdd(card.PrintedName, c);
        }
        return (entities, built);
    });

    /// <summary>#4212 — built cards whose other printed characteristics
    /// differ from the card data, each with its item. Shrink-only: a fixed
    /// card must leave, and no card may join.</summary>
    private static readonly Dictionary<string, string> KnownCharacteristicMismatches = new(StringComparer.Ordinal)
    {
    };

    /// <summary>#4212, #3840 — colours (CR 105.2, 202.2c), card types,
    /// supertypes and subtypes (CR 205), numeric power and toughness (CR 208)
    /// and starting loyalty (CR 306.5b) are the card data's for every
    /// implemented card as a deck builds it. Composite rows ("Front // Back")
    /// are skipped: the data does not carry their faces (#3869). A runtime
    /// class's own type is allowed beside the printed ones (a Vehicle built as
    /// a runtime Creature, CR 301.7), as are a Changeling's stamped creature
    /// types (CR 702.73a).</summary>
    [Fact]
    public void EveryImplementedCard_IsBuiltWithItsPrintedCharacteristics()
    {
        var (entities, built) = Built.Value;
        var wrong = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var e in entities)
        {
            var names = e.Name.Split(" // ");
            if ((!built.TryGetValue(e.Name, out var card) && !built.TryGetValue(names[0], out card)) || card is not Card c)
            {
                wrong[e.Name] = "not built by its name or its front face's";
                continue;
            }
            // A row whose faces the card data does not carry is listed in
            // Unchecked with its reason (#3869).
            if (Unchecked.ContainsKey(e.Name)) continue;
            // A composite row ("Front // Back") is checked on its front face's
            // type line; the data carries no face power, toughness or loyalty (#3869).
            var composite = PrintedCharacteristics.IsComposite(e);
            var typeLines = (e.TypeLine ?? "").Split(" // ");
            var diffs = new List<string>();
            var line = TypeLineParser.Parse(composite ? typeLines[0] : e.TypeLine ?? "");

            var extraTypes = c.PrintedCardTypes.Except(line.Types).ToList();
            var missingTypes = line.Types.Except(c.PrintedCardTypes).ToList();
            if (missingTypes.Count > 0 || extraTypes.Count > 1
                || (extraTypes.Count == 1 && extraTypes[0] != RuntimeType(card)))
                diffs.Add($"types [{string.Join(" ", c.PrintedCardTypes)}] vs [{string.Join(" ", line.Types)}]");
            if (!SameSet(c.Supertypes, line.Supertypes))
                diffs.Add($"supertypes [{string.Join(" ", c.Supertypes)}] vs [{string.Join(" ", line.Supertypes)}]");
            var changeling = c.Abilities.OfType<Majik.Core.Abilities.KeywordAbility>()
                .Any(k => string.Equals(k.Keyword, "Changeling", StringComparison.OrdinalIgnoreCase));
            if (!SameSet(c.PrintedSubtypes, line.Subtypes) && !(changeling && line.Subtypes.All(c.PrintedSubtypes.Contains)))
                diffs.Add($"subtypes [{string.Join(" ", c.PrintedSubtypes)}] vs [{string.Join(" ", line.Subtypes)}]");
            if (!composite && card is Creature cr && int.TryParse(e.Power, out var pw) && int.TryParse(e.Toughness, out var th)
                && (cr.BasePower != pw || cr.BaseToughness != th))
                diffs.Add($"P/T {cr.BasePower}/{cr.BaseToughness} vs {pw}/{th}");
            if (!composite && card is Planeswalker w && e.Loyalty is int loyalty && w.StartingLoyalty != loyalty)
                diffs.Add($"loyalty {w.StartingLoyalty} vs {loyalty}");
            var colours = CardColors.GetColors(card);
            var printedColours = e.Print is { Layout: Majik.Core.Definitions.Layout.Transform, Faces.Count: 2 } print
                ? print.Faces[0].Printed.ToCharacteristics().Colors.ToArray()
                : CardColors.ParseScryfallColors(e.Colors);
            if (!colours.SetEquals(printedColours))
                diffs.Add($"colours [{string.Join(" ", colours.OrderBy(x => x))}] vs [{string.Join(" ", printedColours.OrderBy(x => x))}]");

            if (diffs.Count > 0) wrong[e.Name] = string.Join("; ", diffs);
        }
        foreach (var (name, d) in wrong) output.WriteLine($"{name}	{d}");

        wrong.Keys.Except(KnownCharacteristicMismatches.Keys).Should().BeEmpty(
            "a card's printed characteristics are the card data's (CR 105.2, 205, 208, 306.5b)");
        KnownCharacteristicMismatches.Keys.Except(wrong.Keys).Should().BeEmpty(
            "a fixed card leaves the known list (shrink-only)");
    }

    private static CardType? RuntimeType(ICard card) => card switch
    {
        Creature => CardType.Creature,
        Land => CardType.Land,
        Planeswalker => CardType.Planeswalker,
        Instant => CardType.Instant,
        Sorcery => CardType.Sorcery,
        Artifact => CardType.Artifact,
        Enchantment => CardType.Enchantment,
        _ => null,
    };

    private static bool SameSet<T>(IReadOnlyList<T> a, IReadOnlyList<T> b) =>
        a.Distinct().Count() == b.Distinct().Count() && a.All(b.Contains);
}
