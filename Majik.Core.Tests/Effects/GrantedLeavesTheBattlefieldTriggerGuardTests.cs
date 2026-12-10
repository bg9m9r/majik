using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Layers;
using Majik.Core.Players;
using Majik.Core.Targeting;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Effects;

/// <summary>
/// #5237 — an ability a layer 6 effect gave a permanent that triggers when it
/// leaves the battlefield looks back in time (CR 603.10a, 603.6c): it is judged
/// by what the permanent had as it left, though the grant has ended with its
/// stay. The class is every way of granting an ability (<c>AbilityEffects</c>:
/// <c>Gains</c>, <c>Copied</c>, <c>AttachedHas</c>, <c>HasWhile</c>,
/// <c>PermanentsHave</c>) and every way to leave the battlefield; the cards
/// that grant one are played through the facade in
/// <c>GrantedLeavesTheBattlefieldTriggersInAGameTests</c> (Api tests).
/// </summary>
[Trait("Category", "Guard")]
public sealed class GrantedLeavesTheBattlefieldTriggerGuardTests : IDisposable
{
    public enum Route { Gains, Copied, AttachedHas, HasWhile, PermanentsHave }

    private readonly TestGame _game = new();

    public void Dispose() => _game.Dispose();

    public static TheoryData<Route, ZoneType> Departures()
    {
        var data = new TheoryData<Route, ZoneType>();
        foreach (var route in Enum.GetValues<Route>())
        {
            foreach (var to in new[] { ZoneType.Graveyard, ZoneType.Exile, ZoneType.Hand, ZoneType.Library })
                data.Add(route, to);
        }
        return data;
    }

    /// <summary>The grant is taken off as the permanent leaves, and the ability
    /// triggers all the same: for every route that grants one and wherever the
    /// permanent goes.</summary>
    [Theory]
    [MemberData(nameof(Departures))]
    public async Task AGrantedLeavesTheBattlefieldTrigger_LooksBack_ForEveryRouteAndEveryDeparture(Route route, ZoneType to)
    {
        var (bearer, fired) = Arrange(route);

        _game.Services.Zones.MoveCard(bearer, ZoneType.Battlefield, to);
        await _game.ResolveAsync();

        bearer.Abilities.OfType<TriggeredAbility>().Should().BeEmpty("the grant has ended: the card has no such ability in " + to);
        fired.Should().Equal(_game.Alice);
    }

    /// <summary>CR 603.3a, 603.10a — the ability is controlled by whoever
    /// controlled the permanent as it left, and its "you" is that player.</summary>
    [Theory]
    [InlineData(Route.Gains)]
    [InlineData(Route.Copied)]
    [InlineData(Route.AttachedHas)]
    [InlineData(Route.HasWhile)]
    [InlineData(Route.PermanentsHave)]
    public async Task AGrantedLeavesTheBattlefieldTrigger_BelongsToTheControllerAsItLeft(Route route)
    {
        var (bearer, fired) = Arrange(route);
        bearer.SetController(_game.Bob);
        _game.Services.Effects.SyncAbilityGrants();

        _game.Services.Zones.MoveCard(bearer, ZoneType.Battlefield, ZoneType.Graveyard);
        await _game.ResolveAsync();

        fired.Should().Equal(_game.Bob);
    }

    /// <summary>"Loses all abilities", or the grant itself ending, before the
    /// permanent leaves: it has no such ability to look back at.</summary>
    [Theory]
    [InlineData(Route.Gains)]
    [InlineData(Route.Copied)]
    [InlineData(Route.AttachedHas)]
    [InlineData(Route.HasWhile)]
    [InlineData(Route.PermanentsHave)]
    public async Task AGrantedAbilityLostBeforeItLeaves_DoesNotTrigger(Route route)
    {
        var (bearer, fired) = Arrange(route);
        _game.Services.Effects.Register(AbilityEffects.LoseAll(bearer));
        _game.Services.Effects.SyncAbilityGrants();
        bearer.Abilities.OfType<TriggeredAbility>().Should().BeEmpty("the ability was lost");

        _game.Services.Zones.MoveCard(bearer, ZoneType.Battlefield, ZoneType.Graveyard);
        await _game.ResolveAsync();

        fired.Should().BeEmpty();
    }

    [Fact]
    public async Task AGrantThatHasExpired_DoesNotTrigger()
    {
        var bearer = Bearer();
        var fired = new List<Player>();
        var grant = AbilityEffects.Gains(bearer, LeavesAbility(fired));
        _game.Services.Effects.Register(grant);
        grant.Sync();
        _game.Services.Effects.Unregister(grant);

        _game.Services.Zones.MoveCard(bearer, ZoneType.Battlefield, ZoneType.Graveyard);
        await _game.ResolveAsync();

        fired.Should().BeEmpty();
    }

