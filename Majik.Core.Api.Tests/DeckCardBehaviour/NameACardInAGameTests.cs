using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3983 — "choose a card name" (CR 201.3) is one prompt a person answers with
/// any card's name: Cabal Therapist (as its reflexive trigger resolves) and
/// Meddling Mage (as it enters). A name no card has, or a land's name where the
/// card says "nonland", is refused and the prompt stays open.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class NameACardInAGameTests
{
    /// <summary>The first card-name prompt <paramref name="t"/>'s Alice gets is
    /// first answered with <paramref name="wrong"/>; whether that was refused,
    /// and why.</summary>
    private static Func<(bool Refused, string? Why)?> TryWrongNameFirst(LiveTable t, string wrong, IDisposable[] keep)
    {
        (bool, string?)? result = null;
        keep[0] = t.Facade.SubscribePrompts(p =>
        {
            if (result is not null || p.PlayerId != t.Alice.Id || p.CardNameView is null) return;
            var task = t.Facade.SubmitAsync(new ChooseCardNameCommand(wrong) { PlayerId = p.PlayerId });
            result = (task.IsFaulted, task.Exception?.GetBaseException().Message);
        });
        return () => result;
    }

    [Fact]
    public async Task CabalTherapist_NamesLightningBolt_BobDiscardsBothCopies_AndKeepsTheShock()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Cabal Therapist", "Memnite"]),
            new Seat(Hand: ["Lightning Bolt", "Lightning Bolt", "Shock"]));
        t.PreferNames.Add("Lightning Bolt");
        t.PreferTargets.Add(t.Bob.Id);
        t.YesNoAnswer = true;
        var keep = new IDisposable[1];
        var wrong = TryWrongNameFirst(t, "Island", keep);

        await t.RunAsync(_ => null);
        keep[0].Dispose();

        var prompt = t.Prompts.First(p => p.PlayerId == t.Alice.Id && p.CardNameView is not null);
        prompt.ExpectedKinds.Should().Contain(nameof(ChooseCardNameCommand));
        prompt.CardNameView!.NonlandOnly.Should().BeTrue("Cabal Therapist names a nonland card");
        prompt.CardNameView.Label.Should().Contain("Cabal Therapist").And.Contain("nonland card name");
        wrong()!.Value.Refused.Should().BeTrue("Island is a land's name");
        wrong()!.Value.Why.Should().Contain("not the name of a nonland card");
        t.Bob.Zones.Graveyard.GetCards().Count(c => c.Name == "Lightning Bolt").Should().Be(2,
            "CR 701.9: Bob discards all cards with the chosen name");
        t.Bob.Zones.Hand.GetCards().Should().ContainSingle(c => c.Name == "Shock", "a card with another name stays");
        t.Problems.Where(s => !s.Contains(nameof(ChooseCardNameCommand))).Should().BeEmpty();
    }

    [Fact]
    public async Task MeddlingMage_NamesLightningBolt_BobCannotCastIt_ButCanCastShock()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Meddling Mage"], Battlefield: ["Plains", "Island"]),
            new Seat(Hand: ["Lightning Bolt", "Shock"], Battlefield: ["Mountain"]));
        var mage = t.In(t.Alice, ZoneType.Hand, "Meddling Mage");
        var bolt = t.In(t.Bob, ZoneType.Hand, "Lightning Bolt");
        var shock = t.In(t.Bob, ZoneType.Hand, "Shock");
        t.PreferNames.Add("Lightning Bolt");
        var keep = new IDisposable[1];
        var wrong = TryWrongNameFirst(t, "Not A Card Name", keep);
        IReadOnlyList<Guid>? bobCastable = null;

        await t.RunAsync(t.InMain(() => LiveTable.Cast(mage)), p =>
        {
            if (bobCastable is null && !t.AliceTurn && t.IsMain && t.StackCount == 0 && p.LegalActions is { } legal)
                bobCastable = legal.CastableCardIds.ToList();
            return null;
        }, maxTurns: 2);
        keep[0].Dispose();

        wrong()!.Value.Refused.Should().BeTrue("CR 201.3: a name must be a card's name");
        mage.Zone.Should().Be(ZoneType.Battlefield);
        t.Facade.GetStateFor(t.Bob.Id)!.Players.SelectMany(p => p.Battlefield.Cards)
            .Single(c => c.InstanceId == mage.InstanceId).ChosenCardName.Should().Be("Lightning Bolt", "the chosen name is public");
        bobCastable.Should().NotBeNull();
        bobCastable!.Should().NotContain(bolt.InstanceId, "spells with the chosen name can't be cast");
        bobCastable.Should().Contain(shock.InstanceId, "a spell with another name can");
    }

    [Fact]
    public void TheNameSearch_FindsAnyCard_AndLeavesLandsOutForANonlandName()
    {
        GameFacade.SearchCardNames("lightning b").Should().Contain("Lightning Bolt");
        GameFacade.SearchCardNames("Island").Should().Contain("Island");
        GameFacade.SearchCardNames("Island", nonlandOnly: true).Should().NotContain("Island");
        GameFacade.SearchCardNames("Bolt", limit: 3).Should().HaveCountLessThanOrEqualTo(3);
    }
}
