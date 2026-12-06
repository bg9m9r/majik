using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4371 â€” CR 611.2b, 514.2. "Until your next turn" lasts through the opponent's turn and ends when its
/// controller's next turn begins; "until end of turn" ends at the cleanup step. Every implemented card with
/// the wording, in a real game: Alice acts on turn 1; the effect is read at Bob's first main phase (after
/// Alice's cleanup step) and again at the first main phase of the turn after Alice's next turn begins.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class UntilYourNextTurnInAGameTests
{
    private static string[] Of(string name, int n) => Enumerable.Repeat(name, n).ToArray();

    private static ActivateLoyaltyAbilityCommand Loyalty(ICard pw, int change) =>
        new(pw.InstanceId, ((Planeswalker)pw).EffectiveAbilities.OfType<LoyaltyAbility>().First(a => a is LoyaltyAbility l && l.LoyaltyChange == change).Id);

    /// <summary>
    /// Alice's <paramref name="script"/> on turn 1. <paramref name="read"/> is evaluated at the first prompt, per turn and
    /// per player, with the stack empty in a main phase: the result is keyed by (turn number, prompted player).
    /// Turn 2 is Bob's first, 3 is Alice's next, 4 is Bob's second.
    /// </summary>
    private static async Task<Dictionary<(int Turn, bool Alice), T>> Through<T>(
        LiveTable t, Func<PromptDto, GameCommand?> script, Func<PromptDto, T> read, int turns = 3)
    {
        var seen = new Dictionary<(int, bool), T>();
        void Look(PromptDto p)
        {
            if (!t.IsMain || t.StackCount != 0 || p.LegalActions is null) return;
            var key = (t.Facade.CurrentTurn, p.PlayerId == t.Alice.Id);
            if (key.Item1 > 1 && !seen.ContainsKey(key)) seen[key] = read(p);
        }
        await t.RunAsync(p => { Look(p); return script(p); }, p => { Look(p); return null; }, maxTurns: turns);
        return seen;
    }

    [Fact]
    public async Task LilianaTheLastHope_Plus1_TheCreatureStaysShrunkThroughTheOpponentsTurn_AndIsRestoredOnHerControllersNextTurn()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Liliana, the Last Hope"], Battlefield: Of("Swamp", 3)), new Seat(Battlefield: ["Hill Giant"]));
        var liliana = (Planeswalker)t.In(t.Alice, ZoneType.Hand, "Liliana, the Last Hope");
        var giant = (Permanent)t.In(t.Bob, ZoneType.Battlefield, "Hill Giant");
        t.PreferTargets.Add(giant.InstanceId);
        var seen = await Through(t, t.InMain(() => LiveTable.Cast(liliana), () => Loyalty(liliana, 1)),
            _ => (giant.GetEffectivePower(), giant.GetEffectiveToughness()));
        t.Problems.Should().BeEmpty();
        seen[(2, false)].Should().Be((1, 2), "-2/-1 until her next turn: still shrunk on Bob's turn");
        seen[(3, true)].Should().Be((3, 3), "the effect ended as Alice's next turn began");
    }

    [Fact]
    public async Task VivienChampionOfTheWilds_Plus1_TheCreatureKeepsVigilanceAndReachThroughTheOpponentsTurn_ThenLosesThem()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Vivien, Champion of the Wilds"], Battlefield: ["Memnite", .. Of("Forest", 5)]), new Seat());
        var vivien = (Planeswalker)t.In(t.Alice, ZoneType.Hand, "Vivien, Champion of the Wilds");
        var memnite = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Memnite");
        t.PreferTargets.Add(memnite.InstanceId);
        var seen = await Through(t, t.InMain(() => LiveTable.Cast(vivien), () => Loyalty(vivien, 1)),
            _ => (memnite.HasEffectiveKeyword("Vigilance"), memnite.HasEffectiveKeyword("Reach")));
        t.Problems.Should().BeEmpty();
        seen[(2, false)].Should().Be((true, true));
        seen[(3, true)].Should().Be((false, false));
    }

    [Fact(Skip = "#3978 Wrenn and Realmbreaker's loyalty abilities are not the printed ones (the +1 mills; it does not animate a land)")]
    public async Task WrennAndRealmbreaker_Plus1_TheLandStaysACreatureThroughTheOpponentsTurn_ThenIsOnlyALand()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Wrenn and Realmbreaker"], Battlefield: [.. Of("Forest", 3), "Mountain"]), new Seat());
        var wrenn = (Planeswalker)t.In(t.Alice, ZoneType.Hand, "Wrenn and Realmbreaker");
        var mountain = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Mountain");
        t.PreferTargets.Add(mountain.InstanceId);
        var seen = await Through(t, t.InMain(() => LiveTable.Cast(wrenn), () => Loyalty(wrenn, 1)),
            _ => (mountain.IsEffectivelyCreature(), mountain.IsEffectivelyCreature() ? mountain.GetEffectivePower() : 0));
        t.Problems.Should().BeEmpty();
        seen[(2, false)].Should().Be((true, 3), "a 3/3 Elemental creature until her next turn");
        seen[(3, true)].Item1.Should().BeFalse();
    }

    [Fact]
    public async Task TeferiTimeRaveler_Plus1_ASorceryCanBeCastOnTheOpponentsTurn_ThenNoLonger()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Teferi, Time Raveler", "Divination"], Battlefield: ["Plains", "Plains", .. Of("Island", 6)]),
            new Seat());
        var teferi = (Planeswalker)t.In(t.Alice, ZoneType.Hand, "Teferi, Time Raveler");
        var divination = t.In(t.Alice, ZoneType.Hand, "Divination");
        var seen = await Through(t, t.InMain(() => LiveTable.Cast(teferi), () => Loyalty(teferi, 1)),
            p => p.LegalActions!.CastableCardIds.Contains(divination.InstanceId), turns: 4);
        t.Problems.Should().BeEmpty();
        seen[(2, true)].Should().BeTrue("until her next turn, sorcery spells can be cast as though they had flash (Bob's turn)");
        seen[(4, true)].Should().BeFalse("not on Bob's turn after Alice's next turn began");
    }

    [Fact]
    public async Task ReflectorMage_TheBouncedCardCannotBeRecastOnTheOpponentsTurn_ButCanAfterItsControllersNextTurnBegan()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Reflector Mage"], Battlefield: ["Plains", "Island", "Island"]),
            new Seat(Battlefield: ["Hill Giant", .. Of("Mountain", 4)]));
        var mage = t.In(t.Alice, ZoneType.Hand, "Reflector Mage");
        var giant = t.In(t.Bob, ZoneType.Battlefield, "Hill Giant");
        t.PreferTargets.Add(giant.InstanceId);
        var seen = await Through(t, t.InMain(() => LiveTable.Cast(mage)),
            p => p.PlayerId == t.Bob.Id && p.LegalActions!.CastableCardIds.Contains(giant.InstanceId), turns: 4);
        t.Problems.Should().BeEmpty();
        giant.Zone.Should().NotBe(ZoneType.Battlefield, "the Mage bounced it");
        seen[(2, false)].Should().BeFalse("Bob can't cast a spell with that name until Alice's next turn");
        seen[(4, false)].Should().BeTrue("the restriction ended when Alice's next turn began");
    }

    [Fact]
    public async Task FearOfFalling_TheAttackedCreatureStaysShrunkAndGroundedThroughTheOpponentsTurn_ThenIsRestored()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Fear of Falling"]), new Seat(Battlefield: ["Birds of Paradise"]));
        var fear = t.In(t.Alice, ZoneType.Battlefield, "Fear of Falling");
        var birds = (Permanent)t.In(t.Bob, ZoneType.Battlefield, "Birds of Paradise");
        t.Attack.Add(fear.InstanceId);
        t.PreferTargets.Add(birds.InstanceId);
        var seen = await Through(t, _ => null, _ => (birds.GetEffectivePower(), birds.HasEffectiveKeyword("Flying")));
        t.Problems.Should().BeEmpty();
        seen[(2, false)].Should().Be((-2, false), "-2/-0 and no flying until Alice's next turn");
        seen[(3, true)].Should().Be((0, true));
    }

    [Fact]
    public async Task HopeOfGhirapur_TheDamagedPlayerCannotCastNoncreatureSpellsOnTheirTurn_ButCanAfterNextTurnBegan()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Hope of Ghirapur"]),
            new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Mountain", "Mountain"]));
        var hope = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Hope of Ghirapur");
        var bolt = t.In(t.Bob, ZoneType.Hand, "Lightning Bolt");
        var sac = hope.EffectiveAbilities.OfType<IActivatedAbility>().First(a => a is not IManaAbility);
        t.Attack.Add(hope.InstanceId);
        t.PreferTargets.Add(t.Bob.Id);
        var sent = false;
        var seen = await Through(t, p =>
        {
            if (sent || !t.AliceTurn || t.Facade.CurrentPhase != StepStateType.PostCombatMain || t.StackCount != 0) return null;
            sent = true;
            return new ActivateAbilityCommand(hope.InstanceId, sac.Id);
        }, p => p.PlayerId == t.Bob.Id && p.LegalActions!.CastableCardIds.Contains(bolt.InstanceId), turns: 4);
        t.Problems.Should().BeEmpty();
        sent.Should().BeTrue();
        t.Bob.LifeTotal.Should().Be(19, "Hope dealt combat damage to Bob");
        hope.Zone.Should().Be(ZoneType.Graveyard, "it was sacrificed");
        seen[(2, false)].Should().BeFalse("until her next turn Bob can't cast noncreature spells");
        seen[(4, false)].Should().BeTrue("it ended when Alice's next turn began");
    }

    [Fact]
    public async Task KarnPlusOne_OnAnEquipment_ItCanNotEquipItselfOrACreatureWhileItIsOne_OnTheOpponentsTurnToo()
    {
        // CR 301.5c — an Equipment that's also a creature can't equip a creature, and can't equip itself. The
        // animation now lasts through the opponent's turn, where the bot's equip turned up as a fault
        // ("Permanent cannot attach to itself").
        var t = LiveTable.Create(
            new Seat(Hand: ["Karn, the Great Creator"], Battlefield: ["Bonesplitter", "Memnite", .. Of("Wastes", 5)]), new Seat());
        var karn = (Planeswalker)t.In(t.Alice, ZoneType.Hand, "Karn, the Great Creator");
        var splitter = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Bonesplitter");
        var equip = splitter.EffectiveAbilities.OfType<IActivatedAbility>().First(a => a is not IManaAbility);
        t.PreferTargets.Add(splitter.InstanceId);
        var seen = await Through(t, t.InMain(() => LiveTable.Cast(karn), () => Loyalty(karn, 1)),
            p => (splitter.IsEffectivelyCreature(), p.LegalActions!.ActivatableAbilities.Any(a => a.PermanentInstanceId == splitter.InstanceId && a.AbilityId == equip.Id)));
        t.Problems.Should().BeEmpty();
        seen[(2, true)].Should().Be((true, false), "an animated Equipment's equip ability is not offered");
    }
}
