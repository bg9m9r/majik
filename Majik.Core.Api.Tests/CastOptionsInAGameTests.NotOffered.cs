using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4940 — CR 601.3 / 305.1 / 602.2: a priority command that names a card is
/// accepted only for an action on the prompt it answers
/// (<see cref="PromptDto.LegalActions"/>). Anything else is refused with a
/// reason, the prompt stays open and nothing changes: the host of an online
/// game does not trust a client's command.
/// </summary>
public partial class CastOptionsInAGameTests
{
    /// <summary>On Alice's first priority prompt that satisfies
    /// <paramref name="when"/>, submits <paramref name="command"/> and keeps
    /// what the facade said; then passes on the same prompt.</summary>
    private static async Task<(Exception? Refusal, PromptDto Prompt)> SubmitOnce(
        Table t, Func<GameCommand> command, Func<PromptDto, bool>? when = null, Action? onRefused = null,
        Func<PromptDto, Player, GameCommand?>? decide = null)
    {
        Exception? refusal = null;
        PromptDto? seen = null;
        await Play(t, firstSlot: 0, maxTurns: 1, (p, me) =>
        {
            if (seen != null || !ReferenceEquals(me, t.Alice) || (when != null && !when(p))) return null;
            seen = p;
            // A refusal faults the task at once. Do not wait on an accepted
            // command here: the engine cannot go on while this callback runs.
            var sent = t.Facade.SubmitAsync(command() with { PlayerId = t.Alice.Id });
            if (sent.IsFaulted) refusal = sent.Exception!.InnerException;
            onRefused?.Invoke();
            return null;
        }, decide);
        seen.Should().NotBeNull("the command was sent on a priority prompt");
        return (refusal, seen!);
    }

    /// <summary>A prompt of Alice's main phase, where her hand's land is
    /// playable.</summary>
    private static bool MainPhase(PromptDto p) => p.ExpectedKinds.Contains(nameof(PlayLandCommand));

    /// <summary>Where every card of both players is, and what is tapped.</summary>
    private static string Snapshot(Table t) => string.Join("|",
        new[] { t.Alice, t.Bob }.SelectMany(p => new[]
        {
            ZoneType.Hand, ZoneType.Battlefield, ZoneType.Graveyard, ZoneType.Exile, ZoneType.Library,
        }.Select(z => $"{p.Name}.{z}:" + string.Join(",",
            p.Zones.GetZone(z).GetCards()
                .Select(c => $"{c.InstanceId}{(c is Permanent { IsTapped: true } ? "T" : "")}")
                .OrderBy(id => id, StringComparer.Ordinal)))
        .Append($"{p.Name}.life:{p.LifeTotal}").Append($"{p.Name}.pool:{p.ManaPool.Total}")))
        + $"|stack:{t.Facade.GetStateFor(t.Alice.Id)!.Stack.Count}";

    /// <summary>Alice can cast (a Shock) and play a land (a Forest) from her
    /// hand, so the prompt accepts both command kinds; the card under test is
    /// placed where the case says.</summary>
    private static (Table Table, ICard Named) TableWith(string name, bool bobs, ZoneType zone)
    {
        var named = new[] { (name, zone) };
        var hand = new[] { ("Shock", ZoneType.Hand), ("Forest", ZoneType.Hand) };
        var t = Build(
            bobs ? hand : hand.Concat(named).ToArray(),
            new[] { CardSubtype.Mountain, CardSubtype.Island, CardSubtype.Island },
            bobs ? named : Array.Empty<(string, ZoneType)>(), Array.Empty<CardSubtype>());
        var owner = bobs ? t.Bob : t.Alice;
        var card = owner.Zones.GetZone(zone).GetCards().Single(c => c.Name == name
            // The Forest case: the hand's Forest is the control, not the case.
            && (bobs || zone != ZoneType.Hand));
        return (t, card);
    }

