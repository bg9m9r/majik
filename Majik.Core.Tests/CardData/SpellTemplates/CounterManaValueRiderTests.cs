using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Players;
using Xunit;

namespace Majik.Core.Tests.CardData.SpellTemplates;

/// <summary>
/// #3752 — CR 202.3 / 601.2c: a counterspell's mana value rider ("target spell
/// with mana value 2") stays on its target request, so the candidate pool and
/// the resolution recheck read it.
/// </summary>
public class CounterManaValueRiderTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    [Theory]
    [InlineData("Spell Snare", "target spell with mana value 2")]
    [InlineData("Disdainful Stroke", "target spell with mana value 4 or greater")]
    [InlineData("Counterspell", "target spell")]
    public void BoundTargetDescription_KeepsTheManaValueRider(string name, string description)
    {
        var entity = Repo.GetByName(name)!;
        var def = OracleSpellBinder.Registry.TryBind(new SpellBindContext(entity, new Player("A", 20), x => x, null, null));

        def.Should().NotBeNull();
        def!.TargetRequests.Should().ContainSingle().Which.Description.Should().Be(description);
    }
}
