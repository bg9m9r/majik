using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3887: a permanent the table places at the start of a position must be
/// indistinguishable from one that was cast and entered, for each kind of
/// ability that outlasts the entry: a triggered ability (CR 603.6a), a static
/// ability (CR 604, 613), a replacement effect (CR 614) and an activated
/// ability (CR 602). Each kind is checked placed and cast with the same
/// assertion. Before the fix every placed trigger was silent, so a real-game
/// test read "does not work" for a card that works (Soul Warden gained no
/// life placed, and gains when cast). See <see cref="StartingPosition"/>.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class PlacedPermanentTriggersTests
{
    // ---- triggered ability: Soul Warden ----

    [Fact]
    public async Task APlacedSoulWarden_GainsLife_WhenAnotherCreatureEnters()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Grizzly Bears"], Battlefield: ["Soul Warden", "Forest", "Forest"]), new Seat());
        var bears = t.In(t.Alice, ZoneType.Hand, "Grizzly Bears");

        await t.RunAsync(t.InMain(() => LiveTable.Cast(bears)));

        t.Problems.Should().BeEmpty();
        bears.Zone.Should().Be(ZoneType.Battlefield);
        t.Alice.LifeTotal.Should().Be(21);
    }

    [Fact]
    public async Task ACastSoulWarden_GainsLife_TheSameWay()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Soul Warden", "Grizzly Bears"], Battlefield: ["Plains", "Forest", "Forest"]), new Seat());
        var warden = t.In(t.Alice, ZoneType.Hand, "Soul Warden");
        var bears = t.In(t.Alice, ZoneType.Hand, "Grizzly Bears");

        await t.RunAsync(t.InMain(() => LiveTable.Cast(warden), () => LiveTable.Cast(bears)));

        t.Problems.Should().BeEmpty();
        t.Alice.LifeTotal.Should().Be(21);
    }

    // ---- triggered ability on a death: Blood Artist (#3883) ----

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BloodArtist_DrainsWhenACreatureDies_PlacedOrCast(bool placed)
    {
        var t = placed
            ? LiveTable.Create(new Seat(Battlefield: ["Blood Artist", "Mogg Fanatic", "Mountain", "Swamp", "Swamp"]), new Seat())
            : LiveTable.Create(new Seat(Hand: ["Blood Artist"], Battlefield: ["Mogg Fanatic", "Mountain", "Swamp", "Swamp"]), new Seat());
        var fanatic = t.In(t.Alice, ZoneType.Battlefield, "Mogg Fanatic");
        t.PreferTargets.Add(t.Bob.Id);

        await t.RunAsync(placed
            ? t.InMain(() => Activate(fanatic))
            : t.InMain(() => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Blood Artist")), () => Activate(fanatic)));

        t.Problems.Should().BeEmpty();
        fanatic.Zone.Should().Be(ZoneType.Graveyard);
        t.Bob.LifeTotal.Should().Be(18, "1 from Mogg Fanatic, 1 from Blood Artist's drain");
        t.Alice.LifeTotal.Should().Be(21, "Blood Artist: you gain 1 life");
    }

    // ---- static ability: Honor of the Pure ----

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HonorOfThePure_PumpsYourWhiteCreatures_PlacedOrCast(bool placed)
    {
        var t = placed
            ? LiveTable.Create(new Seat(Battlefield: ["Honor of the Pure", "Soul Warden"]), new Seat())
            : LiveTable.Create(new Seat(Hand: ["Honor of the Pure"], Battlefield: ["Soul Warden", "Plains", "Plains"]), new Seat());
        var warden = t.In(t.Alice, ZoneType.Battlefield, "Soul Warden");
        var power = 0;

        await t.RunAsync(placed
            ? t.InMain(() => { power = ((Creature)warden).GetPower(); return null; })
            : t.InMain(() => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Honor of the Pure")),
                       () => { power = ((Creature)warden).GetPower(); return null; }));

        t.Problems.Should().BeEmpty();
        power.Should().Be(2, "Soul Warden is a white 1/1; Honor of the Pure gives white creatures you control +1/+1");
    }

    // ---- replacement effect: Leyline of the Void ----

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeylineOfTheVoid_ExilesADyingOpposingCreature_PlacedOrCast(bool placed)
    {
        var t = placed
            ? LiveTable.Create(new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Leyline of the Void", "Mountain"]), new Seat(Battlefield: ["Grizzly Bears"]))
            : LiveTable.Create(new Seat(Hand: ["Leyline of the Void", "Lightning Bolt"], Battlefield: ["Swamp", "Swamp", "Swamp", "Swamp", "Mountain"]), new Seat(Battlefield: ["Grizzly Bears"]));
        var bears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");

        await t.RunAsync(placed
            ? t.InMain(() => Bolt(bolt, bears))
            : t.InMain(() => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Leyline of the Void")), () => Bolt(bolt, bears)));

        t.Problems.Should().BeEmpty();
        bears.Zone.Should().Be(ZoneType.Exile, "Leyline of the Void: if a card would be put into an opponent's graveyard, exile it instead");
    }

    // ---- triggered ability on a death by damage: Blood Artist (probe for #3883) ----

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BloodArtist_DrainsWhenABoltedCreatureDies_PlacedOrCast(bool placed)
    {
        var t = placed
            ? LiveTable.Create(new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Blood Artist", "Mountain"]), new Seat(Battlefield: ["Grizzly Bears"]))
            : LiveTable.Create(new Seat(Hand: ["Blood Artist", "Lightning Bolt"], Battlefield: ["Mountain", "Swamp", "Swamp", "Swamp"]), new Seat(Battlefield: ["Grizzly Bears"]));
        var bears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        t.PreferTargets.Add(t.Bob.Id);

        await t.RunAsync(placed
            ? t.InMain(() => Bolt(bolt, bears))
            : t.InMain(() => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Blood Artist")), () => Bolt(bolt, bears)));

        t.Problems.Should().BeEmpty();
        bears.Zone.Should().Be(ZoneType.Graveyard);
        t.Bob.LifeTotal.Should().Be(19, "Blood Artist: target player loses 1 life");
        t.Alice.LifeTotal.Should().Be(21, "and you gain 1 life");
    }

    // ---- activated ability: Mogg Fanatic ----

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MoggFanatic_SacrificesToDealOne_PlacedOrCast(bool placed)
    {
        var t = placed
            ? LiveTable.Create(new Seat(Battlefield: ["Mogg Fanatic"]), new Seat())
            : LiveTable.Create(new Seat(Hand: ["Mogg Fanatic"], Battlefield: ["Mountain"]), new Seat());
        t.PreferTargets.Add(t.Bob.Id);
        ICard? fanatic = placed ? t.In(t.Alice, ZoneType.Battlefield, "Mogg Fanatic") : null;

        await t.RunAsync(placed
            ? t.InMain(() => Activate(fanatic!))
            : t.InMain(() => LiveTable.Cast(fanatic = t.In(t.Alice, ZoneType.Hand, "Mogg Fanatic")), () => Activate(fanatic!)));

        t.Problems.Should().BeEmpty();
        fanatic!.Zone.Should().Be(ZoneType.Graveyard);
        t.Bob.LifeTotal.Should().Be(19);
    }

    private static CastSpellCommand Bolt(ICard bolt, ICard target) => new(bolt.InstanceId, new[] { target.InstanceId }, null, null);

    private static ActivateAbilityCommand Activate(ICard card)
    {
        var ability = ((Permanent)card).EffectiveAbilities.OfType<IActivatedAbility>().First(a => a is not IManaAbility);
        return new ActivateAbilityCommand(card.InstanceId, ability.Id);
    }
}
