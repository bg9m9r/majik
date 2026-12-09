using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.ValueObjects;
using Majik.TestSupport;
using Xunit;
using Creature = Majik.Core.Cards.Creature;

namespace Majik.Core.Tests.Rules;

/// <summary>
/// #5299 — the one targetability predicate (<see cref="Targetability"/>):
/// shroud (CR 702.18a), hexproof (702.11b, 702.11c), hexproof from a quality
/// (702.11d) and protection (702.16b) hold for every permanent, whatever its
/// types, and for players; "hexproof from" reads the same quality vocabulary as
/// protection (<see cref="ProtectionQuality"/>).
/// </summary>
public class TargetabilityTests
{
    private readonly TestGame _game = new();
    private Player Alice => _game.Alice;
    private Player Bob => _game.Bob;

    private static Instant Spell(string cost) => new("Probe", cost);

    private T Bobs<T>(T card, params string[] keywords) where T : Permanent
    {
        _game.Place(Bob, card);
        foreach (var k in keywords) card.AddAbility(new KeywordAbility(k, card, Bob));
        return card;
    }

    [Fact]
    public void Hexproof_OnEveryKindOfPermanent_StopsOpponentsOnly()
    {
        Permanent[] permanents =
        [
            Bobs(new Artifact("Relic", "{2}"), "Hexproof"),
            Bobs(new Enchantment("Ward", "{1}{W}"), "Hexproof"),
            Bobs(new Land("Field"), "Hexproof"),
            Bobs(new Planeswalker("Walker", "{3}", 4), "Hexproof"),
            Bobs(new Creature("Bear", "{1}{G}", 2, 2), "Hexproof"),
        ];
        foreach (var p in permanents)
        {
            Targetability.CanTarget(p, Alice, Spell("{R}")).Should().BeFalse($"{p.Name} has hexproof (CR 702.11b)");
            Targetability.CanTarget(p, Bob, Spell("{R}")).Should().BeTrue($"{p.Name}'s controller may target it");
        }
    }

    [Fact]
    public void Shroud_OnANoncreaturePermanent_StopsEveryone()
    {
        var aura = Bobs(new Enchantment("Ward", "{1}{W}"), "Shroud");
        Targetability.CanTarget(aura, Alice, null).Should().BeFalse("CR 702.18a");
        Targetability.CanTarget(aura, Bob, null).Should().BeFalse("CR 702.18a: its controller too");
    }

    [Theory]
    [InlineData("Hexproof from multicolored", "{R}{W}", false)]
    [InlineData("Hexproof from multicolored", "{R}", true)]
    [InlineData("Hexproof from monocolored", "{R}", false)]
    [InlineData("Hexproof from monocolored", "{R}{W}", true)]
    [InlineData("Hexproof from monocolored", "{3}", true)]
    [InlineData("Hexproof from each color", "{G}", false)]
    [InlineData("Hexproof from each color", "{3}", true)]
    [InlineData("Hexproof from blue and from black", "{B}", false)]
    [InlineData("Hexproof from blue and from black", "{R}", true)]
    [InlineData("Hexproof from instants", "{R}", false)]
    public void HexproofFrom_AQuality_OfTheSourceSpell(string keyword, string cost, bool targetable)
    {
        var relic = Bobs(new Artifact("Relic", "{2}"), keyword);
        Targetability.CanTarget(relic, Alice, Spell(cost)).Should().Be(targetable, $"{keyword} against a {cost} instant (CR 702.11d)");
        Targetability.CanTarget(relic, Bob, Spell(cost)).Should().BeTrue("hexproof from only stops opponents");
    }

    [Fact]
    public void HexproofFrom_AListOfCardTypes_IsEachType()
    {
        var walker = Bobs(new Planeswalker("Walker", "{3}", 4), "Hexproof from artifacts, creatures, and enchantments");
        Targetability.CanTarget(walker, Alice, new Artifact("Rod", "{1}")).Should().BeFalse();
        Targetability.CanTarget(walker, Alice, new Enchantment("Curse", "{B}")).Should().BeFalse();
        Targetability.CanTarget(walker, Alice, Spell("{R}")).Should().BeTrue("an instant is none of the three");
    }

    [Fact]
    public void HexproofFrom_Planeswalkers_StopsAPlaneswalkersAbility()
    {
        var angel = Bobs(new Creature("Angel", "{2}{W}{B}", 4, 4), "Hexproof from planeswalkers");
        Targetability.CanTarget(angel, Alice, new Planeswalker("Walker", "{3}", 4)).Should().BeFalse();
        Targetability.CanTarget(angel, Alice, Spell("{B}")).Should().BeTrue();
    }

    [Fact]
    public void HexproofFromAbilities_IsAQualityOfTheVocabulary()
    {
        ProtectionQuality.Parse("activated and triggered abilities").Should()
            .Equal(new ProtectionQuality.Abilities(Activated: true, Triggered: true));
        ProtectionQuality.Parse("activated and triggered abilities").Single().Matches(Spell("{R}")).Should().BeFalse();
    }

    [Fact]
    public void AStolenHexproofPermanent_IsTargetableByItsNewController()
    {
        var relic = Bobs(new Artifact("Relic", "{2}"), "Hexproof");
        _game.Services.Effects.Register(ControlEffects.Gain(relic, Alice));

        relic.Controller.Should().BeSameAs(Alice);
        Targetability.CanTarget(relic, Alice, Spell("{U}")).Should().BeTrue("its controller now is Alice (CR 702.11b)");
        Targetability.CanTarget(relic, Bob, Spell("{U}")).Should().BeFalse("its owner is now an opponent of its controller");
    }

    [Fact]
    public void APermanentThatLostHexproof_CanBeTargeted()
    {
        var relic = Bobs(new Artifact("Relic", "{2}"), "Hexproof");
        Targetability.CanTarget(relic, Alice, Spell("{R}")).Should().BeFalse("CR 702.11b");

        _game.Services.Effects.Register(AbilityEffects.RemoveUntilEndOfTurn(relic, "Hexproof"));

        Targetability.CanTarget(relic, Alice, Spell("{R}")).Should().BeTrue("its keywords are read after the layers, now (CR 613.1f)");
    }

    [Fact]
    public void APlayersHexproofFrom_StopsOpponentsMatchingSources()
    {
        _game.Services.Effects.Register(RuleEffects.PlayersHaveHexproofFromThisTurn(
            [Bob], [new ProtectionQuality.OfColor(ManaColor.Blue)]));

        Targetability.CanTarget(Bob, Alice, Spell("{U}")).Should().BeFalse("CR 702.11d");
        Targetability.RefusalOf(Bob, Alice, Spell("{U}"))!.Rule.Should().Be("702.11d");
        Targetability.CanTarget(Bob, Alice, Spell("{R}")).Should().BeTrue();
        Targetability.CanTarget(Bob, Bob, Spell("{U}")).Should().BeTrue("only opponents");
    }

    [Fact]
    public void AnObjectOffTheBattlefield_HasNoHexproofInForce()
    {
        var card = new Creature("Bear", "{1}{G}", 2, 2);
        _game.Place(Bob, card, Majik.Core.Zones.ZoneType.Graveyard);
        card.AddAbility(new KeywordAbility("Hexproof", card, Bob));
        Targetability.CanTarget(card, Alice, Spell("{B}")).Should().BeTrue("CR 113.6: a static ability works on the battlefield");
    }
}
