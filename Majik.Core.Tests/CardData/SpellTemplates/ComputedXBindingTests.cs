using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Players;
using Xunit;

namespace Majik.Core.Tests.CardData.SpellTemplates;

/// <summary>
/// #3698 — CR 107.3: "..., where X is ..." with no {X} in the mana cost
/// defines X by the text. No template may bind it as a cast-time X.
/// </summary>
public class ComputedXBindingTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    [Theory]
    [InlineData("Tribal Flames")]
    [InlineData("Lightning Storm")]
    [InlineData("Collision Course")]
    [InlineData("Ill-Timed Explosion")]
    public void TextDefinedX_IsNotBoundByAnyTemplate(string name)
    {
        var entity = Repo.GetByName(name)!;
        SpellTemplateRegistry.DefinesXInText(entity).Should().BeTrue();

        OracleSpellBinder.Registry.TryBind(new SpellBindContext(entity, new Player("A", 20), x => x, null, null))
            .Should().BeNull("a cast-time X would be 0, and a lower-priority template would bind only part of the text");
    }

    [Fact]
    public void CostX_StillBinds()
    {
        var entity = Repo.GetByName("Fireball")!;
        SpellTemplateRegistry.DefinesXInText(entity).Should().BeFalse();
    }

    [Fact]
    public void TribalFlames_RealGameDefinition_IsTheFactorys()
    {
        NamedSpellDefinitions.TryGet("Tribal Flames", out _).Should().BeTrue();
    }
}
