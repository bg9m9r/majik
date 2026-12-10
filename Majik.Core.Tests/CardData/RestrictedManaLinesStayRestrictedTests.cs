using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Players;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// #4259 — a mana line printed with "Spend this mana only …" never makes
/// unrestricted mana (CR 106.4, 106.6). A restricted line the binder could not
/// bind on its own is left in the text for the whole-text pass; that pass must
/// not turn it into an ability without the restriction. Class guard over every
/// card in the pool with a restricted line, whatever builds it: the card bound
/// from its full text has no more unrestricted mana abilities than the card
/// bound from its text with the restricted lines removed.
/// </summary>
[Trait("Category", "Guard")]
public sealed class RestrictedManaLinesStayRestrictedTests(ITestOutputHelper output)
{
    private static readonly EmbeddedCardRepository Repo = new();
    private static readonly Regex Restricted = new(@"Spend this mana only", RegexOptions.IgnoreCase);

    public static TheoryData<string> Sources()
    {
        var data = new TheoryData<string>();
        foreach (var e in Repo.Search(null, implementedOnly: false, limit: int.MaxValue)
                     .Where(e => e.OracleText is { } t && Restricted.IsMatch(t))
                     .OrderBy(e => e.Name, StringComparer.Ordinal))
            data.Add(e.Name);
        return data;
    }

    [Fact]
    public void TheClassIsNotEmpty() => Sources().Count.Should().BeGreaterThan(20);

    [Theory]
    [MemberData(nameof(Sources))]
    public void NoAbilityBoundFromARestrictedLine_IsLeftUnrestricted(string name)
    {
        var entity = Repo.GetByName(name)!;
        var stripped = Copy(entity);
        stripped.OracleText = string.Join('\n', entity.OracleText!.Split('\n').Where(l => !Restricted.IsMatch(l)));

        var full = Unrestricted(entity);
        var without = Unrestricted(stripped);
        output.WriteLine($"{name}: unrestricted {full.Count} (without its restricted lines {without.Count}): {string.Join(", ", full)}");

        full.Count.Should().BeLessThanOrEqualTo(without.Count,
            $"every mana ability {name} gets from a restricted line carries the restriction (CR 106.6)");
    }

    private static List<string> Unrestricted(CardEntity entity)
    {
        var owner = new Player("Alice", 20);
        var card = DeckCardShellBuilder.Build(entity);
        OracleManaBinder.Bind(card, entity, owner);
        return card.Abilities.OfType<ManaAbility>()
            .Where(a => a.SpendRestriction is null)
            .Select(a => a.ManaGenerated.ToString())
            .ToList();
    }

    private static CardEntity Copy(CardEntity e)
    {
        var copy = new CardEntity();
        foreach (var p in typeof(CardEntity).GetProperties().Where(p => p.CanRead && p.CanWrite))
            p.SetValue(copy, p.GetValue(e));
        return copy;
    }
}