    [Theory]
    [InlineData("Lightning Bolt", false, ZoneType.Graveyard)]
    [InlineData("Think Twice", false, ZoneType.Graveyard)] // flashback without its option
    [InlineData("Lava Dart", false, ZoneType.Graveyard)]
    [InlineData("Lightning Bolt", false, ZoneType.Library)]
    [InlineData("Lightning Bolt", false, ZoneType.Exile)]
    [InlineData("Lightning Bolt", true, ZoneType.Hand)]
    [InlineData("Lightning Bolt", true, ZoneType.Graveyard)]
    public async Task APlainCast_OfACardNoRuleLetsThePlayerCast_IsRefused_AndNothingChanges(
        string name, bool bobs, ZoneType zone)
    {
        var (t, card) = TableWith(name, bobs, zone);
        string? before = null, after = null;

        var (refusal, _) = await SubmitOnce(t, () =>
        {
            before = Snapshot(t);
            return new CastSpellCommand(card.InstanceId, Array.Empty<Guid>(), null, null);
        }, when: MainPhase, onRefused: () => after = Snapshot(t));

        refusal.Should().NotBeNull($"a {name} in {(bobs ? "the opponent's" : "your")} {zone} cannot be cast (CR 601.3)");
        refusal!.Message.Should().Contain("not offered");
        after.Should().Be(before);
        card.Zone.Should().Be(zone);
        t.Bob.LifeTotal.Should().Be(20);
        if (zone == ZoneType.Library || (bobs && zone == ZoneType.Hand))
            refusal.Message.Should().NotContain(name, "the refusal does not reveal a hidden card");
    }

    [Theory]
    [InlineData(false, ZoneType.Graveyard)]
    [InlineData(false, ZoneType.Library)]
    [InlineData(false, ZoneType.Exile)]
    [InlineData(true, ZoneType.Hand)]
    public async Task PlayingALand_NoRuleLetsThePlayerPlay_IsRefused(bool bobs, ZoneType zone)
    {
        var (t, land) = TableWith("Swamp", bobs, zone);

        var (refusal, _) = await SubmitOnce(t, () => new PlayLandCommand(land.InstanceId), MainPhase);

        refusal.Should().NotBeNull($"a land in {zone} cannot be played (CR 305.1)");
        refusal!.Message.Should().Contain("not offered");
        land.Zone.Should().Be(zone);
        if (zone == ZoneType.Library || bobs) refusal.Message.Should().NotContain("Swamp", "a hidden card is not revealed");
    }

    [Theory]
    [InlineData(false, ZoneType.Graveyard)]
    [InlineData(false, ZoneType.Library)]
    [InlineData(false, ZoneType.Exile)]
    [InlineData(true, ZoneType.Hand)]
    [InlineData(true, ZoneType.Battlefield)]
    public async Task AManaAbility_OfACardThatIsNotThePlayersPermanent_IsRefused(bool bobs, ZoneType zone)
    {
        var (t, land) = TableWith("Swamp", bobs, zone);

        var (refusal, _) = await SubmitOnce(t, () => new ActivateManaAbilityCommand(land.InstanceId, ""));

        refusal.Should().NotBeNull("only a mana ability the prompt lists is activated (CR 605.3a)");
        t.Alice.ManaPool.Total.Should().Be(0);
        land.Zone.Should().Be(zone);
    }

    [Theory]
    [InlineData(false, ZoneType.Graveyard)]
    [InlineData(false, ZoneType.Library)]
    [InlineData(false, ZoneType.Exile)]
    [InlineData(true, ZoneType.Battlefield)]
    public async Task AnAbility_OfACardThatIsNotThePlayersPermanent_IsRefused(bool bobs, ZoneType zone)
    {
        // Alice's own fetch land on the battlefield puts the activation kind on
        // the prompt; the fetch under test is elsewhere.
        var mine = new List<(string, ZoneType)> { ("Bloodstained Mire", ZoneType.Battlefield) };
        if (!bobs) mine.Add(("Wooded Foothills", zone));
        var t = Build(mine.ToArray(), Array.Empty<CardSubtype>(),
            bobs ? new[] { ("Wooded Foothills", zone) } : Array.Empty<(string, ZoneType)>(), Array.Empty<CardSubtype>());
        var fetch = t.Find(bobs ? t.Bob : t.Alice, "Wooded Foothills");
        var ability = fetch.Abilities.OfType<IActivatedAbility>().Single(a => a is not IManaAbility);

        var (refusal, _) = await SubmitOnce(t, () => new ActivateAbilityCommand(fetch.InstanceId, ability.Id));

        refusal.Should().NotBeNull("only an ability the prompt lists is activated (CR 602.2)");
        fetch.Zone.Should().Be(zone);
        t.Alice.LifeTotal.Should().Be(20);
        t.Bob.LifeTotal.Should().Be(20);
    }

    /// <summary>A card exiled with permission is cast with the option that
    /// names the permission's cost, not as a card from the hand.</summary>
    [Fact]
    public async Task APlainCast_OfACardExiledWithPermission_IsRefused_ItsOptionIsTheWay()
    {
        var (t, card) = TableWith("Lightning Bolt", bobs: false, ZoneType.Exile);
        ((Card)card).GrantRuntimeExileCast(t.Alice, ManaCost.Zero);

        var (refusal, prompt) = await SubmitOnce(t,
            () => new CastSpellCommand(card.InstanceId, Array.Empty<Guid>(), null, null));

        prompt.LegalActions!.CastOptions!.Should().Contain(o => o.CardInstanceId == card.InstanceId && o.Id == "exile");
        refusal.Should().NotBeNull();
        refusal!.Message.Should().Contain("not offered").And.Contain("exile");
        card.Zone.Should().Be(ZoneType.Exile);
    }

    /// <summary>"You may cast that card" names a player, not a zone: a card in
    /// the opponent's exile (Ragavan's, an opponent's adventurer) is offered
    /// to the player the permission names.</summary>
    [Fact]
    public async Task ACardInTheOpponentsExile_WithPermissionToCastIt_IsOfferedAndCast()
    {
        var t = Build(Array.Empty<(string, ZoneType)>(), new[] { CardSubtype.Mountain },
            new[] { ("Lightning Bolt", ZoneType.Exile) }, Array.Empty<CardSubtype>());
        var bolt = (Card)t.Find(t.Bob, "Lightning Bolt");
        bolt.GrantRuntimeExileCast(t.Alice, ManaCost.Parse("R"));

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, CastOnce(t, bolt, "exile"));

        Offered(prompts, bolt, "FromExile").Should().NotBeNull();
        prompts.Where(p => p.PlayerId == t.Bob.Id).SelectMany(p => p.LegalActions?.CastOptions ?? [])
            .Should().BeEmpty("the permission is Alice's");
        t.Bob.LifeTotal.Should().Be(17);
        t.Bob.Zones.Graveyard.GetCards().Should().Contain(bolt, "it resolves into its owner's graveyard (CR 608.2n)");
    }

    /// <summary>The same for a land to play, also with no land in hand.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ALandInExile_WithPermissionToPlayIt_IsOfferedAndPlayed(bool bobs)
    {
        var exiled = new[] { ("Swamp", ZoneType.Exile) };
        var none = Array.Empty<(string, ZoneType)>();
        var t = Build(bobs ? none : exiled, Array.Empty<CardSubtype>(), bobs ? exiled : none, Array.Empty<CardSubtype>());
        var land = (Card)t.Find(bobs ? t.Bob : t.Alice, "Swamp");
        ExilePlayPermission.Grant(land, t.Alice, ManaCost.Zero);
        var played = false;

        await Play(t, firstSlot: 0, maxTurns: 1, (p, me) =>
        {
            if (played || !ReferenceEquals(me, t.Alice)
                || p.LegalActions?.PlayableLandIds.Contains(land.InstanceId) != true) return null;
            played = true;
            return new PlayLandCommand(land.InstanceId);
        });

        played.Should().BeTrue("the land is offered");
        land.Zone.Should().Be(ZoneType.Battlefield);
        land.Controller.Should().BeSameAs(t.Alice);
    }
}
