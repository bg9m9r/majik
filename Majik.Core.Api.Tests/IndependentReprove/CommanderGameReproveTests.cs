using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.IndependentReprove;

/// <summary>
/// Probe of a Commander game at three seats (Majik-Gaming/majik#4771), played
/// through the wire only (<see cref="WireTable"/>): every seat reads the game
/// from its own snapshot and prompts and acts by commands. Expectations are
/// formed from the Comprehensive Rules (2025-11-14), CR 903, and the cards'
/// Oracle text, not from the engine's own tests.
/// <para>
/// The line of the item is: cast the commander, it dies and returns, cast it
/// again with the tax, lose to 21 commander damage. Casting from the command
/// zone (CR 903.8) is Majik-Gaming/majik#4769 and is not built, so the game
/// played here casts the commander from its owner's hand, and the two casts
/// from the command zone are the skipped probe at the end.
/// </para>
/// </summary>
public class CommanderGameReproveTests
{
    // Griselbrand: 7/7, "Flying, lifelink". Three unblocked attacks are 21.
    private const string Griselbrand = "Griselbrand";

    // Isamaru, Hound of Konda: {W} 2/2 legendary creature, no text.
    private const string Isamaru = "Isamaru, Hound of Konda";

    private const string Ragavan = "Ragavan, Nimble Pilferer";

    private static void NoProblems(WireTable t) =>
        Assert.True(t.Problems.Count == 0, "problems: " + string.Join(" | ", t.Problems));

    private static CastSpellCommand Cast(Guid card, string? option = null) =>
        new(card, Array.Empty<Guid>(), null, null, option);

