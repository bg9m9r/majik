using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4604 — what is offered is what the stages of a cast would accept, and what
/// they accept is what is offered (CR 117.1, 601.2). Each test is a way the two
/// used to differ.
/// </summary>
public sealed class OfferIsTheDryRunInAGameTests
{
    private readonly TestGame _game = new();

    private Player Alice => _game.Alice;
    private Player Bob => _game.Bob;

    private Majik.Core.Api.Dtos.LegalActionsDto Offer()
    {
        var context = _game.Context(Alice);
        using var scope = _game.Game.EnterScope();
        return PriorityLegalActions.Build(context, _game.Services.Effects);
    }

    private void Library(params string[] topFirst)
    {
        foreach (var name in topFirst) _game.Place(Alice, name, ZoneType.Library);
        for (var i = 0; i < 3; i++) _game.Place(Alice, "Island", ZoneType.Library);
    }

    // ── A cast an effect offers (CR 702.62a, 702.85a), #4102 and #4422 ──

    private async Task<ICard> CascadeFromShardlessAgentAsync()
    {
        Library("Grizzly Bears");
        var bears = Alice.Zones.Library.GetCards().Single(c => c.Name == "Grizzly Bears");
        var agent = _game.Place(Alice, "Shardless Agent", ZoneType.Hand);
        _game.AddMana(Alice, "1GU");
        // Answered only if the cast is offered.
        _game.Script(Alice).QueueYesNo(true);

        (await _game.CastAsync(Alice, agent)).Should().BeTrue();
        await _game.ResolveAsync();
        return bears;
    }

    private async Task<ICard> LoseTheLastTimeCounterAsync()
    {
        var bloom = (Card)_game.Place(Alice, "Lotus Bloom", ZoneType.Exile);
        bloom.SetSuspendTimeCounters(1);
        Library();
        _game.Script(Alice).QueueYesNo(true);

        await _game.RunTurnAsync(Alice);
        return bloom;
    }

    [Theory]
    [InlineData("Trinisphere")]
    [InlineData("Teferi, Time Raveler")]
    public async Task Cascade_ACastTheGameWouldRefuse_IsNotOffered(string piece)
    {
        _game.Enter(Bob, piece);
        var reversed = _game.Record<CastReversedEvent>();

        var bears = await CascadeFromShardlessAgentAsync();

        bears.Zone.Should().Be(ZoneType.Library, "it could not be cast, so it went to the bottom (CR 702.85a)");
        reversed.Should().BeEmpty("a cast the game would refuse is never begun (CR 601.2)");
        _game.Script(Alice).ActionsReversed.Should().BeEmpty();
    }

    [Fact]
    public async Task Cascade_UnderTrinisphere_WithThreeUntappedLands_IsCastForThree()
    {
        _game.Enter(Bob, "Trinisphere");
        var lands = Enumerable.Range(0, 3).Select(_ => _game.Place(Alice, "Forest")).Cast<Permanent>().ToList();

        var bears = await CascadeFromShardlessAgentAsync();

        bears.Zone.Should().Be(ZoneType.Battlefield);
        lands.Should().OnlyContain(l => l.IsTapped);
    }

    [Fact]
    public async Task Cascade_WithNothingInTheWay_IsCast()
    {
        var bears = await CascadeFromShardlessAgentAsync();

        bears.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Theory]
    [InlineData("Trinisphere")]
    [InlineData("Teferi, Time Raveler")]
    public async Task Suspend_ACastTheGameWouldRefuse_IsNotOffered(string piece)
    {
        _game.Enter(Bob, piece);
        var reversed = _game.Record<CastReversedEvent>();

        var bloom = await LoseTheLastTimeCounterAsync();

        bloom.Zone.Should().Be(ZoneType.Exile, "it remains exiled (CR 702.62a)");
        reversed.Should().BeEmpty();
        _game.Script(Alice).ActionsReversed.Should().BeEmpty();
    }

    [Fact]
    public async Task Suspend_WithNothingInTheWay_IsCast()
    {
        var bloom = await LoseTheLastTimeCounterAsync();

        bloom.Zone.Should().Be(ZoneType.Battlefield);
    }

