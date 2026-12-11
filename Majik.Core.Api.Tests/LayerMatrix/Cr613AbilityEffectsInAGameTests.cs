using FluentAssertions;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;
using static Majik.Core.Api.Tests.LayerMatrix.BoardMoves;

namespace Majik.Core.Api.Tests.LayerMatrix;

/// <summary>
/// #4590 — layer 6 effects that are data (<c>Effects/AbilityEffects</c>), in
/// real games, with the layer engine's view beside them: what a resolved
/// ability's effect depends on (CR 611.2a) and a static ability's condition.
/// </summary>
[Trait("Category", "LayerMatrix")]
[LayerShadowed]
public sealed class Cr613AbilityEffectsInAGameTests
{
    /// <summary>Merfolk Trickster's "it loses all abilities until end of turn" is the
    /// effect of a resolved ability: it goes on after the Trickster dies.</summary>
    [Fact]
    public async Task Rule611_2a_TheTrickstersEffect_OutlastsTheTrickster()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Wind Drake", "Mountain"]),
            BobWithTrickster);
        var drake = t.In(t.Alice, ZoneType.Battlefield, "Wind Drake");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        CardSnapshotDto? after = null;
        var bolted = false;
        await t.RunAsync(
            p =>
            {
                if (!t.AliceTurn || !t.IsMain || t.StackCount > 0 || !Look.Ready(t, p)) return null;
                if (bolted)
                {
                    if (bolt.Zone == ZoneType.Graveyard) after ??= Look.At(t, drake);
                    return null;
                }
                // The Trickster's trigger has resolved once the Drake is tapped.
                if (!((Permanent)drake).IsTapped) return null;
                bolted = true;
                t.TargetOrder.Enqueue(t.In(t.Bob, ZoneType.Battlefield, "Merfolk Trickster").InstanceId);
                return LiveTable.Cast(bolt);
            },
            BobTricksters(t, () => drake, () => true));

        t.Problems.Should().BeEmpty();
        t.Bob.Zones.Graveyard.GetCards().Should().Contain(c => c.Name == "Merfolk Trickster", "the Bolt killed it");
        KeywordsOf(after!).Should().BeEmpty("the effect does not depend on its source staying (CR 611.2a)");
    }

    /// <summary>#5543: the card the client is shown lists no ability the permanent has lost, and
    /// lists them again once the effect is over (CR 613.1f, 514.2).</summary>
    [Fact]
    public async Task Rule613_1f_TheClientIsShownNoAbilityTheTrickstersTargetHasLost()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Mother of Runes", "Wastes"]), BobWithTrickster);
        var mother = t.In(t.Alice, ZoneType.Battlefield, "Mother of Runes");
        CardSnapshotDto? before = null, after = null, nextTurn = null;
        await t.RunAsync(
            p =>
            {
                if (!Look.Ready(t, p) || t.StackCount > 0) return null;
                if (!((Permanent)mother).IsTapped) before ??= Look.At(t, mother);
                else if (t.AliceTurn) after ??= Look.At(t, mother);
                if (after is not null && t.BobHadATurn) nextTurn ??= Look.At(t, mother);
                return null;
            },
            BobTricksters(t, () => mother, () => before is not null), maxTurns: 3);

        t.Problems.Should().BeEmpty();
        before!.Abilities.Should().Contain(a => a.Kind == "Activated");
        after!.Abilities.Should().BeEmpty();
        nextTurn!.Abilities.Should().Contain(a => a.Kind == "Activated");
    }

    /// <summary>#5543: the offer, which the client and the bot both read, proposes no ability the
    /// permanent has lost, mana abilities included (CR 613.1f).</summary>
    [Fact]
    public async Task Rule613_1f_NoLostAbilityIsOffered()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Shivan Dragon", "Mountain"]), BobWithTrickster);
        var dragon = t.In(t.Alice, ZoneType.Battlefield, "Shivan Dragon");
        bool? before = null, after = null;
        bool Offered() => t.Prompts.Last().LegalActions!.ActivatableAbilities.Any(a => a.PermanentInstanceId == dragon.InstanceId);
        await t.RunAsync(
            p =>
            {
                if (!Look.Ready(t, p) || t.StackCount > 0 || !t.AliceTurn || !t.IsMain) return null;
                if (!((Permanent)dragon).IsTapped) before ??= Offered();
                else after ??= Offered();
                return null;
            },
            BobTricksters(t, () => dragon, () => before is not null));

        t.Problems.Should().BeEmpty();
        before.Should().BeTrue("the Dragon's {R} ability can be paid with the Mountain");
        after.Should().BeFalse();
    }

    /// <summary>Stoic Sphinx has hexproof as long as its controller has not cast a spell
    /// this turn (CR 601).</summary>
    [Fact]
    public async Task StoicSphinx_LosesHexproof_WhenItsControllerCastsASpell()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Memnite"], Battlefield: ["Stoic Sphinx"]),
            new Seat());
        var memnite = t.In(t.Alice, ZoneType.Hand, "Memnite");
        var sphinx = t.In(t.Alice, ZoneType.Battlefield, "Stoic Sphinx");
        CardSnapshotDto? before = null, after = null;
        await t.RunAsync(Look.InMain(t,
            () => { before = Look.At(t, sphinx); return LiveTable.Cast(memnite); },
            () => { after = Look.At(t, sphinx); return null; }));

        t.Problems.Should().BeEmpty();
        KeywordsOf(before!).Should().Contain("Hexproof");
        KeywordsOf(after!).Should().NotContain("Hexproof");
    }
}
