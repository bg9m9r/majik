using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// #5000 — the family of a permanent card's printed line that is wholly
/// "When this [creature, artifact, enchantment, Aura] enters, draw a card."
/// (or the same with the card's name; CR 603.6a, 121.1). Every card with a
/// definition that prints the line is played in real games. Cast for its
/// printed cost, it resolves, enters, and its controller draws exactly the
/// top card of their library. Put onto the battlefield without being cast,
/// it triggers the same ("enters", not "when you cast"), and the draw waits
/// on the stack: nothing is drawn until the ability resolves (CR 603.3).
/// Another permanent entering beside it draws nothing ("this", not "a"),
/// and its opponent never draws. Entering under the control of a player who
/// does not own it, that player draws (CR 603.3a, 109.5). The citation is
/// <c>family:enters-draw(1)</c>.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class EntersDrawLinesInAGameTests
{
    /// <summary>Cards whose line does not hold yet in these games, sorted by
    /// name, each value starting with its open item. They are not claimed.</summary>
    public static readonly IReadOnlyDictionary<string, string> NotYet = new Dictionary<string, string>(StringComparer.Ordinal)
    {
    };

    public static readonly LineFamily Family = new("enters-draw", Read, NotYet);

    private static readonly Regex Shape = new(
        @"^When (this creature|this artifact|this enchantment|this Aura|this Equipment|this land|(?<name>.+)) enters, draw a card\.$",
        RegexOptions.CultureInvariant);

    /// <summary>"1" for a line that is wholly "When this permanent enters,
    /// draw a card." on a permanent card with one face, naming the permanent
    /// by its kind or by the card's own name (in full, or up to its comma);
    /// else null.</summary>
    public static string? Read(CardEntity row, string text)
    {
        if (!KeywordLines.HasOneFace(row) || KeywordLines.IsA(row, "Instant") || KeywordLines.IsA(row, "Sorcery")) return null;
        if (Shape.Match(KeywordLines.Bare(text)) is not { Success: true } m) return null;
        var named = m.Groups["name"];
        return !named.Success || named.Value == row.Name || named.Value == row.Name.Split(',')[0] ? "1" : null;
    }

    public static TheoryData<string> Cards() => Family.Cards();

    private static readonly string[] Library = ["Memnite", "Forest", "Island", "Swamp"];

    /// <summary>The cards in hand beside it: two, as a card that draws more
    /// from a nearly empty hand has its own line for that, and what an
    /// additional cost of the card's cast reveals (another line's).</summary>
    private static string[] Held(CardEntity row) =>
        (row.OracleText ?? "").Contains("reveal a Merfolk card from your hand", StringComparison.Ordinal)
            ? ["Wastes", "Coral Merfolk"]
            : ["Wastes", "Wastes"];

    [Theory]
    [MemberData(nameof(Cards))]
    public async Task EveryEntersDrawLine_DrawsItsControllerOneCardAsThePermanentEnters(string name)
    {
        var row = EmbeddedCardRepository.Shared.GetByName(name)!;
        Family.LinesOf(name).Should().ContainSingle($"{name} prints the line once");
        var isAura = row.TypeLine.Contains("Aura", StringComparison.Ordinal);

        // Cast for its printed cost: it resolves, enters, and its controller draws the top card.
        using (var game = NewGame())
        {
            var held = Held(row).Select(h => game.Place(game.Alice, h, ZoneType.Hand)).ToList();
            var card = game.Place(game.Alice, name, ZoneType.Hand);
            game.AddMana(game.Alice, KeywordLines.Mana(row.ManaCost));
            var top = game.Alice.Zones.Library.GetCards().First();
            var drawn = game.Record<CardDrawnEvent>();
            object[] targets = isAura ? [game.Place(game.Bob, EnchantedBy(row))] : [];

            (await game.CastAsync(game.Alice, card, targets)).Should().BeTrue($"{name} is cast ({CardImplementation.RefusalOf(card)?.Reason})");
            drawn.Should().BeEmpty("nothing is drawn as it is cast: the ability triggers when it enters (CR 603.6a)");
            await game.ResolveAsync();

            card.Zone.Should().Be(ZoneType.Battlefield, $"{name} resolved and entered");
            drawn.Should().ContainSingle($"{name} draws its controller a card as it enters")
                .Which.Should().Match<CardDrawnEvent>(d => ReferenceEquals(d.Card, top) && d.Player == game.Alice);
            game.Alice.Zones.Hand.GetCards().Should().BeEquivalentTo(held.Append(top));
            game.Alice.Zones.Library.GetCards().Should().HaveCount(Library.Length - 1);
            game.Bob.Zones.Hand.GetCards().Should().BeEmpty("only its controller draws");
            game.Bob.Zones.Library.GetCards().Should().HaveCount(Library.Length);

            // "This": another permanent entering under the same control draws nothing.
            game.Enter(game.Alice, "Grizzly Bears");
            await game.ResolveAsync();
            drawn.Should().ContainSingle("Grizzly Bears entering beside it is not this permanent entering");
        }

        // Put onto the battlefield without being cast: it enters all the same, and the draw uses the stack.
        if (!isAura)
        {
            using var game = NewGame();
            var held = Held(row).Select(h => game.Place(game.Alice, h, ZoneType.Hand)).ToList();
            var top = game.Alice.Zones.Library.GetCards().First();
            var drawn = game.Record<CardDrawnEvent>();

            var card = await game.EnterAsync(game.Alice, name);
            card.Zone.Should().Be(ZoneType.Battlefield);
            drawn.Should().BeEmpty("the ability has triggered and is not resolved yet (CR 603.3)");
            await game.ResolveAsync();

            drawn.Should().ContainSingle($"{name} entered without being cast: \"enters\" is any way of entering (CR 603.6a)")
                .Which.Should().Match<CardDrawnEvent>(d => ReferenceEquals(d.Card, top) && d.Player == game.Alice);
            game.Alice.Zones.Hand.GetCards().Should().BeEquivalentTo(held.Append(top));
            game.Bob.Zones.Hand.GetCards().Should().BeEmpty();
        }

        // Controlled and not owned: the ability's controller draws, not the owner (CR 603.3a, 109.5).
        if (!isAura)
        {
            using var game = NewGame();
            var top = game.Alice.Zones.Library.GetCards().First();
            var drawn = game.Record<CardDrawnEvent>();

            var card = ControlledNotOwned.Put(game, owner: game.Bob, controller: game.Alice, name);
            await game.ResolveAsync();

            card.Controller.Should().Be(game.Alice);
            drawn.Should().ContainSingle($"{name} entered under Alice's control: she draws, not Bob who owns it")
                .Which.Should().Match<CardDrawnEvent>(d => ReferenceEquals(d.Card, top) && d.Player == game.Alice);
            game.Bob.Zones.Hand.GetCards().Should().BeEmpty();
        }
    }

    private static TestGame NewGame() => new(alice: new(Deck: Library), bob: new(Deck: Library));

    /// <summary>A permanent an Aura with "Enchant [kind]" is cast at.</summary>
    private static string EnchantedBy(CardEntity aura) =>
        (aura.OracleText ?? "").Contains("Enchant land", StringComparison.Ordinal) ? "Forest" : "Hill Giant";
}