    // ── Timing and costs a command could get round ──────────────────────

    [Fact]
    public async Task ASorceryWithFlashback_IsNotCastInTheUpkeep_ByACommandNoOfferListed()
    {
        var looting = _game.Place(Alice, "Faithless Looting", ZoneType.Graveyard);
        _game.AddMana(Alice, "2R");
        _game.SetTurn(Alice, StepStateType.Upkeep);
        Offer().CastOptions.Should().NotContain(o => o.CardInstanceId == looting.InstanceId);

        var cast = await _game.ActAsync(Alice, new PriorityAction.CastSpell(
            looting, [], AlternativeCost: new FlashbackAlternativeCost(ManaCost.Parse("{2}{R}"))));

        cast.Should().BeFalse("a sorcery is cast only at sorcery speed, whatever pays for it (CR 307.1, 702.34a)");
        looting.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Theory]
    [InlineData("Grizzly Bears", "1G")]
    [InlineData("Sol Ring", "1")]
    public async Task APermanentSpell_IsNotCastOutsideSorceryTiming_ByACommandNoOfferListed(string name, string mana)
    {
        var card = _game.Place(Alice, name, ZoneType.Hand);
        _game.AddMana(Alice, mana);
        _game.SetTurn(Bob);

        Offer().CastableCardIds.Should().NotContain(card.InstanceId);
        (await _game.CastAsync(Alice, card)).Should().BeFalse("only in her own main phase, stack empty (CR 117.1a, 302.1)");
        card.Zone.Should().Be(ZoneType.Hand);

        _game.SetTurn(Alice);
        _game.AddMana(Alice, mana);
        (await _game.CastAsync(Alice, card)).Should().BeTrue("the control: her own turn");
    }

    [Fact]
    public async Task ACardWithNoManaCost_IsNotCastFromHand()
    {
        var vision = _game.Place(Alice, "Ancestral Vision", ZoneType.Hand);

        Offer().CastableCardIds.Should().NotContain(vision.InstanceId);
        (await _game.CastAsync(Alice, vision, Alice)).Should().BeFalse("an unpayable cost can't be paid (CR 118.6)");
        vision.Zone.Should().Be(ZoneType.Hand);
    }

    [Fact]
    public void TheLandFaceOfAModalCard_IsOfferedOnlyWhenALandCanBePlayed()
    {
        var recovery = _game.Place(Alice, "Bala Ged Recovery // Bala Ged Sanctuary", ZoneType.Hand);
        _game.SetTurn(Alice, StepStateType.Upkeep);

        Offer().CastOptions.Should().NotContain(
            o => o.CardInstanceId == recovery.InstanceId && o.Kind == "BackFace", "a land is played at sorcery speed (CR 305.1)");

        _game.SetTurn(Alice, StepStateType.PreCombatMain);
        Offer().CastOptions.Should().Contain(o => o.CardInstanceId == recovery.InstanceId && o.Kind == "BackFace");
    }

    // ── Casts the offer used to leave out ───────────────────────────────

    private async Task<Majik.Core.Spells.Spell> BobCastsAsync(string name, string mana, params object[] targets)
    {
        var card = _game.Place(Bob, name, ZoneType.Hand);
        _game.AddMana(Bob, mana);
        (await _game.CastAsync(Bob, card, targets)).Should().BeTrue();
        return _game.Services.Stack.GetAll().OfType<Majik.Core.Spells.Spell>().Single(s => ReferenceEquals(s.Card, card));
    }

    [Fact]
    public async Task MysticalDispute_IsOfferedAtItsPriceAgainstABlueSpell_AndCastAtIt()
    {
        await BobCastsAsync("Lightning Bolt", "R", Alice);
        var blue = await BobCastsAsync("Opt", "U");
        var dispute = _game.Place(Alice, "Mystical Dispute", ZoneType.Hand);
        _game.AddMana(Alice, "U");

        Offer().CastableCardIds.Should().Contain(dispute.InstanceId, "it costs {U} aimed at the blue spell (CR 601.2f)");

        (await _game.CastAsync(Alice, dispute, blue)).Should().BeTrue();
    }
}
