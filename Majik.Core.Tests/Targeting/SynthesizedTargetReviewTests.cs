using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Targeting;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.TargetingPipeline;

/// <summary>#3722 review: the regressions the reviewer found, each checked.</summary>
public class SynthesizedTargetReviewTests
{
    private static readonly EmbeddedCardRepository Repo = new();
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;

    private Majik.Core.Game.SpellDefinition? Bind(string name) =>
        OracleSpellBinder.Registry.TryBind(new SpellBindContext(Repo.GetByName(name)!, _alice, x => x, null, null));

    private Permanent With(Permanent p, params string[] keywords)
    {
        foreach (var k in keywords) p.AddAbility(new Majik.Core.Abilities.KeywordAbility(k, p, null));
        _game.Place(_alice, p);
        return p;
    }

    /// <summary>"target artifact, enchantment, or creature with flying": the
    /// keyword rider belongs to "creature" only (CR 115.1).</summary>
    [Fact]
    public void AKeywordRider_InATypeList_AppliesOnlyToItsOwnType()
    {
        var rider = TargetCandidateService.KeywordAbilityRider("target artifact, enchantment, or creature with flying")!;

        rider(With(new Artifact("Mind Stone", "{2}"))).Should().BeTrue("an artifact needs no flying");
        rider(With(new Enchantment("Spreading Seas", "{1}{U}"))).Should().BeTrue("an enchantment needs no flying");
        rider(With(new Creature("Birds of Paradise", "{G}", 0, 1), "Flying")).Should().BeTrue();
        rider(With(new Creature("Grizzly Bears", "{1}{G}", 2, 2))).Should().BeFalse("a creature must have flying");
    }

    [Fact]
    public void AKeywordRider_OnASingleType_StillAppliesToIt()
    {
        var rider = TargetCandidateService.KeywordAbilityRider("target creature with flying")!;

        rider(With(new Creature("Grizzly Bears", "{1}{G}", 2, 2))).Should().BeFalse();
        rider(With(new Creature("Birds of Paradise", "{G}", 0, 1), "Flying")).Should().BeTrue();
    }

    /// <summary>A single-effect template does not bind one mode of a modal
    /// spell and drop the others (CR 700.2): Molten Collapse is bound mode by
    /// mode or not at all.</summary>
    [Fact]
    public void MoltenCollapse_IsNotBoundAsItsNonlandPermanentModeAlone()
    {
        var def = Bind("Molten Collapse");

        if (def is null) return;
        def.TargetRequests.Select(r => r.Description)
            .Should().Contain(d => d.Contains("creature or planeswalker"), "the creature mode is not dropped");
    }

    /// <summary>Footsteps of the Goryo's delayed sacrifice is not something
    /// the reanimation template does: the card stays unbound rather than
    /// castable without it (#3822 binds the family).</summary>
    [Fact]
    public void FootstepsOfTheGoryo_IsNotBoundWithoutItsDelayedSacrifice()
    {
        Bind("Footsteps of the Goryo").Should().BeNull();
    }
}
