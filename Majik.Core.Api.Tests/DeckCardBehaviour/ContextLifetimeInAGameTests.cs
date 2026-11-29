using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3654 stage 1 — what a context-built card registers lasts only while the
/// card is on the battlefield (CR 113.6, 611.3a). Real games through
/// <see cref="GameFacade"/>, deck-built cards.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class ContextLifetimeInAGameTests
{
    private static readonly string[] None = Array.Empty<string>();

    [Fact]
    public async Task Teferi_LeavesTheBattlefield_OpponentCastsAtInstantSpeedAgain()
    {
        // "Each opponent can cast spells only any time they could cast a
        // sorcery." (CR 307.1, 117.1a). Bob bolts Teferi twice in his main
        // phase (sorcery timing, still allowed); Teferi dies (CR 704.5i).
        // On Alice's next turn Bob's third Bolt is castable again.
        var t = LiveTable.Create(
            new Seat(new[] { "Teferi, Time Raveler" }, new[] { "Plains", "Island", "Plains" }, None, None),
            new Seat(new[] { "Lightning Bolt", "Lightning Bolt", "Lightning Bolt" }, new[] { "Mountain", "Mountain", "Mountain" }, None, None));
        var teferi = t.In(t.Alice, ZoneType.Hand, "Teferi, Time Raveler");
        var bolts = t.Bob.Zones.Hand.GetCards().Where(c => c.Name == "Lightning Bolt").ToList();
        var whileTeferi = new List<bool>();
        var afterTeferi = new List<bool>();

        await t.RunAsync(
            t.InMain(() => LiveTable.Cast(teferi)),
            p =>
            {
                var castable = p.LegalActions?.CastableCardIds ?? Array.Empty<Guid>();
                var boltCastable = bolts.Any(b => b.Zone == ZoneType.Hand && castable.Contains(b.InstanceId));
                if (t.AliceTurn)
                {
                    (teferi.Zone == ZoneType.Battlefield ? whileTeferi : afterTeferi).Add(boltCastable);
                    return null;
                }
                if (t.IsMain && t.StackCount == 0 && teferi.Zone == ZoneType.Battlefield
                    && bolts.FirstOrDefault(b => b.Zone == ZoneType.Hand && castable.Contains(b.InstanceId)) is { } bolt)
                {
                    t.PreferTargets.Insert(0, teferi.InstanceId);
                    return LiveTable.Cast(bolt);
                }
                return null;
            },
            maxTurns: 3);

        teferi.Zone.Should().Be(ZoneType.Graveyard, "two Bolts deal 6 to a 4-loyalty Teferi");
        whileTeferi.Should().Contain(false, "while Teferi is out, Bob cannot cast Bolt on Alice's turn");
        afterTeferi.Should().NotBeEmpty("Bob gets priority on Alice's third turn");
        afterTeferi.Should().Contain(true, "once Teferi has left, Bob can cast Bolt at instant speed again");
        t.Problems.Should().BeEmpty();
    }

    [Fact]
    public async Task Teferi_DiesInCombat_OpponentCastsAtInstantSpeedAgain()
    {
        // Bob attacks Teferi with a 6/4 (CR 506.3, 510.1c); combat damage
        // removes Teferi's loyalty and he dies (CR 704.5i).
        var t = LiveTable.Create(
            new Seat(new[] { "Teferi, Time Raveler" }, new[] { "Plains", "Island", "Plains" }, None, None),
            new Seat(new[] { "Lightning Bolt" }, new[] { "Mountain", "Craw Wurm" }, None, None));
        var teferi = t.In(t.Alice, ZoneType.Hand, "Teferi, Time Raveler");
        var wurm = t.In(t.Bob, ZoneType.Battlefield, "Craw Wurm");
        var bolt = t.In(t.Bob, ZoneType.Hand, "Lightning Bolt");
        t.BobAttacks.Add((wurm.InstanceId, () => teferi.InstanceId));
        var whileTeferi = new List<bool>();
        var afterTeferi = new List<bool>();

        await t.RunAsync(
            t.InMain(() => LiveTable.Cast(teferi)),
            p =>
            {
                if (!t.AliceTurn) return null;
                var castable = (p.LegalActions?.CastableCardIds ?? Array.Empty<Guid>()).Contains(bolt.InstanceId);
                (teferi.Zone == ZoneType.Battlefield ? whileTeferi : afterTeferi).Add(castable);
                return null;
            },
            maxTurns: 3);

        teferi.Zone.Should().Be(ZoneType.Graveyard, "the Wurm deals 6 combat damage to a 4-loyalty Teferi");
        whileTeferi.Should().Contain(false);
        afterTeferi.Should().NotBeEmpty();
        afterTeferi.Should().Contain(true, "once Teferi has died, Bob can cast Bolt at instant speed again");
        t.Problems.Should().BeEmpty();
    }

    [Fact]
    public async Task Control_NoTeferi_BobIsOfferedBolt_AtEveryStepOfAlicesTurnWhereHeHasPriority()
    {
        // CR 117.1a / 307.1 — an instant may be cast whenever its controller
        // has priority. With no Teferi, Bob (an untapped Mountain, Bolt in
        // hand) is offered Bolt at every priority prompt on Alice's turns.
        var t = LiveTable.Create(
            new Seat(Hand: None, Battlefield: new[] { "Plains" }),
            new Seat(new[] { "Lightning Bolt" }, new[] { "Mountain" }, None, None));
        var bolt = t.In(t.Bob, ZoneType.Hand, "Lightning Bolt");
        var offered = new List<(StepStateType Step, bool Castable)>();

        await t.RunAsync(_ => null, p =>
        {
            if (t.AliceTurn)
                offered.Add((t.Facade.CurrentPhase, (p.LegalActions?.CastableCardIds ?? Array.Empty<Guid>()).Contains(bolt.InstanceId)));
            return null;
        }, maxTurns: 3);

        offered.Should().NotBeEmpty();
        offered.Select(o => o.Step).Distinct().Should().Contain(new[] { StepStateType.Upkeep, StepStateType.PreCombatMain, StepStateType.End });
        offered.Should().OnlyContain(o => o.Castable, "Bob holds priority with Bolt castable at every step of Alice's turn");
        t.Problems.Should().BeEmpty();
    }}
