using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Tokens;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3915 — auto-pay is unavailable only when every payment spends a permanent
/// (a sacrifice or discard cost, #3683); tapping a land or a creature for mana
/// is ordinary (CR 601.2g, 605.3a). The Yawgmoth deck's costs and sources, in
/// real games. Cost payable only by a Treasure or Spawn:
/// <see cref="AutoPaySacrificeSourcesInAGameTests"/>. Delighted Halfling's
/// coloured mana is only for legendary spells (CR 106.6), so it pays a
/// non-legendary spell's generic mana only.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class AutoPayForOrdinarySourcesInAGameTests
{
    [Theory]
    // Lands alone.
    [InlineData("Badgermole Cub", new[] { "Forest", "Forest" }, new[] { "Forest", "Forest" })]
    [InlineData("Yawgmoth, Thran Physician", new[] { "Swamp", "Overgrown Tomb", "Forest", "Forest" }, new[] { "Swamp", "Overgrown Tomb", "Forest", "Forest" })]
    // Lands and a mana creature.
    [InlineData("Badgermole Cub", new[] { "Forest", "Delighted Halfling" }, new[] { "Forest", "Delighted Halfling" })]
    [InlineData("Grist, the Hunger Tide", new[] { "Swamp", "Forest", "Delighted Halfling" }, new[] { "Swamp", "Forest", "Delighted Halfling" })]
    // A mana creature alone.
    [InlineData("Agatha's Soul Cauldron", new[] { "Delighted Halfling", "Delighted Halfling" }, new[] { "Delighted Halfling", "Delighted Halfling" })]
    public async Task AnOrdinaryPayment_IsAutoPaid_TappingThoseSources(string spell, string[] board, string[] tapped)
    {
        var (t, card) = Table(spell, board, spawn: true);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(card)), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        ManaPrompt(t).AutoPayAvailable.Should().BeTrue("lands and mana creatures pay without spending a permanent");
        card.Zone.Should().Be(ZoneType.Battlefield, "the cost was paid");
        t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Where(p => p.IsTapped).Select(p => p.Name)
            .Should().BeEquivalentTo(tapped, "auto-pay taps exactly these sources");
        t.Alice.Zones.Battlefield.GetCards().Should().Contain(c => c.Name == "Eldrazi Spawn", "the Spawn was not needed, so it is not sacrificed");
    }

    private static (LiveTable, ICard) Table(string spell, string[] board, bool spawn)
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { spell }, Battlefield: board), new Seat());
        foreach (var c in t.Alice.Zones.Battlefield.GetCards().OfType<Creature>()) c.ClearSummoningSickness();
        if (spawn)
        {
            var token = TokenFactory.CreateEldraziSpawn(t.Alice);
            if (token.Zone != ZoneType.Battlefield) t.PlaceBuilt(t.Alice, token);
            ((Creature)token).ClearSummoningSickness();
        }
        return (t, t.In(t.Alice, ZoneType.Hand, spell));
    }

    private static Majik.Core.Api.Dtos.ManaPaymentViewDto ManaPrompt(LiveTable t)
    {
        lock (t.Prompts)
            return t.Prompts.Select(p => p.ManaPayment).OfType<Majik.Core.Api.Dtos.ManaPaymentViewDto>().Should().ContainSingle().Subject;
    }
}
