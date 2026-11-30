using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Costs;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// Guard for the class "Sacrifice a / another / two … [kind]" as a cost
/// (CR 601.2h, 602.2b, 605.3a, 701.21a; #3873): the player chooses which
/// permanent of the kind they control to sacrifice, whoever owns it (#3926).
/// <list type="bullet">
/// <item>Every cost type that sacrifices a permanent of a kind implements
/// <see cref="ISacrificeChoiceCost"/>, so the one shared prompt asks.</item>
/// <item>No sacrifice cost reads a single player's battlefield collection (a
/// stolen permanent sits in its owner's); they read
/// <c>SacrificeChoice.Controlled</c>.</item>
/// <item>The inventory from the card data: every implemented card whose
/// activated or mana ability costs "Sacrifice a/an/another/N …" carries such a
/// cost when deck-built, or is on the shrink-only <see cref="NotConverted"/>
/// list with its reason.</item>
/// </list>
/// </summary>
public sealed class SacrificeChoiceCostGuardTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    /// <summary>Cost types named "Sacrifice…" that do not ask, with the reason.
    /// Shrink-only.</summary>
    private static readonly Dictionary<string, string> NotAChoice = new(StringComparer.Ordinal)
    {
        ["SacrificeSelfCost"] = "sacrifices only its source: nothing to choose",
        ["SacrificeCreatureCost"] = "the caller names the creature (a sacrifice the player already chose)",
        ["SacrificeNNonlandPermanentsCost"] = "sacrifices N chosen permanents; asks nothing yet (#4015)",
        ["SacrificeTwoArtifactsCost"] = "sacrifices two chosen artifacts; asks nothing yet (#4015)",
        ["SacrificeTwoFoodsCost"] = "sacrifices two chosen Foods; asks nothing yet (#4015)",
        ["SacrificeCreatureOrDiscardCardAdditionalCost"] = "a sacrifice-or-discard choice; the 'or' is not asked yet (#4015)",
        ["SacrificeAnArtifactOrDiscardCardAdditionalCost"] = "a sacrifice-or-discard choice; the 'or' is not asked yet (#4015)",
        ["SacrificeCreatureOrPayManaAdditionalCost"] = "a sacrifice-or-pay choice; the 'or' is not asked yet (#4015)",
        ["SacrificeNontokenBlueCreatureAlternativeCost"] = "an alternative cost; asks nothing yet (#4015)",
        ["SacrificeNontokenGreenCreatureAlternativeCost"] = "an alternative cost; asks nothing yet (#4015)",
        ["SacrificeNontokenRedCreatureAlternativeCost"] = "an alternative cost; asks nothing yet (#4015)",
        ["SacrificeTwoLandsAlternativeCost"] = "an alternative cost; asks nothing yet (#4015)",
    };

    private static IEnumerable<Type> SacrificeCostTypes() =>
        typeof(ICost).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false }
                && t.Name.Contains("Sacrifice", StringComparison.Ordinal)
                && (typeof(ICost).IsAssignableFrom(t)
                    || typeof(IAdditionalCost).IsAssignableFrom(t)
                    || typeof(IAlternativeCost).IsAssignableFrom(t)));

    [Fact]
    public void EverySacrificeCostType_AsksThroughTheSharedChoice_OrIsListed()
    {
        var types = SacrificeCostTypes().ToList();
        types.Should().HaveCountGreaterThan(20, "the engine has many sacrifice costs");

        var notAsking = types.Where(t => !typeof(ISacrificeChoiceCost).IsAssignableFrom(t))
            .Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        notAsking.Should().BeSubsetOf(NotAChoice.Keys,
            "a cost that sacrifices a permanent the player chooses implements ISacrificeChoiceCost (or is listed with its reason)");
        NotAChoice.Keys.Should().BeSubsetOf(notAsking, "a listed cost that now asks must be removed from the list");
    }

    [Fact]
    public void NoSacrificeCost_ReadsOnePlayersBattlefieldCollection()
    {
        var dir = Path.Combine(RepoRoot(), "Majik.Core", "Costs");
        var offenders = Directory.GetFiles(dir, "*Sacrific*.cs")
            .Where(f => !f.EndsWith("SacrificeCostHelper.cs", StringComparison.Ordinal))
            .Where(f => Regex.IsMatch(StripComments(File.ReadAllText(f)), @"\.Zones\.Battlefield\.GetCards\(\)"))
            .Select(Path.GetFileName)
            .ToList();
        offenders.Should().BeEmpty(
            "a sacrifice cost offers every permanent the player controls, whoever owns it: read SacrificeChoice.Controlled (CR 701.21a)");
    }

    /// <summary>"Sacrifice a/an/another/two/N/X …" before the colon of an
    /// activated or mana ability (not "Sacrifice ~" / "this").</summary>
    private static readonly Regex CostWording = new(
        @"^(?:[^:\n""]*,\s*)?[Ss]acrifice (?:a|an|another|two|three|four|five|X|\d+) [^:\n""]*:",
        RegexOptions.CultureInvariant | RegexOptions.Multiline);

    /// <summary>Implemented cards with the wording whose built abilities carry
    /// no <see cref="ISacrificeChoiceCost"/>, with the reason. Shrink-only.</summary>
    private static readonly Dictionary<string, string> NotConverted = new(StringComparer.Ordinal)
    {
        ["Asmoranomardicadaistinaculdacar"] = "#4015: sacrifices two Foods; multi-permanent costs do not ask yet",
        ["Metalwork Colossus"] = "#4015: sacrifices two artifacts; multi-permanent costs do not ask yet",
        ["Sai, Master Thopterist"] = "#4015: sacrifices two artifacts; multi-permanent costs do not ask yet",
        ["Ifnir Deadlands"] = "#4021: the printed Desert-sacrifice ability is not built",
        ["Shefet Dunes"] = "#4021: the printed Desert-sacrifice ability is not built",
        ["Scavenger Grounds"] = "#4021: the printed Desert-sacrifice ability is not built",
        ["Lonis, Cryptozoologist"] = "#4021: the printed Clue-sacrifice ability is not built",
        // World Breaker left with #4156: its graveyard ability is not run
        // (#4021), so it is not playable and not implemented.
    };

    private static readonly Regex Reminder = new(@"\([^)]*\)", RegexOptions.CultureInvariant);

    public static IEnumerable<string> ImplementedWithCostWording() =>
        Repo.Search(null, implementedOnly: true, limit: int.MaxValue)
            .Where(e => e.OracleText is { } o && CostWording.IsMatch(Reminder.Replace(o.Replace("\r", ""), "")))
            .Select(e => e.Name)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(n => n, StringComparer.Ordinal);

    [Fact]
    public void EveryImplementedCardWithASacrificeCost_AsksWhichPermanent_OrIsListed()
    {
        var names = ImplementedWithCostWording().ToList();
        names.Should().HaveCountGreaterThan(30, "Phyrexian Tower, Viscera Seer, Yawgmoth, Goblin Bombardment and more");

        var silent = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var name in names)
        {
            if (!CarriesASacrificeChoice(name)) silent.Add(name);
        }
        silent.Should().BeSubsetOf(NotConverted.Keys,
            "a card whose cost sacrifices a permanent of a kind asks which one (ISacrificeChoiceCost), or is listed with its reason");
        NotConverted.Keys.Should().BeSubsetOf(silent, "a listed card that now asks must be removed from the list");
    }

    [Theory]
    [InlineData("Phyrexian Tower")]
    [InlineData("Viscera Seer")]
    [InlineData("Yawgmoth, Thran Physician")]
    [InlineData("Gilded Goose")]
    [InlineData("Skirk Prospector")]
    [InlineData("Knight of the Reliquary")]
    [InlineData("Goblin Trashmaster")]
    [InlineData("Goblin Engineer")]
    [InlineData("Elvish Reclaimer")]
    public void TheInventory_FindsTheKnownCards(string name)
    {
        ImplementedWithCostWording().Should().Contain(name);
        CarriesASacrificeChoice(name).Should().BeTrue($"{name}'s cost asks which permanent");
    }

    private static bool CarriesASacrificeChoice(string name)
    {
        var owner = new Player("Alice");
        var opponent = new Player("Bob");
        var s = GameServices.Scratch(() => new[] { owner, opponent });
        Majik.Core.Cards.ICard card;
        try
        {
            card = DeckCardBuilder.Build(name, owner, Repo, s.Replacements, s.Effects,
                s.Triggers, s.Zones, s.EventBus, routeThroughNamedFactories: true, services: s);
        }
        catch (Exception)
        {
            return false;
        }
        owner.Zones.Library.AddCard(card);
        card.SetZone(ZoneType.Library);
        if (AsksOnSomeAbility(card)) return true;
        // Some abilities are registered while the card is on the battlefield.
        s.Zones.MoveCard(card, ZoneType.Library, ZoneType.Battlefield, owner);
        return AsksOnSomeAbility(card);
    }

    private static bool AsksOnSomeAbility(Majik.Core.Cards.ICard card) =>
        card.Abilities.Any(a => a switch
        {
            ManaAbility { SacrificeChoiceCost: not null } => true,
            IActivatedAbility aa => aa.Costs.Any(c => c is ISacrificeChoiceCost),
            _ => false,
        });

    private static string StripComments(string code) =>
        Regex.Replace(code, @"//[^\n]*|/\*.*?\*/", "", RegexOptions.Singleline);

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found above the test output.");
    }
}
