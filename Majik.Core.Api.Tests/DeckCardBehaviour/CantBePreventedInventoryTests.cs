using FluentAssertions;
using Majik.Core.CardData;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3991 — CR 615.12 inventory: every implemented card whose Oracle text says
/// damage "can't be prevented" either registers the suppression (and has a
/// real-game test in <see cref="CantBePreventedInAGameTests"/>) or is on the
/// shrink-only list of cards that do not yet, each with its issue.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class CantBePreventedInventoryTests
{
    private static readonly ICardRepository Repo = new EmbeddedCardRepository();

    /// <summary>Cards that register the suppression.</summary>
    private static readonly HashSet<string> Wired = new(StringComparer.Ordinal)
    {
        "Skullcrack",        // this turn (CantBePreventedInAGameTests)
        "Wild Slash",        // this turn, with ferocious (CantBePreventedInAGameTests)
        "Sunspine Lynx",     // static, while on the battlefield (CantBePreventedInAGameTests)
        "Bonecrusher Giant", // Stomp: this turn
    };

    /// <summary>Shrink-only: cards that say it and do not register it yet.</summary>
    private static readonly Dictionary<string, string> NotYet = new(StringComparer.Ordinal)
    {
        ["Questing Beast"] = "#4088: combat damage by creatures you control; the factory has no live CardBuildContext path",
    };

    [Fact]
    public void EveryImplementedCard_ThatSaysDamageCantBePrevented_IsWiredOrListed()
    {
        var saying = Repo.Search(null, implementedOnly: true, limit: int.MaxValue)
            .Where(c => c.IsImplemented && (c.OracleText ?? "").Contains("can't be prevented", StringComparison.OrdinalIgnoreCase))
            .Select(c => c.Name)
            .ToHashSet(StringComparer.Ordinal);

        saying.Except(Wired).Except(NotYet.Keys).Should().BeEmpty(
            "a card that says damage can't be prevented registers the suppression (CR 615.12) or is listed with its issue");
        NotYet.Keys.Except(saying).Should().BeEmpty("the list is shrink-only: remove a card once it is wired");
        NotYet.Keys.Intersect(Wired).Should().BeEmpty();
    }
}
