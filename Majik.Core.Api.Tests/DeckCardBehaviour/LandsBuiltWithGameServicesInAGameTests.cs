using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3981 — a land built by its definition is built against the game's live
/// services (<c>Create(CardBuildContext)</c>), so the parts of its definition
/// that need them work in a real game, not only its shape. Each test plays the
/// land, or uses it, through <see cref="LiveTable"/>. The class guard is
/// <c>LandRouteClassTests.ALandBuiltByItsDefinition_IsBuiltWithTheGameServicesItsDefinitionTakes</c>.
/// </summary>
public sealed class LandsBuiltWithGameServicesInAGameTests
{
    private static async Task<LiveTable> Play(LiveTable t, ICard land)
    {
        var played = false;
        await t.RunAsync(p =>
        {
            if (played || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            played = true;
            return new PlayLandCommand(land.InstanceId);
        });
        t.Problems.Should().BeEmpty();
        played.Should().BeTrue();
        return t;
    }

    /// <summary>Imprint (CR 702.49a): the ETB trigger is registered with the
    /// game's TriggerManager, so playing the land exiles the colorless card;
    /// the second ability returns it.</summary>
    [Fact]
    public async Task UginsLabyrinth_ImprintsAColorlessSevenDrop_WhenPlayed_AndReturnsIt()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Ugin's Labyrinth", "Kozilek, Butcher of Truth"]), new Seat());
        var labyrinth = t.In(t.Alice, ZoneType.Hand, "Ugin's Labyrinth");
        var kozilek = t.In(t.Alice, ZoneType.Hand, "Kozilek, Butcher of Truth");
        t.YesNoAnswer = true;

        var played = false;
        var sent = false;
        ZoneType? afterPlay = null;
        string? previewImprinted = null;
        // #4131 review — the mana ability previews what it makes (its live
        // preview): {C}, or {C}{C} with a card exiled with the land. Without
        // the preview it read {0} and the bot under-counted its mana.
        string Preview() => labyrinth.Abilities.OfType<Majik.Core.Abilities.IManaAbility>().Single().ManaGenerated.ToBraceString();
        var previewEmpty = Preview();
        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (!played) { played = true; return new PlayLandCommand(labyrinth.InstanceId); }
            afterPlay ??= kozilek.Zone;
            previewImprinted ??= Preview();
            if (sent) return null;
            var r = p.LegalActions?.ActivatableAbilities.FirstOrDefault(a => a.PermanentInstanceId == labyrinth.InstanceId && a.Kind == "Activated");
            if (r is null) return null;
            sent = true;
            return new ActivateAbilityCommand(labyrinth.InstanceId, r.AbilityId);
        });
        t.Problems.Should().BeEmpty();
        afterPlay.Should().Be(ZoneType.Exile, "the imprint trigger fired when the land entered");
        sent.Should().BeTrue();
        kozilek.Zone.Should().Be(ZoneType.Hand, "{T}: Return the exiled card to its owner's hand");
        previewEmpty.Should().Be("{C}");
        previewImprinted.Should().Be("{C}{C}", "a card is exiled with the land");
    }

    /// <summary>"When this land enters, sacrifice it. When you do, search ..."
    /// (CR 603.12): the trigger is registered with the game, so the land is
    /// sacrificed and a basic Mountain, Forest or Plains enters tapped.</summary>
    [Fact]
    public async Task CabarettiCourtyard_SacrificesItself_AndFetchesABasic_WhenPlayed()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Cabaretti Courtyard"], Library: ["Mountain"], Wastes: 5), new Seat());
        var courtyard = t.In(t.Alice, ZoneType.Hand, "Cabaretti Courtyard");
        var mountain = t.In(t.Alice, ZoneType.Library, "Mountain");
        var life = t.Alice.LifeTotal;

        await Play(t, courtyard);

        courtyard.Zone.Should().Be(ZoneType.Graveyard, "it sacrificed itself");
        mountain.Zone.Should().Be(ZoneType.Battlefield, "the basic Mountain was searched for");
        ((Permanent)mountain).IsTapped.Should().BeTrue();
        t.Alice.LifeTotal.Should().Be(life + 1);
    }

    /// <summary>Delirium (CR 702.105a) — the copy effect is registered with the
    /// game's ContinuousEffectsService, so the land becomes a copy of the
    /// targeted permanent card until end of turn (CR 707.2), with its power
    /// and toughness: before #3981 it had none and died to CR 704.5f.</summary>
    [Fact]
    public async Task ShiftingWoodland_WithDelirium_BecomesACopyOfTheTargetedPermanentCard()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Shifting Woodland", "Forest", "Forest", "Forest", "Forest"],
                Graveyard: ["Savannah Lions", "Forest", "Lightning Bolt", "Duress"], Wastes: 5),
            new Seat());
        var woodland = t.In(t.Alice, ZoneType.Battlefield, "Shifting Woodland");
        var lions = t.In(t.Alice, ZoneType.Graveyard, "Savannah Lions");
        t.PreferTargets.Add(lions.InstanceId);
        var sent = false;
        string? copied = null;
        var creature = false;
        (int Power, int Toughness)? pt = null;
        await t.RunAsync(p =>
        {
            if (sent && copied is null && t.StackCount == 0)
            {
                var chars = t.Facade.ContinuousEffects.Compute((Permanent)woodland);
                copied = chars.Name;
                creature = chars.Types.Contains(CardType.Creature);
                if (chars is Majik.Core.Effects.CreatureCharacteristics cc) pt = (cc.Power, cc.Toughness);
            }
            if (sent || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            var r = p.LegalActions?.ActivatableAbilities.FirstOrDefault(a => a.PermanentInstanceId == woodland.InstanceId && a.Kind == "Activated");
            if (r is null) return null;
            sent = true;
            return new ActivateAbilityCommand(woodland.InstanceId, r.AbilityId);
        });
        t.Problems.Should().BeEmpty();
        sent.Should().BeTrue("four card types are in the graveyard: delirium");
        copied.Should().Be("Savannah Lions");
        creature.Should().BeTrue();
        pt.Should().Be((2, 1), "the copy has the copied creature's power and toughness (CR 707.2)");
        woodland.Zone.Should().Be(ZoneType.Battlefield, "a 2/1 does not die to CR 704.5f");
    }
}
