using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// #4191 review — the class: an Aura's OWN triggered ability ("Whenever
/// enchanted creature deals damage to an opponent, you may draw a card") is
/// controlled by the Aura's controller, so "you" and "an opponent" mean the
/// Aura's controller (CR 109.5, 603.3a), not the enchanted permanent's. Only
/// an ability the Aura GRANTS (quoted text, "Enchanted creature has
/// \"Whenever this creature ...\"") belongs to the enchanted permanent's
/// controller. Curiosity read both from the enchanted creature's controller.
/// <para>Inventory: every implemented Aura in the pool whose own text (quoted
/// granted abilities and reminder text removed) has a "When/Whenever
/// enchanted ..." trigger, with the player its words point at, reviewed
/// against the factory. A new such Aura fails until it is reviewed here.</para>
/// </summary>
[Trait("Category", "Guard")]
public sealed class AuraOwnTriggerControllerGuardTests
{
    /// <summary>Who the trigger's words name, as the factory reads it.</summary>
    private static readonly Dictionary<string, string> Reviewed = new(StringComparer.Ordinal)
    {
        // "you" / "an opponent": Curiosity's controller (CuriosityTests
        // .OnAnOpponentsCreature_YouAndAnOpponentAreCuriositysController, and
        // the real-game AuraSpellsInAGameTests Curiosity tests).
        ["Curiosity"] = "the Aura's controller",
        // "draw a card": the Aura's controller (StickyFingers_DiesTrigger_DrawsForTheAurasController).
        ["Sticky Fingers"] = "the Aura's controller",
        // "return that card to its owner's hand": the artifact's owner.
        ["Tezzeret's Touch"] = "the enchanted artifact's owner",
        // "its controller adds": the land's controller, as printed (#4240).
        ["Fertile Ground"] = "the enchanted land's controller",
        ["Market Festival"] = "the enchanted land's controller",
        ["Overgrowth"] = "the enchanted land's controller",
        ["Utopia Sprawl"] = "the enchanted land's controller",
    };

    private static readonly Regex OwnEnchantedTrigger = new(@"\bWhen(ever)? enchanted\b", RegexOptions.Compiled);

    [Fact]
    public void EveryAuraWithItsOwnEnchantedTrigger_IsReviewed()
    {
        var repo = new EmbeddedCardRepository();
        var found = ImplementedCardNames.All
            .Select(n => repo.GetByName(n))
            .Where(e => e != null && e.TypeLine?.Contains("Aura", StringComparison.Ordinal) == true)
            .Where(e => OwnEnchantedTrigger.IsMatch(OwnText(e!.OracleText ?? "")))
            .Select(e => e!.Name)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        found.Should().BeEquivalentTo(Reviewed.Keys,
            "an Aura's own trigger says \"you\" for the Aura's controller (CR 109.5); review each new one against its factory");
    }

    /// <summary>Sticky Fingers on an opponent's creature: when that creature
    /// dies, the Aura's controller draws (CR 109.5).</summary>
    [Fact]
    public void StickyFingers_DiesTrigger_DrawsForTheAurasController()
    {
        var game = new Majik.TestSupport.TestGame();
        var bobsBear = (Permanent)game.Place(game.Bob, "Grizzly Bears");
        var aura = (Permanent)game.Place(game.Alice, "Sticky Fingers");
        aura.AttachTo(bobsBear);
        game.Place(game.Alice, "Forest", ZoneType.Library);
        game.Place(game.Bob, "Forest", ZoneType.Library);

        var dies = aura.Abilities.OfType<TriggeredAbility>()
            .Single(t => t.Effects.OfType<Effect>().Any(e => e.Description.Contains("died", StringComparison.Ordinal)));
        foreach (var effect in dies.Effects) effect.Execute();

        game.Alice.Zones.Hand.GetCards().Should().HaveCount(1);
        game.Bob.Zones.Hand.GetCards().Should().BeEmpty();
    }

    /// <summary>The Aura's own words: quoted granted abilities and
    /// parenthesised reminder text removed.</summary>
    private static string OwnText(string oracle) =>
        Regex.Replace(Regex.Replace(oracle, "\"[^\"]*\"", ""), @"\([^)]*\)", "");
}
