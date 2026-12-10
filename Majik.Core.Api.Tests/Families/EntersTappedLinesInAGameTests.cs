using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using Records = Majik.Core.Api.Tests.DeckValidation.DeckValidation;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// majik.project#124 — the family of printed lines that are wholly "This
/// [permanent] enters tapped." (CR 614.1c: a replacement effect of the
/// permanent's own). Every card with a definition that prints the line is
/// played in a real game: played as a land or cast, and put onto the
/// battlefield by an effect, it is tapped as it arrives and has paid no {T}
/// that turn. What "enters tapped" means beyond the card (it untaps in its
/// controller's untap step, another player's permanent is not touched) is
/// <see cref="EntersTappedFamilyInAGameTests"/>; together they are the
/// <c>family:enters-tapped(this)</c> proof of the card's done record.
/// <para>The reader takes whole lines only. A condition ("… unless you
/// control two or fewer other lands.", "If you control two or more other
/// lands, …") is not this family's, and is proved by its own test.</para>
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class EntersTappedLinesInAGameTests
{
    /// <summary>The family's name in a done record's citation.</summary>
    public const string Family = "enters-tapped";

    /// <summary>What a done record's line says.</summary>
    public const string Citation = CardRecords.FamilyProofPrefix + Family + "(this)";

    /// <summary>Cards whose line does not hold yet, sorted by name, each value
    /// starting with its open item. They are not claimed.</summary>
    public static readonly IReadOnlyDictionary<string, string> NotYet = new Dictionary<string, string>(StringComparer.Ordinal)
    {
    };

    private static readonly Regex Shape = new(
        @"^This (?:land|artifact|creature|enchantment|permanent) enters tapped\.$", RegexOptions.CultureInvariant);

    /// <summary>Whether the line is wholly "This [permanent] enters tapped."</summary>
    public static bool Reads(string? text) => !string.IsNullOrEmpty(text) && Shape.IsMatch(text);

    private static readonly Lazy<IReadOnlyList<(string Card, int Line)>> Found = new(() => FamilyCards.Rows()
        // A card another rule refuses cannot be played: no game proves it.
        .Where(row => CardImplementation.IsImplementedInFull(row.Name, out _))
        .SelectMany(row => Records.Lines(row).Where(l => l.Line > 0 && Reads(l.Text)).Select(l => (row.Name, l.Line)))
        .OrderBy(l => l.Name, StringComparer.Ordinal).ThenBy(l => l.Line)
        .ToList());

    /// <summary>Every line of a card with a definition that the family reads.</summary>
    public static IReadOnlyList<(string Card, int Line)> All => Found.Value;

    /// <summary>The lines this proof claims, as a done record cites them.</summary>
    public static IEnumerable<((string Card, int Line), string Citation)> Claims() =>
        All.Where(l => !NotYet.ContainsKey(l.Card)).Select(l => ((l.Card, l.Line), Citation));

    /// <summary>The cards the line proof below plays: every card the family
    /// reads a line of, but the ones listed as not holding yet.</summary>
    public static IReadOnlyList<string> PlayedCards =>
        All.Select(l => l.Card).Distinct().Where(c => !NotYet.ContainsKey(c)).ToList();

    public static TheoryData<string> Cards()
    {
        var data = new TheoryData<string>();
        foreach (var card in PlayedCards) data.Add(card);
        return data;
    }

    private static string Mana(string? cost) => (cost ?? "").Replace("{", "", StringComparison.Ordinal).Replace("}", "", StringComparison.Ordinal);

    [Theory]
    [MemberData(nameof(Cards))]
    public async Task EveryEntersTappedLine_PutsItOntoTheBattlefieldTapped(string name)
    {
        var row = EmbeddedCardRepository.Shared.GetByName(name)!;
        var land = row.TypeLine.Contains("Land", StringComparison.Ordinal);

        // Played as a land (CR 305.1) or cast (CR 601.2) from the hand.
        using (var game = new TestGame())
        {
            var card = (Permanent)game.Place(game.Alice, name, ZoneType.Hand);
            OtherLines.Answer(game, row);
            var arrivedTapped = ArrivalOf(game, card);
            if (land)
            {
                (await game.ActAsync(game.Alice, new PriorityAction.PlayLand(card))).Should().BeTrue($"{name} is played");
            }
            else
            {
                game.AddMana(game.Alice, Mana(row.ManaCost));
                (await game.CastAsync(game.Alice, card)).Should().BeTrue(
                    $"{name} is cast ({CardImplementation.RefusalOf(card)?.Reason})");
                await game.ResolveAsync();
            }

            card.Zone.Should().Be(ZoneType.Battlefield);
            arrivedTapped().Should().BeTrue($"{name} is tapped as it enters, not tapped afterwards (CR 614.1c)");
            card.IsTapped.Should().BeTrue($"{name} enters tapped");
            // Tapped, it pays {T} for nothing this turn (CR 107.5). The game drops
            // such an activation without a word: the pool says so.
            foreach (var ability in card.Abilities.OfType<IManaAbility>().Where(a => a is not ManaAbility { HasAdditionalCost: true }).ToList())
                await game.ActAsync(game.Alice, new PriorityAction.ActivateManaAbility(card, ability));
            game.Alice.ManaPool.IsEmpty.Should().BeTrue();
        }

        // Put onto the battlefield by an effect: the line is the permanent's
        // own replacement effect, whatever moves it (CR 614.1c, 614.12).
        using (var game = new TestGame())
        {
            var card = (Permanent)game.Game.CreateCard(game.Alice, name);
            game.Place(game.Alice, card, ZoneType.Hand);
            var arrivedTapped = ArrivalOf(game, card);
            using (game.Game.EnterScope())
                game.Services.Zones.MoveCard(card, ZoneType.Hand, ZoneType.Battlefield, game.Alice);
            arrivedTapped().Should().BeTrue($"{name} put onto the battlefield by an effect is tapped as it enters");
            card.IsTapped.Should().BeTrue();
        }
    }

    /// <summary>Whether the card was tapped when its move to the battlefield was announced.</summary>
    private static Func<bool?> ArrivalOf(TestGame game, Permanent card)
    {
        bool? tapped = null;
        game.Services.EventBus.Subscribe<CardMovedEvent>(e =>
        {
            if (ReferenceEquals(e.Card, card) && e.ToZone == ZoneType.Battlefield && tapped is null) tapped = card.IsTapped;
        });
        return () => tapped;
    }
}
