using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardText;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Definitions;
using Majik.Core.Effects;
using Majik.Core.Tokens;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Definitions;

/// <summary>
/// #5538. Modal double-faced and meld cards built from their definitions, played in a game. The front's
/// activation is the one the grammar reads from the printed line, put on the card's printed definition.
/// </summary>
public sealed class ModalAndMeldGameTests
{
    private const string Celebrant = "Flamescroll Celebrant // Revel in Silence";
    private const string Battlements = "Hanweir Battlements";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FlamescrollCelebrantsActivation_PumpsItUntilCleanup(bool onACopy)
    {
        using var game = new TestGame();
        var original = Put(game, WithActivation(Celebrant, "{1}{R}: This creature gets +2/+0 until end of turn."));
        var source = (Creature)(onACopy ? CopyOf(game, original) : original);
        Permanent[] lands = [(Permanent)game.Place(game.Alice, "Mountain"), (Permanent)game.Place(game.Alice, "Mountain")];
        game.SetTurn(game.Alice);
        var before = (source.GetEffectivePower(), source.GetEffectiveToughness());

        (await game.ActivateAsync(game.Alice, source.Abilities.OfType<ActivatedAbility>().Single())).Should().BeTrue();
        lands.Should().OnlyContain(land => land.IsTapped, "{1}{R} is paid");
        await game.ResolveAsync();

        (source.GetEffectivePower(), source.GetEffectiveToughness()).Should().Be((before.Item1 + 2, before.Item2));
        if (onACopy) ((Creature)original).GetEffectivePower().Should().Be(before.Item1);

        await EndTheTurn(game);
        (source.GetEffectivePower(), source.GetEffectiveToughness()).Should().Be(before);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HanweirBattlementsActivation_GivesItsTargetHasteUntilCleanup(bool onACopy)
    {
        using var game = new TestGame();
        var original = Put(game, WithActivation(Battlements, "{R}, {T}: Target creature gains haste until end of turn."));
        var source = onACopy ? CopyOf(game, original) : original;
        var mountain = (Permanent)game.Place(game.Alice, "Mountain");
        var target = (Creature)game.Place(game.Alice, "Grizzly Bears");
        var bystander = (Creature)game.Place(game.Alice, "Grizzly Bears");
        game.SetTurn(game.Alice);
        var haste = source.Abilities.OfType<ActivatedAbility>().Single(a => a.TargetRequests.Count == 1);

        (await game.ActivateAsync(game.Alice, haste, target)).Should().BeTrue();
        source.IsTapped.Should().BeTrue("{T} is part of the cost");
        mountain.IsTapped.Should().BeTrue("{R} is paid");
        if (onACopy) original.IsTapped.Should().BeFalse();
        await game.ResolveAsync();

        target.HasEffectiveKeyword("Haste").Should().BeTrue();
        bystander.HasEffectiveKeyword("Haste").Should().BeFalse();
        await EndTheTurn(game);
        target.HasEffectiveKeyword("Haste").Should().BeFalse();
    }

    [Theory]
    [InlineData(Celebrant)]
    [InlineData("Birgi, God of Storytelling // Harnfel, Horn of Bounty")]
    [InlineData("Barkchannel Pathway // Tidechannel Pathway")]
    [InlineData("Kazandu Mammoth // Kazandu Valley")]
    public void AModalCard_HasItsFrontsCharacteristicsAndBothFaces_AsItsCopyDoes(string name)
    {
        using var game = new TestGame();
        var print = Row(name).Print;
        var card = (Permanent)DefinitionBuild.Build(print, game.Alice);

        card.Name.Should().Be(print.Faces[0].Printed.Name);
        card.CardTypes.Should().BeEquivalentTo(print.Faces[0].Printed.Types);
        card.PrintedDefinition!.Faces.Select(f => f.Printed.Name).Should().Equal(print.Faces.Select(f => f.Printed.Name));
        card.MdfcState!.CanCastEitherFace.Should().BeFalse("the builder adds no way to the other face (#5485)");

        game.Place(game.Alice, card);
        var copy = CopyOf(game, card);

        copy.GetEffectiveName().Should().Be(print.Faces[0].Printed.Name);
        copy.MdfcState!.IsBackFace.Should().BeFalse();
        copy.PrintedDefinition!.Faces.Select(f => f.Printed.Name).Should().Equal(print.Faces.Select(f => f.Printed.Name));
    }

    [Theory]
    [InlineData("Birgi, God of Storytelling // Harnfel, Horn of Bounty")]
    [InlineData("Barkchannel Pathway // Tidechannel Pathway")]
    public void AModalPermanentWithItsBackUp_IsCopiedBackUp_AndLeavesAsItsFront(string name)
    {
        using var game = new TestGame();
        var print = Row(name).Print;
        var card = (Permanent)DefinitionBuild.Build(print, game.Alice);
        card.MdfcState!.TurnBackFaceUpToEnter();
        game.Place(game.Alice, card);

        var copy = CopyOf(game, card);

        card.GetEffectiveName().Should().Be(print.Faces[1].Printed.Name);
        copy.GetEffectiveName().Should().Be(print.Faces[1].Printed.Name);
        copy.MdfcState!.IsBackFace.Should().BeTrue();
        copy.PrintedDefinition!.Faces.Select(f => f.Printed.Name).Should().Equal(print.Faces.Select(f => f.Printed.Name));

        game.Services.Zones.MoveCard(card, ZoneType.Battlefield, ZoneType.Graveyard);
        card.Name.Should().Be(print.Faces[0].Printed.Name);
        card.CardTypes.Should().BeEquivalentTo(print.Faces[0].Printed.Types);
    }

    [Theory]
    [InlineData(Battlements)]
    [InlineData("Hanweir Garrison")]
    [InlineData("Hanweir, the Writhing Township")]
    [InlineData("Titania, Gaea Incarnate")]
    public void AMeldCard_IsOnePrintedFaceTiedToItsPair_AsItsCopyIs(string name)
    {
        using var game = new TestGame();
        var print = Row(name).Print;
        var card = (Permanent)DefinitionBuild.Build(print, game.Alice);

        card.Name.Should().Be(name);
        card.MdfcState.Should().BeNull("a meld card has no second face to turn to");
        card.PrintedDefinition!.Faces.Should().ContainSingle();
        card.PrintedDefinition.Meld.Should().Be(print.Meld).And.NotBeNull();
        // Titania's printed */* has no ability to define it here: give the pair of them toughness.
        game.Services.Effects.Register(PtEffects.EmblemAnthem(game.Alice, null, power: 0, toughness: 1));
        game.Place(game.Alice, card);

        var copy = CopyOf(game, card);

        copy.GetEffectiveName().Should().Be(name);
        copy.MdfcState.Should().BeNull();
        copy.Definition!.Faces.Should().ContainSingle().Which.Printed.Name.Should().Be(name);
        copy.Definition.Meld.Should().Be(print.Meld);
        CardColors.GetColors(copy).Should().BeEquivalentTo(CardColors.GetColors(card));
    }

    [Theory]
    [InlineData(Celebrant)]
    [InlineData("Silundi Vision // Silundi Isle")]
    [InlineData("Barkchannel Pathway // Tidechannel Pathway")]
    public void AModalCardOffTheBattlefield_HasOnlyItsFrontsCharacteristics(string name)
    {
        // CR 712.8a. Nothing of the back shows in any of these zones, and nothing offers it (#5485).
        using var game = new TestGame();
        var print = Row(name).Print;
        var (front, back) = (print.Faces[0].Printed, print.Faces[1].Printed);
        var card = (Card)DefinitionBuild.Build(print, game.Alice);
        var zone = ZoneType.Hand;
        game.Place(game.Alice, card, zone);

        foreach (var next in new[] { ZoneType.Library, ZoneType.Graveyard, ZoneType.Exile, ZoneType.Hand })
        {
            card.Name.Should().Be(front.Name);
            card.CardTypes.Should().BeEquivalentTo(front.Types);
            card.Subtypes.Should().BeEquivalentTo(front.Subtypes);
            card.ManaCostValue.TotalValue.Should().Be(ManaCost.Parse(front.ManaCost).TotalValue);
            CardColors.GetColors(card).Should().BeEquivalentTo(front.ToCharacteristics().Colors);
            card.HasType(CardType.Land).Should().Be(front.Types.Contains(CardType.Land));
            card.Name.Should().NotContain(back.Name);
            game.Services.Zones.MoveCard(card, zone, next);
            zone = next;
        }
        card.MdfcState!.CanCastEitherFace.Should().BeFalse();
    }

    [Fact]
    public void AMeldPair_IsReadFromTheLongestNameItsTextGives()
    {
        CardEntity Card(string name, string text) => new() { Name = name, Layout = "meld", OracleText = text };
        var rows = new[]
        {
            Card("Ash, the Elder", ""), Card("Ash", ""), Card("Ember", ""), Card("Ember, Reborn", ""),
            Card("Cinder", "If you both own and control Cinder and a creature named Ash, the Elder, exile them, then meld them into Ember, Reborn."),
        };

        MeldPairs.Link(rows);

        rows[4].Meld.Should().Be(new MeldPair("Cinder", "Ash, the Elder", "Ember, Reborn"));
        rows[1].Meld.Should().BeNull();
        rows[2].Meld.Should().BeNull();
    }

    // The cleanup step's turn-based action ends "until end of turn" (CR 514.2).
    private static Task EndTheTurn(TestGame game)
    {
        game.Place(game.Alice, "Forest", ZoneType.Library);
        return game.RunTurnAsync(game.Alice);
    }

    private static CardEntity Row(string name) => EmbeddedCardRepository.Shared.GetByName(name)!;

    private static CardDefinition WithActivation(string name, string line)
    {
        var row = Row(name);
        var print = row.Print;
        var tree = Grammar.Engine.ReadLine<ActivatedAbilityDef>(line, row, out _);
        tree.Should().NotBeNull("the grammar reads the line");
        var front = print.Faces[0];
        var faces = print.Faces.ToArray();
        faces[0] = new FaceDef(front.Printed,
            new(front.Abilities.Append(new PrintedTransformCreatureFaces.PrintedActivation(tree!, line))), front.Spell);
        return new CardDefinition(print.Name, print.Layout, new(faces), print.DefinitionKey) { Meld = print.Meld };
    }

    private static Permanent Put(TestGame game, CardDefinition definition)
    {
        var card = game.Place(game.Alice, (Permanent)DefinitionBuild.Build(definition, game.Alice));
        card.ClearSummoningSickness();
        return card;
    }

    private static Permanent CopyOf(TestGame game, Permanent source)
    {
        var copy = TokenFactory.CreateCopies(source, game.Alice, 1, game.Services.Zones).Single();
        copy.ClearSummoningSickness();
        return copy;
    }
}
