using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Players.Agents;
using Majik.Core.Spells;
using Majik.Core.Stack;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4219 — what the bots' graveyard hate answers, in real games. A spell or
/// ability on the stack is a graveyard threat when resolving it would move a
/// card out of a graveyard (seen by resolving it in a copy of the game), and a
/// graveyard card is one when it has an ability that works there: unearth is
/// now activated from the graveyard (CR 702.84a), as its own ability declares.
/// </summary>
public sealed class GraveyardThreatsInAGameTests
{
    private static readonly string[] None = [];

    /// <summary>CR 702.84a — unearth is activated from the graveyard; before
    /// #4219 the engine never offered it there (its cost is only mana).</summary>
    [Fact]
    public async Task Unearth_IsOfferedFromTheGraveyard_AndReturnsTheCard()
    {
        var t = LiveTable.Create(new Seat(None, ["Mountain", "Mountain"], ["Hellspark Elemental"], None), new Seat());
        var hellspark = t.In(t.Alice, ZoneType.Graveyard, "Hellspark Elemental");
        var offered = false;
        var returned = false;

        await t.RunAsync(t.InMain(
            () =>
            {
                offered = t.Prompts.LastOrDefault()?.LegalActions?.ActivatableAbilities
                    .Any(a => a.PermanentInstanceId == hellspark.InstanceId) == true;
                var unearth = ((Card)hellspark).Abilities.OfType<IActivatedAbility>().First(a => ActivationZone.Of(a) == ZoneType.Graveyard);
                return offered ? new ActivateAbilityCommand(hellspark.InstanceId, unearth.Id) : null;
            },
            () => { returned = hellspark.Zone == ZoneType.Battlefield; return null; }), null, maxTurns: 1);

        offered.Should().BeTrue("unearth works from the graveyard");
        returned.Should().BeTrue("unearth returns the card to the battlefield");
        t.Problems.Should().BeEmpty();
    }

    /// <summary>Living End cast by cascade, with small creature cards in
    /// Alice's graveyard: a threat while it is on the stack. The cascade
    /// trigger and Violent Outburst themselves are not.</summary>
    [Fact]
    public async Task LivingEnd_OnTheStack_IsAThreat()
    {
        var t = LiveTable.Create(
            new Seat(["Violent Outburst"], ["Mountain", "Mountain", "Forest"], ["Grizzly Bears", "Grizzly Bears"], ["Living End"]),
            new Seat());
        var outburst = t.In(t.Alice, ZoneType.Hand, "Violent Outburst");
        var seen = new List<(string Top, bool Threat)>();

        await t.RunAsync(
            t.InMain(() => LiveTable.Cast(outburst)),
            _ => { Record(t, seen); return null; },
            maxTurns: 1);

        seen.Should().Contain(s => s.Top == "Living End" && s.Threat, "Living End returns the creature cards from the graveyards");
        seen.Where(s => s.Top != "Living End").Should().OnlyContain(s => !s.Threat, "cascade and Violent Outburst move nothing out of a graveyard");
    }

    /// <summary>Persist (Kitchen Finks) and undying (Young Wolf): Alice kills
    /// her own creature; its trigger on the stack is a threat, the Bolt is not.</summary>
    [Theory]
    [InlineData("Kitchen Finks")]
    [InlineData("Young Wolf")]
    public async Task APersistOrUndyingTrigger_OnTheStack_IsAThreat(string creature)
    {
        var t = LiveTable.Create(new Seat(["Lightning Bolt"], [creature, "Mountain"], None, None), new Seat());
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        t.PreferTargets.Add(t.In(t.Alice, ZoneType.Battlefield, creature).InstanceId);
        var seen = new List<(string Top, bool Threat)>();

        await t.RunAsync(
            t.InMain(() => LiveTable.Cast(bolt)),
            _ => { Record(t, seen); return null; },
            maxTurns: 1);

        seen.Should().Contain(s => s.Top == "ability" && s.Threat, $"{creature}'s trigger returns it from the graveyard");
        seen.Where(s => s.Top == "Lightning Bolt").Should().OnlyContain(s => !s.Threat, "the Bolt itself moves nothing out of a graveyard");
    }

    /// <summary>A dry run happens inside the live game's flow and must leave it
    /// alone: the copy is the current game while its object resolves, so its
    /// zone moves, shuffles and triggers never reach the live event bus (the
    /// live game's own triggers would answer events that never happened there
    /// and refill its stack at every priority offer, #4246). A fetch land's
    /// ability on the stack searches, moves and shuffles in the copy.</summary>
    [Fact]
    public async Task ADryRun_OfAnAbilityOnTheStack_PublishesNothingOnTheLiveGame()
    {
        var t = LiveTable.Create(new Seat(None, ["Wooded Foothills", "Mountain"], None, ["Mountain"]), new Seat());
        var fetch = t.In(t.Alice, ZoneType.Battlefield, "Wooded Foothills");
        var leaked = new List<string>();
        var judged = 0;
        var inDryRun = false;
        t.Facade.EventBus.SubscribeAll(e => { if (inDryRun) leaked.Add(e.GetType().Name); });

        await t.RunAsync(
            t.InMain(() =>
            {
                var ability = ((Card)fetch).Abilities.OfType<IActivatedAbility>().First();
                return new ActivateAbilityCommand(fetch.InstanceId, ability.Id);
            }),
            _ =>
            {
                if (t.Facade.LiveStack.IsEmpty) return null;
                inDryRun = true;
                try { GraveyardHateActivationPolicy.ThreatExists(t.Bob, [t.Alice, t.Bob], t.Facade.LiveStack); judged++; }
                finally { inDryRun = false; }
                return null;
            },
            maxTurns: 1);

        judged.Should().BeGreaterThan(0, "the fetch ability was on the stack while judged");
        leaked.Should().BeEmpty("the copy resolved the ability, the live game saw nothing of it");
    }

    private static void Record(LiveTable t, List<(string Top, bool Threat)> seen)
    {
        if (t.Facade.LiveStack.IsEmpty) return;
        var top = StackEntry.Unwrap(t.Facade.LiveStack.Top!) switch
        {
            ISpell s => s.Card.Name,
            _ => "ability",
        };
        seen.Add((top, GraveyardHateActivationPolicy.ThreatExists(t.Bob, [t.Alice, t.Bob], t.Facade.LiveStack)));
    }
}
