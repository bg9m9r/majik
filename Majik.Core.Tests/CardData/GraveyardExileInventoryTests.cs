using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// Guard for the class "If a(n) [object] would be put into [a / your / an
/// opponent's] graveyard [from anywhere], exile it instead." (CR 614.1a).
/// The inventory comes from the card data: every card with the wording either
/// parses to a <see cref="GraveyardExileClause"/> or is on the shrink-only
/// <see cref="Unmodelled"/> list, and every implemented card that parses
/// carries the replacement when deck-built, registered only while it is on the
/// battlefield.
/// </summary>
public sealed class GraveyardExileInventoryTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    private static readonly Regex Wording = new(
        @"^If an? .+ would be put into .*graveyard.*, exile it instead\.$",
        RegexOptions.CultureInvariant | RegexOptions.Multiline);

    /// <summary>Cards with the wording whose object this does not model yet.
    /// Shrink-only: remove a name when its clause parses.</summary>
    private static readonly HashSet<string> Unmodelled = new(StringComparer.Ordinal)
    {
        "Abandoned Sarcophagus",   // "a card that has a cycling ability ... and it wasn't cycled"
        "Valgavoth, Terror Eater", // "a card you didn't control"
    };

    private static IEnumerable<(string Name, string Oracle)> WithWording() =>
        Repo.Search(null, implementedOnly: false, limit: int.MaxValue)
            .Where(e => e.OracleText is { } o && Wording.IsMatch(o.Replace("\r", "")))
            .Select(e => (e.Name, e.OracleText!));

    public static TheoryData<string> ImplementedWithClause()
    {
        var data = new TheoryData<string>();
        foreach (var (name, oracle) in WithWording())
            if (Repo.IsImplemented(name) && GraveyardExileClause.Parse(oracle) is not null) data.Add(name);
        return data;
    }

    [Fact]
    public void EveryCardWithTheWording_Parses_OrIsListedUnmodelled()
    {
        var all = WithWording().ToList();
        all.Should().HaveCountGreaterThanOrEqualTo(7, "the pool has Rest in Peace, Leyline of the Void, Dryad Militant and more");

        var unparsed = all.Where(c => GraveyardExileClause.Parse(c.Oracle) is null).Select(c => c.Name).ToHashSet();
        unparsed.Should().BeSubsetOf(Unmodelled, "a card with the wording must parse, or be listed (shrink-only)");
        Unmodelled.Should().BeSubsetOf(unparsed, "a listed card that now parses must be removed from the list");
    }

    [Theory]
    [MemberData(nameof(ImplementedWithClause))]
    public void AnImplementedCard_CarriesTheReplacement_OnlyWhileOnTheBattlefield(string name)
    {
        var owner = new Player("Alice");
        var opponent = new Player("Bob");
        var s = GameServices.Scratch(() => new[] { owner, opponent });
        var card = DeckCardBuilder.Build(name, owner, Repo, s.Replacements, s.Effects,
            s.Triggers, s.Zones, s.EventBus, routeThroughNamedFactories: true, services: s);
        owner.Zones.Library.AddCard(card);
        card.SetZone(ZoneType.Library);

        GraveyardExileBinder.BoundClause(card).Should().NotBeNull($"{name} has the printed replacement");
        var inLibrary = ExileReplacements(s, card);
        inLibrary.Should().Be(0, "it applies only while on the battlefield (CR 614.12)");

        s.Zones.MoveCard(card, ZoneType.Library, ZoneType.Battlefield, owner);
        ExileReplacements(s, card).Should().Be(1, $"{name} on the battlefield replaces once");

        s.Zones.MoveCard(card, ZoneType.Battlefield, ZoneType.Graveyard, owner);
        ExileReplacements(s, card).Should().Be(0);
    }

    [Theory]
    [InlineData("If a card or token would be put into a graveyard from anywhere, exile it instead.", "card or token", GraveyardScope.Any)]
    [InlineData("If a card would be put into an opponent's graveyard from anywhere, exile it instead.", "card", GraveyardScope.Opponents)]
    [InlineData("If a card or token would be put into your graveyard from anywhere, exile it instead.", "card or token", GraveyardScope.Yours)]
    [InlineData("If a permanent would be put into a graveyard, exile it instead.", "permanent", GraveyardScope.Any)]
    public void Parse_ReadsTheObjectAndWhoseGraveyard(string line, string what, GraveyardScope scope)
    {
        var clause = GraveyardExileClause.Parse("Flying\n" + line);
        clause.Should().NotBeNull();
        clause!.Object.Should().Be(what);
        clause.Scope.Should().Be(scope);
    }

    private static int ExileReplacements(GameServices s, Majik.Core.Cards.ICard card) =>
        s.Replacements.Registered<ZoneMoveIntent>()
            .OfType<GraveyardExileReplacement>()
            .Count(r => ReferenceEquals(r.Source, card));
}
