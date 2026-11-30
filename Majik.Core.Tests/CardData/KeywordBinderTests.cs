using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Effects;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Xunit;

namespace Majik.Core.Tests.CardData;

public class KeywordBinderTests
{
    private readonly Player _alice = new("Alice", 20);

    [Fact]
    public void Bind_AttachesOneKeywordAbilityPerEvergreenKeyword()
    {
        var card = new Creature("Test", "1", 1, 1);
        var entity = new CardEntity { Name = "Test", Keywords = "[\"Flying\",\"Vigilance\"]" };

        KeywordBinder.Bind(card, entity, _alice);

        var keywords = card.Abilities.OfType<KeywordAbility>().Select(k => k.Keyword).ToList();
        keywords.Should().Contain(new[] { "Flying", "Vigilance" });
    }

    [Theory]
    [InlineData("Flying", true)]
    [InlineData("Trample", true)]
    [InlineData("Vigilance", true)]
    [InlineData("Haste", true)]
    [InlineData("First strike", true)]
    [InlineData("Double strike", true)]
    [InlineData("Deathtouch", true)]
    [InlineData("Lifelink", true)]
    [InlineData("Reach", true)]
    [InlineData("Menace", true)]
    [InlineData("Defender", true)]
    [InlineData("Indestructible", true)]
    [InlineData("Flash", true)]
    public void Bind_RecognisesEvergreen(string keyword, bool expected)
    {
        var card = new Creature("Test", "1", 1, 1);
        var entity = new CardEntity { Name = "Test", Keywords = $"[\"{keyword}\"]" };

        KeywordBinder.Bind(card, entity, _alice);

        card.Abilities.OfType<KeywordAbility>().Any(k => k.Keyword.Equals(keyword, StringComparison.OrdinalIgnoreCase))
            .Should().Be(expected);
    }

    [Fact]
    public void Bind_MarksEveryPrintedKeyword_AndSkipsWordsThatAreNotKeywords()
    {
        // #3839 — a card has every keyword it prints (CR 702), whether or not
        // the engine acts on it; a word that is not a CR 702 keyword ("Scry")
        // is not one.
        var card = new Creature("Test", "1", 1, 1);
        var entity = new CardEntity { Name = "Test", Keywords = "[\"Storm\",\"Suspend\",\"Scry\"]" };

        KeywordBinder.Bind(card, entity, _alice);

        card.Abilities.OfType<KeywordAbility>().Select(k => k.Keyword).Should().Equal("Storm", "Suspend");
    }

    [Fact]
    public void Bind_EmptyKeywordsArray_NoOps()
    {
        var card = new Creature("Test", "1", 1, 1);
        var entity = new CardEntity { Name = "Test", Keywords = "[]" };

        KeywordBinder.Bind(card, entity, _alice);

        card.Abilities.Should().BeEmpty();
    }

    [Fact]
    public void Bind_FlyingFromDb_CombatAbilitiesSeesIt()
    {
        var c = new Creature("Air Elemental", "3UU", 4, 4);
        var entity = new CardEntity { Name = "Air Elemental", Keywords = "[\"Flying\"]" };

        KeywordBinder.Bind(c, entity, _alice);

        CombatAbilities.HasFlying(c).Should().BeTrue();
    }

    /// <summary>
    /// #3963 / #3871 — a prowess trigger a factory built on a throwaway layers
    /// service (it had no live one) pumps a service the game never computes.
    /// The binder removes it and builds the live trigger, so the creature has
    /// exactly one prowess trigger and it pumps on the game's service
    /// (CR 702.108a). Without the removal the dead trigger counts as the
    /// keyword's trigger and the live one is never built.
    /// </summary>
    [Fact]
    public void Bind_ReplacesAProwessTriggerBuiltOnAnotherLayersService()
    {
        var c = new Creature("Monastery Swiftspear", "R", 1, 2);
        c.SetController(_alice);
        var throwaway = new ContinuousEffectsService();
        c.AddAbility(ProwessFactory.Build(c, throwaway));
        var live = new ContinuousEffectsService();
        var entity = new CardEntity { Name = "Monastery Swiftspear", Keywords = "[\"Prowess\"]" };

        KeywordBinder.Bind(c, entity, _alice, live);

        var prowess = c.Abilities.OfType<TriggeredAbility>().Where(t => t.KeywordName == "Prowess").ToList();
        prowess.Should().ContainSingle("the dead trigger is replaced, not kept beside the live one");
        ProwessFactory.PumpsOn(prowess[0], live).Should().BeTrue("the trigger pumps on the game's layers service");
        ProwessFactory.PumpsOn(prowess[0], throwaway).Should().BeFalse();
    }

    /// <summary>A prowess trigger already on the game's service is kept.</summary>
    [Fact]
    public void Bind_KeepsAProwessTriggerBuiltOnTheGamesService()
    {
        var c = new Creature("Monastery Swiftspear", "R", 1, 2);
        c.SetController(_alice);
        var live = new ContinuousEffectsService();
        var built = ProwessFactory.Build(c, live);
        c.AddAbility(built);
        var entity = new CardEntity { Name = "Monastery Swiftspear", Keywords = "[\"Prowess\"]" };

        KeywordBinder.Bind(c, entity, _alice, live);

        c.Abilities.OfType<TriggeredAbility>().Where(t => t.KeywordName == "Prowess").Should().ContainSingle()
            .Which.Should().BeSameAs(built);
    }
}