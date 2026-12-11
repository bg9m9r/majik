using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.CardData.Factories;

public sealed class UrzasSagaFactoryTests
{
    [Fact]
    public void TheFactoryPrintsAThreeChapterEnchantmentLand_WithoutAnIntrinsicManaAbility()
    {
        using var game = new TestGame();
        var saga = UrzasSagaFactory.Create(game.Alice);

        CurrentTypes.HasType(saga, CardType.Enchantment).Should().BeTrue();
        CurrentTypes.HasType(saga, CardType.Land).Should().BeTrue();
        CurrentTypes.HasSubtype(saga, CardSubtype.Saga).Should().BeTrue();
        saga.HasSupertype(CardSupertype.Legendary).Should().BeFalse();
        saga.Abilities.OfType<ManaAbility>().Should().BeEmpty();
        saga.SagaState!.FinalChapter.Should().Be(3);
    }
}