    // CR 903.9a / 704.6d: a commander put into a graveyard may be put into the
    // command zone by its owner, the next time state-based actions are checked.
    // CR 903.10a / 704.6c: a player dealt 21 or more combat damage by the same
    // commander loses. CR 903.8: only a cast from the command zone is taxed.
    // Doom Blade: "Destroy target nonblack creature."
    [Fact]
    public async Task ThreeSeats_ACommanderIsCast_DiesAndReturns_AndAPlayerLosesTo21CommanderDamage()
    {
        const int attacker = 0, victim = 1, caster = 2;
        using var t = WireTable.Commander(
            new WireSeat(Griselbrand, CommanderStarts: ZoneType.Battlefield),
            new WireSeat(Ragavan, Hand: ["Doom Blade"], Battlefield: ["Swamp", "Swamp"]),
            new WireSeat(Isamaru, CommanderStarts: ZoneType.Hand, Battlefield: ["Plains"]));

        var griselbrand = t.State(attacker).Players[attacker].Commanders!.Single().CardId;
        var ragavan = t.State(attacker).Players[victim].Commanders!.Single().CardId;
        var isamaru = t.State(attacker).Players[caster].Commanders!.Single().CardId;
        var doomBlade = t.State(victim).Players[victim].Hand.Cards.Single(c => c.Name == "Doom Blade").InstanceId;
        // A commander in a hand: its owner sees it marked, the other seats see a hidden card.
        t.State(caster).Players[caster].Hand.Cards.Should().ContainSingle(c => c.InstanceId == isamaru && c.IsCommander);
        t.State(attacker).Players[caster].Hand.Cards.Should().OnlyContain(c => c.InstanceId == Guid.Empty && !c.IsCommander);
        t.PreferTargets.Add(isamaru);

        bool cast = false, destroyed = false;
        bool? markedOnTheStack = null, markedOnTheBattlefield = null;
        var asked = new List<(int Seat, PromptDto Prompt)>();
        var damageSeen = new List<(int Damage, bool Lost)>();
        IReadOnlyList<Guid>? defendersOffered = null;

        t.Act = (seat, prompt) =>
        {
            var state = t.State(seat);
            var legal = prompt.LegalActions!;
            if (seat == victim)
            {
                var me = state.Players[victim];
                damageSeen.Add((me.CommanderDamage!.Single(d => d.CommanderId == griselbrand).Damage, me.HasLost));
            }
            if (state.Stack.LastOrDefault()?.Card is { } spell && spell.InstanceId == isamaru)
                markedOnTheStack = (markedOnTheStack ?? true) && spell.IsCommander;

            if (seat == caster && !cast && legal.CastableCardIds.Contains(isamaru))
            {
                cast = true;
                return Cast(isamaru);
            }
            if (seat == victim && !destroyed && state.Stack.Count == 0 && legal.CastableCardIds.Contains(doomBlade)
                && state.Players[caster].Battlefield.Cards.SingleOrDefault(c => c.InstanceId == isamaru) is { } onTheBattlefield)
            {
                destroyed = true;
                markedOnTheBattlefield = onTheBattlefield.IsCommander;
                return Cast(doomBlade);
            }
            return null;
        };
        t.YesNo = (seat, prompt) =>
        {
            asked.Add((seat, prompt));
            return true;
        };
        t.Attack = (seat, prompt) =>
        {
            if (seat != attacker) return null;
            defendersOffered = prompt.AttackOptions!.Single(o => o.AttackerId == griselbrand).DefenderIds;
            return [new AttackerDeclarationDto(griselbrand, t.Ids[victim])];
        };

        // Turns 1, 4 and 7 are the attacker's; turn 3 is the caster's.
        await t.RunAsync(maxTurns: 7);

        NoProblems(t);
        cast.Should().BeTrue("the commander was castable from its owner's hand in their main phase");
        destroyed.Should().BeTrue("Doom Blade was castable on the white commander");
        markedOnTheStack.Should().BeTrue("a commander spell is a commander (CR 903.3)");
        markedOnTheBattlefield.Should().BeTrue();
        defendersOffered.Should().BeEquivalentTo([t.Ids[victim], t.Ids[caster]], "each opponent may be attacked (CR 802.2)");

        // CR 903.9a — the owner, and nobody else, was asked once, by name.
        var question = asked.Should().ContainSingle().Subject;
        question.Seat.Should().Be(caster, "the commander's owner is asked");
        question.Prompt.PlayerId.Should().Be(t.Ids[caster]);
        question.Prompt.ExpectedKinds.Should().Equal(nameof(ChooseYesNoCommand));
        question.Prompt.YesNoView!.SourceCardName.Should().Be(Isamaru);
        question.Prompt.YesNoView.Question.Should().Contain(Isamaru).And.Contain("command zone").And.Contain("graveyard");

        // CR 903.10a — 7, then 14, then 21: no loss before the third hit.
        damageSeen.Where(d => !d.Lost).Select(d => d.Damage).Distinct().Should().Equal(0, 7, 14);

        for (var viewer = 0; viewer < 3; viewer++)
        {
            var state = t.State(viewer);
            state.Format.Should().Be("Commander");
            state.LethalCommanderDamage.Should().Be(21);

            // The commander is back in its owner's command zone, face up and public.
            var owner = state.Players[caster];
            owner.Command!.Cards.Should().ContainSingle()
                .Which.Should().BeEquivalentTo(new { InstanceId = isamaru, Name = Isamaru, IsCommander = true, Zone = "Command" });
            owner.Graveyard.Cards.Should().NotContain(c => c.InstanceId == isamaru);
            // CR 903.8 — it was cast from the hand, so no cast from the command zone is counted.
            owner.Commanders.Should().ContainSingle().Which.Should().BeEquivalentTo(
                new { CardId = isamaru, Name = Isamaru, CastsFromCommandZone = 0, CommandZoneCastTax = "{0}" });

            // CR 704.6c — 21 combat damage from one commander, with life to spare.
            var loser = state.Players[victim];
            loser.CommanderDamage.Should().Equal(
                new CommanderDamageDto(griselbrand, 21), new CommanderDamageDto(ragavan, 0), new CommanderDamageDto(isamaru, 0));
            loser.HasLost.Should().BeTrue();
            loser.Life.Should().Be(19, "40 life (CR 903.7) less 21: the loss is the commander damage, not the life total");
            state.Players[attacker].HasLost.Should().BeFalse();
            state.Players[caster].HasLost.Should().BeFalse();
            state.Players[attacker].CommanderDamage.Should().OnlyContain(d => d.Damage == 0);
            state.Players[caster].CommanderDamage.Should().OnlyContain(d => d.Damage == 0);
        }
    }

