using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// majik.project#124 — the family of an instant's printed line that is wholly
/// "Counter target [kind of] spell." (CR 701.6), where the kind is nothing,
/// "creature", "noncreature", "instant", "instant or sorcery" or "artifact or
/// enchantment". Every card with a definition that prints the line is cast in
/// a real game in answer to an opponent's spell of each card type: a spell of
/// a printed kind is countered (it goes to its owner's graveyard and does
/// nothing); a spell of another kind is no target; with no spell on the
/// stack it cannot be cast (CR 601.2c). The citation is
/// <c>family:counter-target-spell(noncreature)</c>.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class CounterTargetSpellLinesInAGameTests
{
    public static readonly IReadOnlyDictionary<string, string> NotYet = new Dictionary<string, string>(StringComparer.Ordinal)
    {
    };

    public static readonly LineFamily Family = new("counter-target-spell", Read, NotYet);

    private static readonly string[] Kinds = ["", "creature", "noncreature", "instant", "instant or sorcery", "artifact or enchantment"];

    /// <summary>The kind of spell ("any" when none is printed); null when the line is not the family's.</summary>
    public static string? Read(CardEntity row, string text)
    {
        if (!SpellLines.IsInstantOrSorcery(row)) return null;
        var m = Regex.Match(text, @"^Counter target (?:([a-z ]+) )?spell\.$", RegexOptions.CultureInvariant);
        if (!m.Success || !Kinds.Contains(m.Groups[1].Value)) return null;
        return m.Groups[1].Value.Length == 0 ? "any" : m.Groups[1].Value;
    }

    /// <summary>An opponent's spell of each card type, with the mana that casts it.</summary>
    private static readonly (string Card, string Mana, string[] Types)[] Spells =
    [
        ("Grizzly Bears", "1G", ["creature"]),
        ("Memnite", "", ["artifact", "creature"]),
        ("Lotus Petal", "", ["artifact"]),
        ("Seal of Fire", "R", ["enchantment"]),
        ("Shock", "R", ["instant"]),
        ("Divination", "2U", ["sorcery"]),
    ];

    private static bool Answers(string kind, string[] types) => kind switch
    {
        "any" => true,
        "creature" => types.Contains("creature"),
        "noncreature" => !types.Contains("creature"),
        "instant" => types.Contains("instant"),
        "instant or sorcery" => types.Contains("instant") || types.Contains("sorcery"),
        "artifact or enchantment" => types.Contains("artifact") || types.Contains("enchantment"),
        _ => throw new InvalidOperationException(kind),
    };

    public static TheoryData<string> Cards() => Family.Cards();

    [Theory]
    [MemberData(nameof(Cards))]
    [ExpectsRefusedAnswer(typeof(Majik.Core.Decisions.ChooseTargets))]
    public async Task EveryCounterTargetSpellLine_CountersASpellOfItsKind_AndTargetsNoOther(string name)
    {
        var row = EmbeddedCardRepository.Shared.GetByName(name)!;
        var kind = Family.LinesOf(name).Should().ContainSingle($"{name} prints the line once").Subject.Parameters;

        foreach (var (theirs, mana, types) in Spells)
        {
            using var game = new TestGame(bob: new(Deck: ["Forest", "Island", "Swamp"]));
            game.SetTurn(game.Bob, StepStateType.PreCombatMain, turn: 2);
            var card = SpellLines.InHandWithItsMana(game, row);
            var spellCard = game.Place(game.Bob, theirs, ZoneType.Hand);
            if (mana.Length > 0) game.AddMana(game.Bob, mana);
            var countered = game.Record<SpellCounteredEvent>();
            var targets = theirs == "Shock" ? new object[] { game.Alice } : [];
            (await game.CastAsync(game.Bob, spellCard, targets)).Should().BeTrue($"the opponent casts {theirs}");
            var spell = game.Services.Stack.GetAll().Should().ContainSingle().Subject;

            var cast = await game.CastAsync(game.Alice, card, spell);
            if (Answers(kind, types))
            {
                cast.Should().BeTrue($"{theirs} is a spell {name} answers ({CardImplementation.RefusalOf(card)?.Reason})");
                await game.ResolveAsync();
                countered.Should().ContainSingle().Which.CounteredSpell.Card.Should().BeSameAs(spellCard);
                spellCard.Zone.Should().Be(ZoneType.Graveyard, $"{name} counters {theirs}: it is put into its owner's graveyard (CR 701.6a)");
                spellCard.Owner.Should().Be(game.Bob);
                game.Alice.LifeTotal.Should().Be(20, "a countered spell does nothing (CR 701.6a)");
                game.Bob.Zones.Hand.GetCards().Should().BeEmpty("a countered spell does nothing");
                SpellLines.HasResolved(game, card, row);
            }
            else
            {
                SpellLines.WasRefused(game, card, cast, $"{theirs} is not a spell {name} can target (CR 115.1)");
                game.Services.Decisions.IllegalAnswers(Majik.Core.Decisions.SeatKind.Bot)
                    .Should().Be(1, $"naming {theirs} is refused (CR 732.1)");
                await game.ResolveAsync();
                countered.Should().BeEmpty();
                spellCard.Zone.Should().Be(types.Contains("instant") || types.Contains("sorcery") ? ZoneType.Graveyard : ZoneType.Battlefield,
                    $"{theirs} resolves");
                if (theirs == "Shock") game.Alice.LifeTotal.Should().Be(18);
                if (theirs == "Divination") game.Bob.Zones.Hand.GetCards().Should().HaveCount(2);
            }
        }

        // With no spell on the stack there is no target: it cannot be cast (CR 601.2c).
        using (var game = new TestGame())
        {
            var card = SpellLines.InHandWithItsMana(game, row);
            SpellLines.WasRefused(game, card, await game.CastAsync(game.Alice, card), $"{name} has no target with an empty stack (CR 601.2c)");
        }

        // A permanent is not a spell.
        using (var game = new TestGame())
        {
            var card = SpellLines.InHandWithItsMana(game, row);
            var bears = (Permanent)game.Place(game.Bob, "Grizzly Bears");
            SpellLines.WasRefused(game, card, await game.CastAsync(game.Alice, card, bears), "a creature on the battlefield is not a spell (CR 112.1)");
        }
    }
}
