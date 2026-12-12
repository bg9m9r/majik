using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Zones;
using Majik.Core.Tokens;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Tokens;

/// <summary>
/// #3703, CR 707.2 — a token that is a copy is built as the card it copies, so it is that card's kind of
/// object: a copy of a creature that is a copy of Mutavault is a Mutavault, a land and no creature (being a
/// creature until end of turn is no copiable value). No maker of a token copy may assume it is a creature.
/// </summary>
[Trait("Category", "Guard")]
public sealed class CopyTokenCardClassTests
{
    [Fact]
    public async Task PopulateCopiesACreatureEvenWhenItsNameIsAPredefinedArtifact()
    {
        using var game = new TestGame();
        TokenFactory.CreateOnBattlefield(new("Treasure", 3, 4, [CardSubtype.Bear]), game.Alice, game.Services.Zones);
        var copy = (await Majik.Core.Keywords.PopulateAction.PopulateAsync(game.Alice)).Single();
        copy.IsEffectivelyCreature().Should().BeTrue();
        copy.GetEffectivePower().Should().Be(3);
        CurrentTypes.HasSubtype(copy, CardSubtype.Bear).Should().BeTrue();
    }

    [Fact]
    public void ATokenCopyOfACreatureThatIsACopyOfALand_IsThatLand_AndEveryMakerTakesIt()
    {
        using var game = new TestGame();
        var mutavault = (Permanent)game.Place(game.Alice, "Mutavault");
        var bears = (Creature)game.Place(game.Alice, "Grizzly Bears");
        CopyEffects.RegisterCopy(game.Services.Effects, bears, mutavault);

        var token = TokenFactory.CreateCopies(bears, game.Alice, 1, game.Services.Zones).Single();
        token.Name.Should().Be("Mutavault");
        token.HasType(CardType.Land).Should().BeTrue("CR 707.2: a copy of Mutavault is a land");
        token.HasType(CardType.Creature).Should().BeFalse("CR 707.2: an animation is no copiable value");
        token.Abilities.OfType<ActivatedAbility>().Should().NotBeEmpty("Mutavault's own abilities, built with it");

        // Makers that take a Creature-class source make a non-Creature-class token without failing.
        var oneOne = CoilingRebirthFactory.CreateOnePowerOneToughnessCopy(bears, game.Alice, game.Services.Zones);
        oneOne.Should().NotBeNull();
        oneOne!.HasType(CardType.Land).Should().BeTrue();
        DoppelgangFactory.Resolve(game.Alice, [bears], game.Services.Zones).Should().NotBeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ATokenCopyKeepsItsExceptionsOnlyWhenItsEntryCommits(bool preventEntry)
    {
        using var game = new TestGame();
        var bears = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        if (preventEntry)
            game.Services.Replacements.Register<ZoneMoveIntent>(new LambdaReplacement<ZoneMoveIntent>(
                (i, _) => i.Card is Permanent { IsToken: true }, (_, _) => null));
        var before = game.Services.Effects.EffectCount;

        IReadOnlyList<Permanent> created;
        using (game.Services.Zones.Simultaneously())
            created = TokenFactory.CreateCopies(bears, game.Alice, 1, game.Services.Zones,
                except: new CopyExceptions(PowerToughness: (7, 7)));

        if (preventEntry)
        {
            created.Should().BeEmpty();
            game.Services.Effects.EffectCount.Should().Be(before);
        }
        else
        {
            var token = created.Should().ContainSingle().Subject;
            token.Zone.Should().Be(ZoneType.Battlefield);
            ((Creature)token).Power.Should().Be(7);
        }
    }

    [Fact]
    public void AFactoryWhoseCopyIsPreventedReturnsNoToken()
    {
        using var game = new TestGame();
        var source = (Creature)game.Place(game.Alice, "Grizzly Bears");
        game.Services.Replacements.Register<ZoneMoveIntent>(new LambdaReplacement<ZoneMoveIntent>(
            (move, _) => move.Card is Permanent { IsToken: true }, (_, _) => null));
        var moves = game.Record<CardMovedEvent>();

        CoilingRebirthFactory.CreateOnePowerOneToughnessCopy(source, game.Alice, game.Services.Zones)
            .Should().BeNull();
        moves.Should().BeEmpty();
    }

    /// <summary>A token copy can be of any card type, so no caller casts it to <see cref="Creature"/>.</summary>
    [Fact]
    public void NoMakerOfATokenCopy_CastsItToCreature()
    {
        var cast = new Regex(@"\(Creature\??\)\s*TokenFactory\.CreateCopies|CreateCopies\([^;]*\)(\[0\])?\s*(\.\s*(Cast|OfType)<Creature>|\s+as\s+Creature)");
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        var root = Path.Combine(dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found"), "Majik.Core");
        var sep = Path.DirectorySeparatorChar;
        var offenders = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{sep}obj{sep}") && !f.Contains($"{sep}bin{sep}"))
            .Where(f => cast.IsMatch(File.ReadAllText(f)))
            .Select(Path.GetFileName)
            .ToList();
        offenders.Should().BeEmpty("a token copy is the copied card's kind of object (CR 707.2), not always a Creature");
    }
}
