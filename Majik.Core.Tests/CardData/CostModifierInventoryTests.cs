using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// Issue 3779 — CR 601.2f: every effect that changes what a spell costs (a
/// tax, a reduction, a minimum) must be applied by the single cost calculation,
/// <see cref="CostReduction.TotalCost"/>, which every way of casting uses. That
/// calculation reads the cost abilities on cards (<see cref="CostReductionAbility"/>
/// on the spell, <see cref="SpellCostIncreaseAbility"/>,
/// <see cref="SpellCostReductionAbility"/> and <see cref="SpellCostMinimumAbility"/>
/// on permanents). A card that changes spell costs some other way is not seen
/// by every cast path.
///
/// The inventory is generated from the embedded card data: every card whose
/// text changes what a spell costs, whether it is implemented, and whether
/// the card built for a deck carries one of those abilities. It is checked in
/// as <c>CostModifierInventory.tsv</c>; regenerate it with
/// <c>MAJIK_UPDATE_COST_INVENTORY=1</c>. The guard fails when an implemented
/// card with such text is not registered and is not on
/// <see cref="KnownUnregistered"/>, a shrink-only list.
/// </summary>
public sealed class CostModifierInventoryTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    /// <summary>
    /// Implemented cards whose spell-cost text is not applied by the single
    /// calculation. Shrink-only: a card leaves this list when it is registered,
    /// and the guard fails while a registered card is still on it.
    /// </summary>
    private static readonly string[] KnownUnregistered =
    [
    ];

    /// <summary>
    /// Implemented cards that give their cost ability only after a choice
    /// made in the game, so the card built for a deck cannot show it. Each is
    /// covered by its own test.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> RegisteredOnChoice = new Dictionary<string, string>
    {
        // CR 117.7: "Spells you cast of the chosen type cost {1} less to cast."
        ["Cloud Key"] = "a SpellCostReductionAbility for the type chosen as it enters",
    };

    // A tax or a reduction of a spell's cost: "... cost(s) {1} more to cast",
    // "This spell costs {X} less to cast". Ability costs ("to activate") are
    // not spell costs and are left out.
    private static readonly Regex Change = new(
        @"\bcosts? (?:up to )?((?:\{[^}]+\})+) (more|less) to cast\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // A minimum: Trinisphere's "each spell that would cost less than three
    // mana to cast costs three mana to cast".
    private static readonly Regex Minimum = new(
        @"\bwould cost less than \w+ mana to cast\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal sealed record Row(string Name, string Kinds, bool Implemented, string Registered);

    [Fact]
    public void Inventory_IsCurrent_AndEveryImplementedCostChangingCardIsRegistered()
    {
        var rows = Inventory();
        rows.Should().Contain(r => r.Name == "Trinisphere" && r.Kinds == "minimum");
        rows.Should().Contain(r => r.Name == "Thalia, Guardian of Thraben" && r.Kinds == "increase");

        var text = Render(rows);
        var path = Path.Combine(Here(), "CostModifierInventory.tsv");
        if (Environment.GetEnvironmentVariable("MAJIK_UPDATE_COST_INVENTORY") == "1")
            File.WriteAllText(path, text);
        var expected = File.Exists(path) ? File.ReadAllText(path).ReplaceLineEndings("\n") : "";
        text.Should().Be(expected, "the inventory is generated from the card data; regenerate it with MAJIK_UPDATE_COST_INVENTORY=1");

        var unregistered = rows.Where(r => r.Implemented && !r.Registered.StartsWith("yes", StringComparison.Ordinal))
            .Select(r => r.Name).Except(RegisteredOnChoice.Keys).ToList();
        unregistered.Except(KnownUnregistered).Should().BeEmpty(
            "an implemented card that changes what a spell costs must give one of the cost abilities the single calculation reads (CR 601.2f, issue 3779)");
        KnownUnregistered.Except(unregistered).Should().BeEmpty(
            "KnownUnregistered is shrink-only: remove a card once it is registered");
    }

    /// <summary>
    /// The other direction: every implemented card whose deck-built card
    /// carries a cost ability the single calculation reads is in the
    /// inventory, so a cost change whose printed wording the inventory does
    /// not match is noticed (its wording is then added to the inventory's
    /// patterns, or the card is listed here with the reason).
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> RegisteredWithOtherWording = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        // #3989: the inventory reads one face's text; these are double-faced.
        ["Ghalta, Primal Hunger // Ghalta, Primal Hunger"] = "double-faced: the wording is on a face (#3989)",
        ["Hagra Mauling // Hagra Broodpit"] = "double-faced: the wording is on a face (#3989)",
        ["Ral, Monsoon Mage // Ral, Leyline Prodigy"] = "double-faced: the wording is on a face (#3989)",
        // #3989: keyword-only affinity ("Affinity for artifacts") has no "costs less" wording.
        ["Sojourner's Companion"] = "affinity keyword (#3989)",
        ["Vault Skirge"] = "affinity keyword (#3989)",
    };

    [Fact]
    public void EveryImplementedCardWithACostAbility_IsInTheInventory()
    {
        var inInventory = Inventory().Select(r => r.Name).ToHashSet(StringComparer.Ordinal);
        var missing = new List<string>();
        var built = 0;
        foreach (var entity in Repo.Search(null, false, 100000).Where(e => Repo.IsImplemented(e.Name)))
        {
            if (inInventory.Contains(entity.Name)) continue;
            built++;
            if (Registered(entity.Name) == "yes") missing.Add(entity.Name);
        }
        built.Should().BeGreaterThan(1000, "every implemented card is built");
        missing.Except(RegisteredWithOtherWording.Keys).Should().BeEmpty(
            "a card that gives a cost ability is in the cost-modifier inventory (CR 601.2f, issue 3779)");
        RegisteredWithOtherWording.Keys.Except(missing).Should().BeEmpty("the list is exact");
    }

    internal static IReadOnlyList<Row> Inventory()
    {
        var rows = new List<Row>();
        foreach (var entity in Repo.Search(null, false, 100000).OrderBy(c => c.Name, StringComparer.Ordinal))
        {
            if (entity.OracleText is not { } oracle) continue;
            var kinds = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var line in oracle.Replace("\r", "").Split('\n'))
            {
                foreach (Match m in Change.Matches(line))
                    kinds.Add(m.Groups[2].Value.Equals("more", StringComparison.OrdinalIgnoreCase) ? "increase" : "reduction");
                if (Minimum.IsMatch(line)) kinds.Add("minimum");
            }
            if (kinds.Count == 0) continue;
            var implemented = Repo.IsImplemented(entity.Name);
            rows.Add(new Row(entity.Name, string.Join(",", kinds), implemented, implemented ? Registered(entity.Name) : "-"));
        }
        return rows;
    }

    /// <summary>"yes" when the deck-built card carries a cost ability the single
    /// calculation reads; "no" when it carries none; "build failed" otherwise.</summary>
    private static string Registered(string name)
    {
        try
        {
            var owner = new Player("Alice");
            var opponent = new Player("Bob");
            var services = GameServices.Scratch(() => new[] { owner, opponent });
            var card = DeckCardBuilder.Build(name, owner, Repo, services.Replacements, services.Effects,
                services.Triggers, services.Zones, services.EventBus,
                routeThroughNamedFactories: true, services: services);
            if (card.Abilities.Any(a => a is CostReductionAbility or SpellCostIncreaseAbility
                    or SpellCostReductionAbility or SpellCostMinimumAbility))
                return "yes";
            // A reduction paid for with an additional cost (a March's exiled
            // cards): the factory builds an IReducesTotalCost, which the single
            // calculation reads from the cast's additional costs.
            return FactoriesBuildingReducingCost.Value.Contains(name) ? "yes (additional cost)" : "no";
        }
        catch (Exception)
        {
            return "build failed";
        }
    }

    private static readonly Lazy<HashSet<string>> FactoriesBuildingReducingCost = new(() =>
        typeof(CardNameAttribute).Assembly.GetTypes()
            .Where(t => t.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
                .Any(m => typeof(IReducesTotalCost).IsAssignableFrom(m.ReturnType)))
            .SelectMany(t => t.GetCustomAttributes(typeof(CardNameAttribute), false).Cast<CardNameAttribute>())
            .Select(a => a.Name)
            .ToHashSet(StringComparer.Ordinal));

    private static string Render(IReadOnlyList<Row> rows)
    {
        var sb = new StringBuilder();
        sb.Append("# Cards whose text changes what a spell costs (CR 601.2f, issue 3779).\n");
        sb.Append("# Generated by CostModifierInventoryTests; regenerate with MAJIK_UPDATE_COST_INVENTORY=1.\n");
        sb.Append("# registered: the deck-built card carries a cost ability the single calculation reads,\n");
        sb.Append("# or its factory builds an additional cost that reduces the total (IReducesTotalCost).\n");
        sb.Append("name\tkinds\timplemented\tregistered\n");
        foreach (var r in rows)
            sb.Append(r.Name).Append('\t').Append(r.Kinds).Append('\t').Append(r.Implemented ? "yes" : "no").Append('\t').Append(r.Registered).Append('\n');
        return sb.ToString();
    }

    private static string Here([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;
}
