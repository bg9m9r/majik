using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Targeting;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Tests.CardData.SpellTemplates;

/// <summary>
/// #3752 — the class "counter target [type] spell with mana value ..."
/// (CR 202.3, 601.2c). A counterspell's mana-value rider stays on its target
/// request, so the candidate pool and the resolution recheck read it.
/// </summary>
[Trait("Category", "Guard")]
public class CounterManaValueRiderTests(ITestOutputHelper output)
{
    private static readonly EmbeddedCardRepository Repo = new();

    /// <summary>The wording of the class, matched over the card data's oracle text.</summary>
    internal static readonly Regex ClassWording = new(
        @"counter target (?:[\w-]+ )?spell with mana value",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    [Theory]
    [InlineData("Spell Snare", "target spell with mana value 2")]
    [InlineData("Disdainful Stroke", "target spell with mana value 4 or greater")]
    [InlineData("Counterspell", "target spell")]
    public void BoundTargetDescription_KeepsTheManaValueRider(string name, string description)
    {
        var def = Bind(name);

        def.Should().NotBeNull();
        def!.TargetRequests.Should().ContainSingle().Which.Description.Should().Be(description);
    }

    /// <summary>
    /// Cards of the class whose spell binding does not carry the rider on its
    /// target request, and why. Shrink-only: a card that starts carrying it
    /// must leave the list.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> NotByTheRider = new Dictionary<string, string>
    {
        // N is not a printed number: each factory checks its own count.
        ["Drown in the Loch"] = "factory: N is the cards in the target's controller's graveyard (CastPromptDeadEndTests)",
        ["Spellstutter Sprite"] = "factory: N is the Faeries you control (CounterFactoriesInAGameTests)",
        ["Kozilek, the Great Distortion"] = "an activated ability: N is the discarded card's mana value",
        // X is chosen as the spell is cast (CR 601.2b).
        ["Spell Blast"] = "mana value X is not read (#3818)",
        ["Spell Burst"] = "mana value X is not read (#3818)",
    };

    /// <summary>Every card in the card data with the class wording, the
    /// rider each binds with, or why it does not.</summary>
    [Fact]
    public void EveryCardOfTheClass_CarriesTheRider_OrIsListed()
    {
        var cards = Repo.Search(null, implementedOnly: false, limit: int.MaxValue)
            .Where(c => c.OracleText is { } t && ClassWording.IsMatch(t))
            .Select(c => c.Name)
            .ToList();
        cards.Should().HaveCountGreaterThanOrEqualTo(11, "the pool holds at least the 11 cards known when the guard was written");

        var problems = new List<string>();
        foreach (var name in cards)
        {
            var rider = Bind(name)?.TargetRequests
                .Select(r => r.Description)
                .FirstOrDefault(d => TargetCandidateService.SpellRider(d) != null);
            output.WriteLine($"{name}: {rider ?? NotByTheRider.GetValueOrDefault(name) ?? "NO RIDER"}");
            var listed = NotByTheRider.ContainsKey(name);
            if (rider == null && !listed) problems.Add($"{name} binds with no mana value rider on its target");
            if (rider != null && listed) problems.Add($"{name} now carries the rider: remove it from the list");
        }
        NotByTheRider.Keys.Except(cards).Should().BeEmpty("a listed card must still have the class wording");
        problems.Should().BeEmpty();
    }

    private static SpellDefinition? Bind(string name) =>
        OracleSpellBinder.Registry.TryBind(new SpellBindContext(Repo.GetByName(name)!, new Player("A", 20), x => x, null, null));
}