    // CR 903.9b: if a commander would be put into its owner's hand from
    // anywhere, its owner may put it into the command zone instead. A "may":
    // the owner can leave it. Unsummon: "Return target creature to its owner's hand."
    [Fact]
    public async Task ThreeSeats_ACommanderReturnedToHand_ItsOwnerIsAsked_AndMayLetItGoToTheHand()
    {
        const int active = 0, owner = 1, bouncer = 2;
        using var t = WireTable.Commander(
            new WireSeat(Griselbrand),
            new WireSeat(Isamaru, CommanderStarts: ZoneType.Battlefield),
            new WireSeat(Ragavan, Hand: ["Unsummon"], Battlefield: ["Island"]));

        var isamaru = t.State(active).Players[owner].Commanders!.Single().CardId;
        var unsummon = t.State(bouncer).Players[bouncer].Hand.Cards.Single(c => c.Name == "Unsummon").InstanceId;
        t.PreferTargets.Add(isamaru);

        var bounced = false;
        var asked = new List<(int Seat, PromptDto Prompt)>();
        t.Act = (seat, prompt) =>
        {
            if (seat != bouncer || bounced || t.State(seat).Stack.Count > 0
                || !prompt.LegalActions!.CastableCardIds.Contains(unsummon)) return null;
            bounced = true;
            return Cast(unsummon);
        };
        t.YesNo = (seat, prompt) =>
        {
            asked.Add((seat, prompt));
            return false;
        };

        await t.RunAsync(maxTurns: 1);

        NoProblems(t);
        bounced.Should().BeTrue();
        var question = asked.Should().ContainSingle().Subject;
        question.Seat.Should().Be(owner, "the owner is asked, on another player's turn and for another player's spell");
        question.Prompt.YesNoView!.SourceCardName.Should().Be(Isamaru);
        question.Prompt.YesNoView.Question.Should().Contain(Isamaru).And.Contain("command zone").And.Contain("hand");

        // The owner said no: the card is in their hand, which only they see.
        var own = t.State(owner).Players[owner];
        own.Hand.Cards.Should().Contain(c => c.InstanceId == isamaru && c.IsCommander);
        own.Command!.Cards.Should().BeEmpty();
        foreach (var other in new[] { active, bouncer })
        {
            var seen = t.State(other).Players[owner];
            seen.Hand.Cards.Should().OnlyContain(c => c.InstanceId == Guid.Empty && !c.IsCommander);
            seen.Command!.Cards.Should().BeEmpty();
            // It is still that player's commander, by name, while the card is hidden.
            seen.Commanders.Should().ContainSingle().Which.Should().BeEquivalentTo(new { CardId = isamaru, Name = Isamaru });
        }
    }

    // CR 903.8: a player may cast a commander they own from the command zone;
    // it costs {2} more for each previous time they cast it from there this
    // game. The cast option names the zone and carries the total cost.
    [Fact(Skip = "Majik-Gaming/majik#4769: casting a commander from the command zone with the tax (CR 903.8) is not built; it waits for structural steps 7.2 and 7.6.")]
    public async Task ThreeSeats_ACommanderIsCastFromTheCommandZone_AndAgainForTwoMore()
    {
        const int owner = 0, opponent = 1;
        using var t = WireTable.Commander(
            new WireSeat(Isamaru, Battlefield: ["Plains", "Plains", "Plains", "Plains"]),
            new WireSeat(Ragavan, Hand: ["Doom Blade"], Battlefield: ["Swamp", "Swamp"]),
            new WireSeat(Griselbrand));

        var isamaru = t.State(owner).Players[owner].Commanders!.Single().CardId;
        var doomBlade = t.State(opponent).Players[opponent].Hand.Cards.Single(c => c.Name == "Doom Blade").InstanceId;
        t.PreferTargets.Add(isamaru);

        var offers = new List<CastOptionDto>();
        var destroyed = false;
        t.Act = (seat, prompt) =>
        {
            var state = t.State(seat);
            var legal = prompt.LegalActions!;
            if (seat == owner && offers.Count < 2 && state.Stack.Count == 0
                && legal.CastOptions?.FirstOrDefault(o => o.CardInstanceId == isamaru) is { } option)
            {
                offers.Add(option);
                return Cast(isamaru, option.Id);
            }
            if (seat == opponent && !destroyed && state.Stack.Count == 0 && legal.CastableCardIds.Contains(doomBlade)
                && state.Players[owner].Battlefield.Cards.Any(c => c.InstanceId == isamaru))
            {
                destroyed = true;
                return Cast(doomBlade);
            }
            return null;
        };
        t.YesNo = (_, _) => true;

        await t.RunAsync(maxTurns: 1);

        NoProblems(t);
        offers.Select(o => (o.Zone, o.ManaCost)).Should().Equal(("Command", "{W}"), ("Command", "{2}{W}"));
        for (var viewer = 0; viewer < 3; viewer++)
        {
            var state = t.State(viewer);
            state.Players[owner].Battlefield.Cards.Should().Contain(c => c.InstanceId == isamaru && c.IsCommander);
            state.Players[owner].Commanders.Should().ContainSingle().Which.Should().BeEquivalentTo(
                new { CastsFromCommandZone = 2, CommandZoneCastTax = "{4}" });
        }
    }
}
