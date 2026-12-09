using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Players;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// #4461, #4489 — every card in the pool with a planeswalker back face is
/// either not playable, or listed here with its back face's printed loyalty
/// and loyalty costs. Each listed card prints "exile it, then return it
/// transformed", so it returns as a new object that enters with that loyalty
/// (CR 400.7, 712.14a, 306.5b); it is never turned over in place, which would
/// give it no loyalty counters. The card data carries no text for double-faced
/// cards, so the printed values are written here.
/// </summary>
[Trait("Category", "Guard")]
public class TransformingPlaneswalkerGuardTests
{
    private sealed record Printed(string Factory, int Loyalty, int[] Costs);

    private static readonly Dictionary<string, Printed> Playable = new(StringComparer.Ordinal)
    {
        ["Ajani, Nacatl Pariah // Ajani, Nacatl Avenger"] = new("AjaniNacatlPariahFactory", 3, [2, 0, -4]),
        ["Ral, Monsoon Mage // Ral, Leyline Prodigy"] = new("RalMonsoonMageFactory", 2, [1, -2, -8]),
        ["Tamiyo, Inquisitive Student // Tamiyo, Seasoned Scholar"] = new("TamiyoInquisitiveStudentFactory", 2, [2, -3, -7]),
    };

    private static List<CardEntity> PlaneswalkerBackedCards() =>
        new EmbeddedCardRepository().Search(null, implementedOnly: false, limit: int.MaxValue)
            .Where(c => (c.TypeLine ?? "").Split(" // ") is [_, var back] && back.Contains("Planeswalker"))
            .ToList();

    [Fact]
    public void EveryPlaneswalkerBackedCard_IsListedHere_OrIsNotPlayable()
    {
        var cards = PlaneswalkerBackedCards();

        cards.Select(c => c.Name).Should().Contain(Playable.Keys);
        cards.Where(c => c.IsImplemented && !UnimplementedCards.TryGetLine(c.Name, out _))
            .Select(c => c.Name)
            .Should().BeEquivalentTo(Playable.Keys,
                "a new one needs its loyalty abilities, a real-game test per printed line, and an entry here");
    }

    public static IEnumerable<object[]> Names() => Playable.Keys.Select(n => new object[] { n });

    [Theory]
    [MemberData(nameof(Names))]
    public void TheBackFace_HasItsPrintedLoyaltyAndAbilities_AndTheFrontHasNone(string name)
    {
        var printed = Playable[name];
        var card = (Card)NamedCardFactory.Create(name, new Player("Alice", 20));

        card.Abilities.OfType<LoyaltyAbility>().Should().BeEmpty("the front face is up");
        card.MdfcState!.BackFaceCharacteristics!.Loyalty.Should().Be(printed.Loyalty);

        card.MdfcState.Transform();

        card.Abilities.OfType<LoyaltyAbility>().Select(a => a.LoyaltyChange)
            .Should().BeEquivalentTo(printed.Costs);
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void TheCard_ReturnsTransformed_AndIsNeverTurnedOverInPlace(string name)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        var source = File.ReadAllText(Path.Combine(
            dir!.FullName, "Majik.Core", "CardData", "Factories", Playable[name].Factory + ".cs"));

        source.Should().Contain("ReturnTransformed.ExileThenReturnAsync(");
        source.Should().NotContain(".Transform()");
    }
}
