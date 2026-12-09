using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #5274 — the triggered abilities of the card factories M to Z (enters, cast,
/// ...) read "you" off the ability as it triggers and resolves (CR 109.5,
/// 603.3a), not the player the factory built the card for (its owner). Each
/// test is one idiom, in a real game through <see cref="GameFacade"/>.
/// </summary>
public sealed class FactoryTriggersFollowControlMToZInAGameTests
{
    private static readonly string[] FourIslands = ["Island", "Island", "Island", "Island"];

    private static bool HasPriority(PromptDto p) => p.ExpectedKinds.Contains(nameof(PassPriorityCommand));

    /// <summary>A cast trigger's condition ("whenever you cast a noncreature
    /// spell") asks who controls the permanent now. Bob takes Alice's Monastery
    /// Mentor with Sower of Temptation, then casts Lightning Bolt: the Monk
    /// token is Bob's, and Alice's own casts no longer make one.</summary>
    [Fact]
    public async Task ACastCondition_OfAStolenMonasteryMentor_AsksTheThief()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Monastery Mentor"]),
            new Seat(Hand: ["Sower of Temptation", "Lightning Bolt"], Battlefield: [.. FourIslands, "Mountain"]));
        var mentor = t.In(t.Alice, ZoneType.Battlefield, "Monastery Mentor");
        var sower = t.In(t.Bob, ZoneType.Hand, "Sower of Temptation");
        var bolt = t.In(t.Bob, ZoneType.Hand, "Lightning Bolt");
        bool cast = false, bolted = false;
        GameCommand? Bob(PromptDto p)
        {
            if (t.AliceTurn || !t.IsMain || t.StackCount > 0 || !HasPriority(p)) return null;
            if (!cast)
            {
                cast = true;
                t.PreferTargets.Add(mentor.InstanceId);
                return LiveTable.Cast(sower);
            }
            if (bolted || !ReferenceEquals(mentor.Controller, t.Bob)) return null;
            bolted = true;
            t.PreferTargets.Clear();
            return LiveTable.Cast(bolt);
        }

        await t.RunAsync(_ => null, Bob, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        bolted.Should().BeTrue();
        t.Bob.Zones.Battlefield.GetCards().Where(c => c.Name == "Monk").Should().ContainSingle("Bob cast the spell, so the trigger is his");
        t.Alice.Zones.Battlefield.GetCards().Where(c => c.Name == "Monk").Should().BeEmpty();
    }

    /// <summary>The other side of the same condition: "you cast" is not the
    /// owner's. Bob takes Alice's Murmuring Mystic with Sower of Temptation;
    /// Alice then casts Lightning Bolt. It is not a spell Bob cast, so no
    /// Bird Illusion is made (for either player).</summary>
    [Fact]
    public async Task ACastCondition_OfAStolenMurmuringMystic_IgnoresTheOwnersSpells()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Murmuring Mystic", "Mountain"]),
            new Seat(Hand: ["Sower of Temptation"], Battlefield: FourIslands));
        var mystic = t.In(t.Alice, ZoneType.Battlefield, "Murmuring Mystic");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var sower = t.In(t.Bob, ZoneType.Hand, "Sower of Temptation");
        bool cast = false, bolted = false;
        GameCommand? Bob(PromptDto p)
        {
            if (cast || t.AliceTurn || !t.IsMain || t.StackCount > 0 || !HasPriority(p)) return null;
            cast = true;
            t.PreferTargets.Add(mystic.InstanceId);
            return LiveTable.Cast(sower);
        }
        GameCommand? Alice(PromptDto p)
        {
            if (bolted || t.StackCount > 0 || !HasPriority(p) || !ReferenceEquals(mystic.Controller, t.Bob)) return null;
            bolted = true;
            t.PreferTargets.Clear();
            return LiveTable.Cast(bolt);
        }

        await t.RunAsync(Alice, Bob, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        bolted.Should().BeTrue();
        t.Bob.Zones.Battlefield.GetCards().Where(c => c.Name == "Bird Illusion").Should().BeEmpty("Alice cast the spell, not the thief");
        t.Alice.Zones.Battlefield.GetCards().Where(c => c.Name == "Bird Illusion").Should().BeEmpty();
    }
}
