using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #5274 — a triggered ability a card factory builds reads "you" off the
/// ability as it triggers and resolves (CR 109.5, 603.3a), never off the player
/// the factory built it for. The control change is Sower of Temptation's. These
/// are the trigger conditions and effects of factories A to L.
/// </summary>
public sealed class FactoryTriggersFollowControlAToLInAGameTests
{
    private static readonly string[] FourIslands = ["Island", "Island", "Island", "Island"];

    private static bool HasPriority(PromptDto p) => p.ExpectedKinds.Contains(nameof(PassPriorityCommand));

    /// <summary>Anointer Priest: "Whenever a creature token you control enters,
    /// you gain 1 life." Its condition read the owner. Bob takes Alice's priest and
    /// makes two Soldier tokens: the two life are Bob's.</summary>
    [Fact]
    public async Task AFactoryBuiltCondition_OfAStolenCreature_AsksTheThief()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Anointer Priest"]),
            new Seat(Hand: ["Sower of Temptation", "Raise the Alarm"], Battlefield: [.. FourIslands, "Plains", "Plains"]));
        var priest = t.In(t.Alice, ZoneType.Battlefield, "Anointer Priest");
        var sower = t.In(t.Bob, ZoneType.Hand, "Sower of Temptation");
        var alarm = t.In(t.Bob, ZoneType.Hand, "Raise the Alarm");
        bool stolen = false, tokens = false;
        GameCommand? Bob(PromptDto p)
        {
            if (t.AliceTurn || !t.IsMain || t.StackCount > 0 || !HasPriority(p)) return null;
            if (!stolen)
            {
                stolen = true;
                t.PreferTargets.Add(priest.InstanceId);
                return LiveTable.Cast(sower);
            }
            if (tokens || !ReferenceEquals(priest.Controller, t.Bob)) return null;
            tokens = true;
            return LiveTable.Cast(alarm);
        }
        var aliceLife = t.Alice.LifeTotal;
        var bobLife = t.Bob.LifeTotal;

        await t.RunAsync(_ => null, Bob, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        priest.Controller.Should().BeSameAs(t.Bob);
        (t.Bob.LifeTotal - bobLife).Should().Be(2, "two tokens entered under the thief, who gains 1 for each");
        t.Alice.LifeTotal.Should().Be(aliceLife, "the owner does not");
    }

    /// <summary>Archmage of Runes: "Whenever you cast an instant or sorcery
    /// spell, draw a card." Bob takes Alice's Archmage and casts Opt: the extra
    /// card is Bob's.</summary>
    [Fact]
    public async Task AFactoryBuiltCastTrigger_OfAStolenCreature_DrawsForTheThief()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Archmage of Runes"]),
            new Seat(Hand: ["Sower of Temptation", "Opt"], Battlefield: [.. FourIslands, "Island"]));
        var archmage = t.In(t.Alice, ZoneType.Battlefield, "Archmage of Runes");
        var sower = t.In(t.Bob, ZoneType.Hand, "Sower of Temptation");
        var opt = t.In(t.Bob, ZoneType.Hand, "Opt");
        bool stolen = false, cast = false;
        GameCommand? Bob(PromptDto p)
        {
            if (t.AliceTurn || !t.IsMain || t.StackCount > 0 || !HasPriority(p)) return null;
            if (!stolen)
            {
                stolen = true;
                t.PreferTargets.Add(archmage.InstanceId);
                return LiveTable.Cast(sower);
            }
            if (cast || !ReferenceEquals(archmage.Controller, t.Bob)) return null;
            cast = true;
            return LiveTable.Cast(opt);
        }
        var aliceLibrary = t.Alice.Zones.Library.GetCards().Count();
        var bobLibrary = t.Bob.Zones.Library.GetCards().Count();

        await t.RunAsync(_ => null, Bob, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        (bobLibrary - t.Bob.Zones.Library.GetCards().Count()).Should().BeGreaterThanOrEqualTo(3, "the turn's draw, Opt's draw and Archmage's draw are Bob's");
        (aliceLibrary - t.Alice.Zones.Library.GetCards().Count()).Should().BeLessThan(2, "the owner draws for none of them");
    }
}
