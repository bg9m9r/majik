using System.Runtime.CompilerServices;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Players;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Abilities;

/// <summary>
/// #4300 / CR 603.2c — every "whenever one or more [objects] [leave / enter /
/// are put into a zone / are discarded]" triggered ability is built on
/// <see cref="BatchedTriggerCondition"/>, so one event that moves several
/// objects triggers it once, not once per object.
/// </summary>
[Trait("Category", "Guard")]
public class OneOrMoreTriggerInventoryTests
{
    /// <summary>The per-card "one or more" zone-change / discard triggers in the pool.</summary>
    public static readonly string[] Inventory =
    [
        "Dredger's Insight",           // one or more artifact and/or creature cards leave your graveyard
        "Insidious Roots",             // one or more creature cards leave your graveyard
        "Ketramose, the New Dawn",     // one or more cards are put into exile from graveyards and/or the battlefield
        "Hostile Investigator",        // one or more players discard one or more cards
        "Enduring Innocence",          // one or more other creatures you control with power 2 or less enter
        "Elvish Warmaster",            // one or more other Elves you control enter
        "Caretaker's Talent",          // one or more tokens you control enter
        "Tameshi, Reality Architect",  // one or more noncreature permanents are returned to hand
        "Inti, Seneschal of the Sun",  // you discard one or more cards
    ];

    /// <summary>Factories whose "one or more" text is not a per-object zone-change trigger, with the reason.</summary>
    private static readonly Dictionary<string, string> NotZoneBatches = new(StringComparer.Ordinal)
    {
        ["DredgersInsightFactory"] = "built from JSON: CardLeavesYourGraveyardTriggerDef is batched in CardDefRuntime (checked by the inventory test)",
        ["AnimationModuleFactory"] = "counters: CounterAddedEvent is already one event per put",
        ["BaskingBroodscaleFactory"] = "counters: CounterAddedEvent is already one event per put",
        ["EmperorOfBonesFactory"] = "counters: CounterAddedEvent is already one event per put",
        ["MaraudingMakoFactory"] = "discard: 'that many' counters, one per discarded card sums to the same total",
        ["CryptcallerChariotFactory"] = "discard: 'that many' tokens, one per discarded card sums to the same total",
        ["ConspiracyTheoristFactory"] = "discard: picks one discarded card; the batch choice is a separate item",
        ["AnimPakalThousandthMoonFactory"] = "attack: one declare-attackers event",
        ["HiredClawFactory"] = "attack: one declare-attackers event",
        ["SoaringThoughtThiefFactory"] = "attack: one declare-attackers event",
        ["SnakeskinVeilFactory"] = "counters",
        ["SolemnityFactory"] = "counters",
        ["TheOzolithFactory"] = "counters",
        ["AdaptFactory"] = "counters",
    };

    [Fact]
    public void EveryInventoriedOneOrMoreTrigger_IsBatched()
    {
        var player = new TestGame().Alice;
        foreach (var name in Inventory)
        {
            var card = NamedCardFactory.Create(name, player);
            card.Abilities.OfType<ITriggeredAbility>()
                .Should().Contain(a => a.Condition is IBatchedTriggerCondition,
                    $"{name}'s \"one or more\" trigger fires once per event (CR 603.2c)");
        }
    }

    [Fact]
    public void EveryFactoryPrintingWheneverOneOrMore_IsInventoriedOrExcusedWithAReason()
    {
        var factories = Path.Combine(
            Path.GetDirectoryName(Here())!, "..", "..", "Majik.Core", "CardData", "Factories");
        var unaccounted = new List<string>();
        foreach (var file in Directory.EnumerateFiles(factories, "*Factory.cs"))
        {
            var text = File.ReadAllText(file);
            if (!System.Text.RegularExpressions.Regex.IsMatch(text, @"(?i)(whenever|when) (you \w+ )?(\w+ )?one or more"))
                continue;
            var stem = Path.GetFileNameWithoutExtension(file);
            var batched = text.Contains("BatchedTriggerCondition");
            if (batched || NotZoneBatches.ContainsKey(stem)) continue;
            unaccounted.Add(stem);
        }

        unaccounted.Should().BeEmpty(
            "a factory printing a \"one or more\" trigger must use BatchedTriggerCondition or be excused in NotZoneBatches");
    }

    private static string Here([CallerFilePath] string path = "") => path;
}