    /// <summary>The permanent comes back after it left: the card is another
    /// object (CR 400.7) and has no ability of the old one, and leaving again
    /// does not trigger it a second time.</summary>
    [Fact]
    public async Task AGrantedAbility_IsNotHeldByTheNextObjectOfTheCard()
    {
        var (bearer, fired) = Arrange(Route.Gains);

        _game.Services.Zones.MoveCard(bearer, ZoneType.Battlefield, ZoneType.Graveyard);
        await _game.ResolveAsync();
        _game.Services.Zones.MoveCard(bearer, ZoneType.Graveyard, ZoneType.Battlefield);
        await _game.ResolveAsync();
        _game.Services.Zones.MoveCard(bearer, ZoneType.Battlefield, ZoneType.Graveyard);
        await _game.ResolveAsync();

        fired.Should().HaveCount(1);
    }

    // ---- the inventory of the pool ------------------------------------------------------

    private static readonly Regex QuotedTrigger = new(
        "[\"“]((?:When|Whenever)\\b[^\"”]*)[\"”]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex Leaves = new(
        @"\b(dies|leaves the battlefield|is put into a graveyard from the battlefield|is put into exile from the battlefield)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The implemented cards that give an object a leaves-the-battlefield
    /// ability ("gains 'When this creature dies, ...'"), each with where it is
    /// proved. A new one is a card whose ability this class does not cover yet:
    /// play it through the facade and list it here. Cards that make a token with
    /// such an ability give the token its own, and are not a grant.</summary>
    private static readonly Dictionary<string, string> Granting = new(StringComparer.Ordinal)
    {
        ["Fake Your Own Death"] = "GrantedLeavesTheBattlefieldTriggersInAGameTests",
        ["Malakir Rebirth"] = "GrantedLeavesTheBattlefieldTriggersInAGameTests",
        ["Undying Malice"] = "GrantedLeavesTheBattlefieldTriggersInAGameTests",
    };

    // Blitz (CR 702.152a): the card's own ability, which its cast turns on; not a layer 6 grant.
    private static readonly string[] OfAnotherMechanism = ["Tenacious Underdog"];

    [Fact]
    public void EveryImplementedCardThatGrantsALeavesTheBattlefieldAbility_IsListed()
    {
        var found = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var card in EmbeddedCardRepository.Shared.Search(q: null, implementedOnly: true, limit: int.MaxValue))
        {
            var texts = card.Faces.Count > 0
                ? card.Faces.Select(f => (f.Name, f.OracleText))
                : [(card.Name, card.OracleText)];
            foreach (var (name, text) in texts)
            {
                if (GrantsALeavesAbility(text)) found.Add(name);
            }
        }

        found.ExceptWith(OfAnotherMechanism);
        found.Should().BeEquivalentTo(Granting.Keys,
            "a card that grants a leaves-the-battlefield ability needs a real game that kills the bearer (CR 603.10a)");
    }

    private static bool GrantsALeavesAbility(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        foreach (Match quoted in QuotedTrigger.Matches(text))
        {
            var trigger = quoted.Groups[1].Value.Split(',')[0];
            if (!Leaves.IsMatch(trigger)) continue;
            var line = text[(text.LastIndexOf('\n', quoted.Index) + 1)..quoted.Index];
            if (line.Contains("create", StringComparison.OrdinalIgnoreCase)) continue;
            return true;
        }
        return false;
    }

    // ---- the arrangement ---------------------------------------------------------------

    private Creature Bearer() => _game.Place(_game.Alice, new Creature("Bearer", "{1}{G}", 2, 2));

    /// <summary>"When this leaves the battlefield": records who "you" is as it resolves.</summary>
    private static GrantedAbility LeavesAbility(List<Player> fired) => GrantedAbility.Triggered("leaves", bearer =>
        new TriggeredAbility(
            source: bearer,
            controller: bearer.Controller!,
            condition: new EventTriggerCondition<CardMovedEvent>((e, _) =>
                ReferenceEquals(e.DepartedCard, bearer) && e.FromZone == ZoneType.Battlefield && e.ToZone != ZoneType.Battlefield),
            effects: [Effect.WithContext("leaves", rc => fired.Add(rc.You(bearer)))],
            activeZones: [ZoneType.Battlefield]));

    private (Creature Bearer, List<Player> Fired) Arrange(Route route)
    {
        var bearer = Bearer();
        var fired = new List<Player>();
        var ability = LeavesAbility(fired);
        var effects = _game.Services.Effects;
        switch (route)
        {
            case Route.Gains:
                effects.Register(AbilityEffects.Gains(bearer, ability));
                break;
            case Route.Copied:
                effects.Register(AbilityEffects.Copied(bearer, ability, untilEndOfTurn: false, ObjectTracking.ThisObject));
                break;
            case Route.AttachedHas:
                var sword = _game.Place(_game.Alice, new Artifact("Sword", "{3}"));
                sword.AttachTo(bearer);
                effects.Register(AbilityEffects.AttachedHas(sword, ability));
                break;
            case Route.HasWhile:
                effects.Register(AbilityEffects.HasWhile(bearer, !ObjectFilter.Tapped, ability));
                break;
            case Route.PermanentsHave:
                var lord = _game.Place(_game.Alice, new Enchantment("Lord", "{2}"));
                effects.Register(AbilityEffects.PermanentsHave(lord, ObjectFilter.Is(CardType.Creature), ability));
                break;
        }
        effects.SyncAbilityGrants();
        bearer.Abilities.OfType<TriggeredAbility>().Should().ContainSingle("the grant is in force before it leaves");
        return (bearer, fired);
    }
}
