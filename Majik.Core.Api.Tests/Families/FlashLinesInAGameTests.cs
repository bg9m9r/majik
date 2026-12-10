using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Spells;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// #5000 — the family of the printed line that is wholly "Flash" on a
/// permanent card (CR 702.8a: "You may cast this card any time you could
/// cast an instant."). Flash is a permission to cast, so every card with a
/// definition that prints the line is cast in real games at the two times a
/// card of its types could not be (CR 307.1 by way of 302.1, 303.1, 304.1):
/// in an opponent's upkeep, and on its controller's turn with a spell on the
/// stack. Each time the game offers the cast, and a creature card without
/// flash in the same hand, with the mana for it in the same pool, is not
/// offered (it is, in its controller's main phase with the stack empty);
/// the cast is then made, its cost is paid and the spell is on the stack.
/// Flash changes when, not what it costs: one mana short, it is refused
/// there too. What the permanent does as it enters is its other lines'
/// proof. The mechanism is proved once (<c>KeywordEnforcement.Timing</c>,
/// Orcish Bowmasters); the citation is <c>family:flash(this)</c>.
/// <para>The card without flash is read from the offer
/// (<see cref="PriorityLegalActions"/>), the actions a client shows and the
/// bot chooses among; the engine's cast path does not check timing a second
/// time (#3595), and this family does not claim it does.</para>
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class FlashLinesInAGameTests
{
    /// <summary>Cards whose line does not hold yet in these games, sorted by
    /// name, each value starting with its open item. They are not claimed.</summary>
    public static readonly IReadOnlyDictionary<string, string> NotYet = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Frantic Strength"] = "#4895 its text as an Aura is not proved in a real game, so the card is refused in any zone",
    };

    public static readonly LineFamily Family = new("flash", Read, NotYet);

    /// <summary>"this" for a line that is wholly "Flash" on a permanent card
    /// with one face; else null.</summary>
    public static string? Read(CardEntity row, string text) =>
        KeywordLines.HasOneFace(row) && !KeywordLines.IsA(row, "Instant") && !KeywordLines.IsA(row, "Sorcery")
        && !KeywordLines.IsA(row, "Land") && KeywordLines.Bare(text) == "Flash"
            ? "this"
            : null;

    public static TheoryData<string> Cards() => Family.Cards();

    /// <summary>The creature card without flash that is refused at the same moments.</summary>
    private const string Without = "Grizzly Bears";

    [Theory]
    [MemberData(nameof(Cards))]
    public async Task EveryFlashLine_LetsItsCardBeCastWhenAnInstantCouldBe(string name)
    {
        var row = EmbeddedCardRepository.Shared.GetByName(name)!;
        Family.LinesOf(name).Should().ContainSingle($"{name} prints the line once");
        var mana = KeywordLines.Mana(row.ManaCost);

        // The control: a creature card without flash is offered when a sorcery could be cast (CR 302.1, 307.1).
        using (var game = new TestGame())
        {
            var bears = game.Place(game.Alice, Without, ZoneType.Hand);
            game.AddMana(game.Alice, "1G");
            KeywordLines.Offer(game, game.Alice).CastableCardIds.Should().Contain(bears.InstanceId,
                $"{Without} is offered in its controller's main phase with the stack empty");
        }

        foreach (var withASpellOnTheStack in new[] { false, true })
        {
            var when = withASpellOnTheStack ? "on its controller's turn with a spell on the stack" : "in an opponent's upkeep";

            // The card with flash is cast; nothing but its cost is paid.
            using (var game = new TestGame())
            {
                await Arrange(game, withASpellOnTheStack);
                var card = game.Place(game.Alice, name, ZoneType.Hand);
                game.AddMana(game.Alice, mana);
                var cast = game.Record<SpellCastEvent>();
                var before = game.Services.Stack.GetAll().Count;
                (await game.CastAsync(game.Alice, card, Targets(game, row))).Should().BeTrue(
                    $"{name} has flash: it is cast {when} (CR 702.8a; {CardImplementation.RefusalOf(card)?.Reason})");
                card.Zone.Should().Be(ZoneType.Stack);
                game.Services.Stack.GetAll().Should().HaveCount(before + 1);
                game.Services.Stack.GetAll().OfType<ISpell>().Should().Contain(s => ReferenceEquals(s.Card, card) && s.Controller == game.Alice);
                cast.Should().ContainSingle(c => ReferenceEquals(c.Spell.Card, card));
                game.Alice.ManaPool.IsEmpty.Should().BeTrue($"{row.ManaCost} is paid");
            }

            // The game offers it then, and not a creature card without flash
            // in the same hand with the mana for it (CR 302.1, 307.1).
            using (var game = new TestGame())
            {
                await Arrange(game, withASpellOnTheStack);
                var card = game.Place(game.Alice, name, ZoneType.Hand);
                var bears = game.Place(game.Alice, Without, ZoneType.Hand);
                Targets(game, row);
                KeywordLines.Give(game, game.Alice, mana);
                game.AddMana(game.Alice, "1G");
                var offered = KeywordLines.Offer(game, game.Alice).CastableCardIds;
                offered.Should().Contain(card.InstanceId, $"{name} has flash: the game offers its cast {when} (CR 702.8a)");
                offered.Should().NotContain(bears.InstanceId, $"{Without} has no flash: its cast is not offered {when}");
            }

            // One mana short, flash or not, the cast is refused (CR 601.2f-h).
            if (KeywordLines.OneShort(mana) is { } less)
            {
                using var game = new TestGame();
                await Arrange(game, withASpellOnTheStack);
                var card = game.Place(game.Alice, name, ZoneType.Hand);
                KeywordLines.Give(game, game.Alice, less);
                SpellLines.WasRefused(game, card, await game.CastAsync(game.Alice, card, Targets(game, row)), $"{name} is one mana short {when}");
            }
        }
    }

    /// <summary>Brings the game to a moment when only a spell with instant
    /// timing is cast: Bob's upkeep, or Alice's main phase with her own
    /// Lightning Bolt on the stack.</summary>
    private static async Task Arrange(TestGame game, bool withASpellOnTheStack)
    {
        if (!withASpellOnTheStack)
        {
            game.SetTurn(game.Bob, StepStateType.Upkeep, turn: 2);
            return;
        }
        var bolt = game.Place(game.Alice, "Lightning Bolt", ZoneType.Hand);
        game.AddMana(game.Alice, "R");
        (await game.CastAsync(game.Alice, bolt, game.Bob)).Should().BeTrue("Lightning Bolt is cast first");
        game.Alice.ManaPool.IsEmpty.Should().BeTrue();
    }

    /// <summary>What the cast itself asks for: the creature an Aura with
    /// "Enchant creature" is cast at (CR 303.4a). The targets of what a
    /// permanent does as it enters are chosen later, when that triggers.</summary>
    private static object[] Targets(TestGame game, CardEntity row) =>
        KeywordLines.IsA(row, "Enchantment") && row.TypeLine.Contains("Aura", StringComparison.Ordinal)
            ? [game.Place(game.Alice, "Hill Giant")]
            : [];
}
