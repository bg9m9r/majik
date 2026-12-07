using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Simulation;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4417 — guards for the class: every transforming card says what it is with
/// its back face up, and every characteristic then comes from that face
/// (CR 712.8e).
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class TransformedPermanentGuardTests
{
    /// <summary>Kept on the back face ("Card|keyword or ability type"): the
    /// Trespasser prints ward on both faces; the Cathar's second trigger is its
    /// "until this leaves" return, a duration rather than a printed ability
    /// (CR 610.3).</summary>
    private static readonly string[] OnBothFaces = ["Graveyard Trespasser|Ward", "Brutal Cathar|TriggeredAbility"];

    [Fact]
    public void EveryTransformingCard_BackFaceUp_HasOnlyTheBackFacesCharacteristics()
    {
        var names = new EmbeddedCardRepository().Search(null, implementedOnly: true, limit: int.MaxValue)
            .Select(e => e.Name).Where(n => n.Contains(" // "))
            // Refused until their back faces are built (#3685, #4461), still in the class.
            .Concat(["Ajani, Nacatl Pariah", "Tamiyo, Inquisitive Student", "Ral, Monsoon Mage"])
            .ToArray();
        var t = LiveTable.Create(new Seat(Library: names, Wastes: 10), new Seat());
        var built = t.Alice.Zones.Library.GetCards().Concat(t.Alice.Zones.Hand.GetCards()).ToList();
        // Daybound cards transform in place through DayboundNightbound (CR 702.145).
        built.OfType<Card>().Where(Majik.Core.Keywords.DayboundNightbound.HasDaybound)
            .Where(c => c.MdfcState?.BackFaceCharacteristics is null).Select(c => c.Name)
            .Should().BeEmpty("a daybound card supplies its back face's characteristics (#4417)");
        var transforming = built
            .OfType<Permanent>()
            .Where(c => c.MdfcState?.BackFaceCharacteristics is not null)
            .ToList();

        transforming.Select(c => c.Name).Should().Contain(
        [
            "Delver of Secrets", "Brutal Cathar", "Graveyard Trespasser", "Ajani, Nacatl Pariah",
            "Tamiyo, Inquisitive Student", "Ral, Monsoon Mage", "Wedding Announcement",
        ]);

        // Only the cards under test stay, so the game can be copied for a
        // simulation (the data's reversible "Island // Island" rows cannot).
        foreach (var zone in new[] { t.Alice.Zones.Library, t.Alice.Zones.Hand })
            foreach (var other in zone.GetCards().Except(transforming).ToList())
                zone.RemoveCard(other);

        foreach (var card in transforming)
        {
            var back = card.MdfcState!.BackFaceCharacteristics!;
            var front = (card.Name, Types: card.CardTypes.ToList(), Mv: card.ManaCostValue.TotalValue,
                Colors: CardColors.GetColors(card).ToList(), Abilities: card.Abilities.ToList());
            (card.Zone == ZoneType.Hand ? t.Alice.Zones.Hand : t.Alice.Zones.Library).RemoveCard(card);
            t.PlaceBuilt(t.Alice, card);

            card.MdfcState.Transform();

            card.Name.Should().Be(back.Name);
            CardNames.Of(card).Should().Equal([back.Name], front.Name);
            card.GetEffectiveName().Should().Be(back.Name, front.Name);
            card.CardTypes.Should().BeEquivalentTo(back.Types, front.Name);
            card.Subtypes.Should().BeEquivalentTo(back.Subtypes, front.Name);
            card.Supertypes.Should().BeEquivalentTo(back.Supertypes, front.Name);
            CardColors.GetColors(card).Should().BeEquivalentTo(back.Colors, front.Name);
            card.GetEffectiveManaValue().Should().Be(front.Mv, $"{front.Name}: CR 712.8e");
            card.ManaCostValue.TotalValue.Should().Be(front.Mv, front.Name);
            card.DisplayManaCost.Should().BeEmpty(front.Name);
            if (card is Creature creature && back.IsCreature)
                (creature.BasePower, creature.BaseToughness).Should().Be((back.Power, back.Toughness), front.Name);

            card.Abilities.Where(a => front.Abilities.Contains(a))
                .Select(a => a is KeywordAbility k ? $"{front.Name}|{k.Keyword}" : $"{front.Name}|{a.GetType().Name}")
                .Except(OnBothFaces)
                .Should().BeEmpty($"{front.Name}: a front-face ability is not on {back.Name} (AddFrontFaceAbility)");
            back.Keywords.Except(card.Abilities.OfType<KeywordAbility>().Select(k => k.Keyword))
                .Should().BeEmpty($"{back.Name} has its keywords");

            // CR 701.28, 712.8d — transforming again turns the front face up.
            var backAbilities = card.Abilities.Select(a => a.GetType().Name).ToList();
            card.MdfcState.Transform();
            card.Name.Should().Be(front.Name);
            card.Abilities.Should().BeEquivalentTo(front.Abilities, front.Name);
            card.MdfcState.Transform();

            // A simulated copy keeps each of its own abilities on its face.
            var copy = (Permanent)GameStateCloner.Clone([t.Alice, t.Bob]).CardMap[card.InstanceId];
            copy.Name.Should().Be(back.Name);
            copy.Abilities.Select(a => a.GetType().Name).Should().BeEquivalentTo(backAbilities, front.Name);
            copy.MdfcState!.Transform();
            copy.Name.Should().Be(front.Name);
            copy.Abilities.Select(a => a.GetType().Name)
                .Should().BeEquivalentTo(front.Abilities.Select(a => a.GetType().Name), front.Name);

            // CR 712.8a — and its front face again once it leaves.
            t.Facade.Zones.MoveCardTo(card, ZoneType.Graveyard, t.Alice);

            card.MdfcState.IsBackFace.Should().BeFalse(front.Name);
            card.Name.Should().Be(front.Name);
            card.CardTypes.Should().BeEquivalentTo(front.Types, front.Name);
            CardColors.GetColors(card).Should().BeEquivalentTo(front.Colors, front.Name);
            card.Abilities.Should().BeEquivalentTo(front.Abilities, front.Name);
        }
    }

    /// <summary>A card that transforms in place without its back face's
    /// characteristics would keep the front face's. The files listed build an
    /// object that is itself the back face, and is named so.</summary>
    [Fact]
    public void EveryCardThatTransforms_SuppliesItsBackFacesCharacteristics()
    {
        string[] buildsTheBackFaceObject =
        [
            "ArchitectOfRestorationFactory.cs", "AvatarRokuFactory.cs",
            "BirgiGodOfStorytellingFactory.cs", "ReflectionOfKikiJikiFactory.cs",
        ];
        var transform = new Regex(@"\.MdfcState!?\.Transform\(\)");

        var missing = Directory.EnumerateFiles(Path.Combine(RepoRoot(), "Majik.Core"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .Where(f => File.ReadAllText(f) is var source && transform.IsMatch(source)
                && !source.Contains("BackFaceCharacteristics"))
            .Select(Path.GetFileName)
            .Except(buildsTheBackFaceObject)
            .ToList();

        missing.Should().BeEmpty("give MdfcState the back face's characteristics (#4417)");
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found above the test binaries");
    }
}
