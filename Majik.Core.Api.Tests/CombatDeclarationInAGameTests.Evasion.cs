using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #3709 — evasion abilities in block legality, in a real game with a remote
/// defending seat: a blocker without the matching quality is refused (and is
/// not offered the pair in <see cref="PromptDto.BlockOptions"/>), one with it
/// is accepted.
/// </summary>
public partial class CombatDeclarationInAGameTests
{
    private static Func<LiveTable, IReadOnlyList<BlockerDeclarationDto>> Block(string blocker, string attacker) =>
        tb => new[] { new BlockerDeclarationDto(Id(tb, tb.Bob, blocker), Id(tb, tb.Alice, attacker)) };

    private static Task<(LiveTable Table, Run Run)> BlockedBy(string attacker, string blocker, params string[] bobAlsoHas) =>
        BlockedBy(attacker, blocker, null, bobAlsoHas);

    private static async Task<(LiveTable Table, Run Run)> BlockedBy(string attacker, string blocker, Action<LiveTable>? setup, params string[] bobAlsoHas)
    {
        return await Play(
            new Seat(Battlefield: [attacker]),
            new Seat(Battlefield: [blocker, .. bobAlsoHas]),
            aliceAttack: tb => Attack(tb, attacker), aliceFallback: null,
            bobBlock: Block(blocker, attacker),
            bobFallback: _ => Array.Empty<BlockerDeclarationDto>(),
            setup: setup);
    }

    /// <summary>No implemented card has the keyword: the test gives it to the
    /// deck-built creature, as an effect would.</summary>
    private static Action<LiveTable> Give(string keyword, string to, bool bob = false) => t =>
    {
        var owner = bob ? t.Bob : t.Alice;
        var c = (Permanent)t.In(owner, ZoneType.Battlefield, to);
        c.AddAbility(new KeywordAbility(keyword, c, owner));
    };

    private static Action<LiveTable> Protect(string quality, string to) => t =>
        ((Permanent)t.In(t.Alice, ZoneType.Battlefield, to)).AddAbility(new ProtectionAbility(quality));

    private static void Refused(LiveTable t, Run run, string blocker, string attacker, string why)
    {
        run.Problems.Should().BeEmpty();
        run.Refusals.Should().ContainSingle($"{blocker} can't block {attacker}: {why}")
            .Which.Should().Contain("Illegal block");
        run.BlockPrompt!.BlockOptions!.Where(o => o.BlockerId == Id(t, t.Bob, blocker))
            .SelectMany(o => o.AttackerIds).Should().NotContain(Id(t, t.Alice, attacker),
                "the prompt does not offer an illegal pair");
    }

    private static void Accepted(LiveTable t, Run run, string blocker, string attacker)
    {
        run.Problems.Should().BeEmpty();
        run.Refusals.Should().BeEmpty($"{blocker} may block {attacker}");
        // The block happened, so either creature may have died: the board had
        // one possible blocker and one attacker.
        run.BlockPrompt!.BlockOptions.Should().ContainSingle().Which.AttackerIds.Should().ContainSingle();
    }

    [Fact]
    public async Task Shadow_ACreatureWithoutShadowCannotBlockIt()
    {
        var (t, run) = await BlockedBy("Dauthi Voidwalker", "Grizzly Bears");
        Refused(t, run, "Grizzly Bears", "Dauthi Voidwalker", "shadow (CR 702.28b)");
        t.Bob.LifeTotal.Should().Be(17, "Dauthi Voidwalker (3) is unblocked");
    }

    [Fact]
    public async Task Fear_AGreenNonartifactCreatureCannotBlockIt()
    {
        var (t, run) = await BlockedBy("Razortooth Rats", "Grizzly Bears");
        Refused(t, run, "Grizzly Bears", "Razortooth Rats", "fear (CR 702.36b)");
        t.Bob.LifeTotal.Should().Be(18, "Razortooth Rats (2) is unblocked");
    }

    [Fact]
    public async Task Fear_AnArtifactCreatureCanBlockIt()
    {
        var (t, run) = await BlockedBy("Razortooth Rats", "Ornithopter");
        Accepted(t, run, "Ornithopter", "Razortooth Rats");
        t.Bob.LifeTotal.Should().Be(20);
    }

    [Fact]
    public async Task Islandwalk_CannotBeBlockedWhileTheDefenderControlsAnIsland()
    {
        var (t, run) = await BlockedBy("River Boa", "Grizzly Bears", "Island");
        Refused(t, run, "Grizzly Bears", "River Boa", "islandwalk (CR 702.14c)");
        t.Bob.LifeTotal.Should().Be(18, "River Boa (2) is unblocked");
    }

    /// <summary>Alice casts Blood Moon, or plays Urborg, in her first main
    /// phase, then attacks with <paramref name="attacker"/>; Bob blocks with
    /// Grizzly Bears.</summary>
    private static Task<(LiveTable Table, Run Run)> LandwalkAfter(
        string attacker, string[] aliceHand, string[] aliceLands, string[] bobLands, Action<LiveTable>? setup = null) =>
        Play(
            new Seat(Hand: aliceHand, Battlefield: [attacker, .. aliceLands]),
            new Seat(Battlefield: ["Grizzly Bears", .. bobLands]),
            aliceAttack: tb => Attack(tb, attacker), aliceFallback: null,
            bobBlock: Block("Grizzly Bears", attacker),
            bobFallback: _ => Array.Empty<BlockerDeclarationDto>(),
            setup: setup,
            beforeCombat: tb => new Queue<GameCommand>(aliceHand.Select(n =>
            {
                var card = tb.In(tb.Alice, ZoneType.Hand, n);
                return card.HasType(Majik.Core.Cards.Types.CardType.Land)
                    ? (GameCommand)new PlayLandCommand(card.InstanceId)
                    : LiveTable.Cast(card);
            })));

    /// <summary>CR 305.7, 613.1d: under Blood Moon a nonbasic land is a
    /// Mountain only, so Bob's Steam Vents is no Island and River Boa can be
    /// blocked.</summary>
    [Fact]
    public async Task Islandwalk_UnderBloodMoon_ASteamVentsIsNoIsland_SoTheBlockIsAccepted()
    {
        var (t, run) = await LandwalkAfter("River Boa",
            aliceHand: ["Blood Moon"], aliceLands: ["Mountain", "Mountain", "Mountain"], bobLands: ["Steam Vents"]);
        t.In(t.Alice, ZoneType.Battlefield, "Blood Moon").Should().NotBeNull("Alice cast it before combat");
        Accepted(t, run, "Grizzly Bears", "River Boa");
    }

    /// <summary>CR 305.7: under Blood Moon Bob's Watery Grave is a Mountain,
    /// so a mountainwalker can't be blocked.</summary>
    [Fact]
    public async Task Mountainwalk_UnderBloodMoon_AWateryGraveIsAMountain_SoTheBlockIsRefused()
    {
        var (t, run) = await LandwalkAfter("Trained Armodon",
            aliceHand: ["Blood Moon"], aliceLands: ["Mountain", "Mountain", "Mountain"], bobLands: ["Watery Grave"],
            setup: Give("Mountainwalk", "Trained Armodon"));
        t.In(t.Alice, ZoneType.Battlefield, "Blood Moon").Should().NotBeNull("Alice cast it before combat");
        Refused(t, run, "Grizzly Bears", "Trained Armodon", "mountainwalk (CR 702.14c)");
    }

    /// <summary>Urborg, Tomb of Yawgmoth: "Each land is a Swamp in addition
    /// to its other land types." Alice plays it, so Bob's Plains is a Swamp
    /// and a swampwalker can't be blocked.</summary>
    [Fact]
    public async Task Swampwalk_AfterTheAttackersControllerPlaysUrborg_APlainsIsASwamp_SoTheBlockIsRefused()
    {
        var (t, run) = await LandwalkAfter("Trained Armodon",
            aliceHand: ["Urborg, Tomb of Yawgmoth"], aliceLands: [], bobLands: ["Plains"],
            setup: Give("Swampwalk", "Trained Armodon"));
        t.In(t.Alice, ZoneType.Battlefield, "Urborg, Tomb of Yawgmoth").Should().NotBeNull("Alice played it before combat");
        Refused(t, run, "Grizzly Bears", "Trained Armodon", "swampwalk (CR 702.14c)");
    }

    [Fact]
    public async Task Islandwalk_CanBeBlockedWhenTheDefenderControlsNoIsland()
    {
        var (t, run) = await BlockedBy("River Boa", "Grizzly Bears");
        Accepted(t, run, "Grizzly Bears", "River Boa");
    }

    [Fact]
    public async Task Shadow_ACreatureWithShadowCannotBlockOneWithout()
    {
        var (t, run) = await BlockedBy("Grizzly Bears", "Dauthi Voidwalker");
        Refused(t, run, "Dauthi Voidwalker", "Grizzly Bears", "shadow (CR 702.28b)");
        t.Bob.LifeTotal.Should().Be(18, "Grizzly Bears (2) is unblocked");
    }

    [Fact]
    public async Task Intimidate_AGreenCreatureCannotBlockABlackOne()
    {
        var (t, run) = await BlockedBy("Razortooth Rats", "Grizzly Bears", Give("Intimidate", "Razortooth Rats"));
        Refused(t, run, "Grizzly Bears", "Razortooth Rats", "intimidate (CR 702.13b)");
    }

    [Fact]
    public async Task Intimidate_ACreatureSharingAColourCanBlockIt()
    {
        var (t, run) = await BlockedBy("Grizzly Bears", "Centaur Courser", Give("Intimidate", "Grizzly Bears"));
        Accepted(t, run, "Centaur Courser", "Grizzly Bears");
    }

    [Fact]
    public async Task Skulk_ACreatureWithGreaterPowerCannotBlockIt()
    {
        var (t, run) = await BlockedBy("Grizzly Bears", "Centaur Courser", Give("Skulk", "Grizzly Bears"));
        Refused(t, run, "Centaur Courser", "Grizzly Bears", "skulk (CR 702.118b): power 3 against 2");
    }

    [Fact]
    public async Task Skulk_ACreatureWithEqualPowerCanBlockIt()
    {
        var (t, run) = await BlockedBy("Grizzly Bears", "Grizzly Bears", Give("Skulk", "Grizzly Bears"));
        Accepted(t, run, "Grizzly Bears", "Grizzly Bears");
    }

    [Fact]
    public async Task Horsemanship_ACreatureWithoutItCannotBlockIt()
    {
        var (t, run) = await BlockedBy("Grizzly Bears", "Centaur Courser", Give("Horsemanship", "Grizzly Bears"));
        Refused(t, run, "Centaur Courser", "Grizzly Bears", "horsemanship (CR 702.31b)");
    }

    [Fact]
    public async Task Horsemanship_ACreatureWithItCanBlockOneWithout()
    {
        var (t, run) = await BlockedBy("Grizzly Bears", "Centaur Courser", Give("Horsemanship", "Centaur Courser", bob: true));
        Accepted(t, run, "Centaur Courser", "Grizzly Bears");
    }

    [Fact]
    public async Task ProtectionFromCreatures_NoCreatureCanBlockIt()
    {
        var (t, run) = await BlockedBy("Grizzly Bears", "Ornithopter", Protect("creatures", "Grizzly Bears"));
        Refused(t, run, "Ornithopter", "Grizzly Bears", "protection from creatures (CR 702.16f)");
    }

    [Fact]
    public async Task ProtectionFromArtifacts_AnArtifactCreatureCannotBlockIt()
    {
        var (t, run) = await BlockedBy("Grizzly Bears", "Ornithopter", Protect("artifacts", "Grizzly Bears"));
        Refused(t, run, "Ornithopter", "Grizzly Bears", "protection from artifacts (CR 702.16f)");
    }

    [Fact]
    public async Task ProtectionFromEverything_EvenAColourlessCreatureCannotBlockIt()
    {
        var (t, run) = await BlockedBy("Grizzly Bears", "Ornithopter", Protect("everything", "Grizzly Bears"));
        Refused(t, run, "Ornithopter", "Grizzly Bears", "protection from everything (CR 702.16j)");
    }

    /// <summary>The heuristic bot defending against shadow, fear and
    /// islandwalk attackers proposes none of the illegal blocks (no engine
    /// correction is reported) and takes the damage.</summary>
    [Fact]
    public async Task TheHeuristicBot_ProposesNoBlockAnEvasionAbilityForbids()
    {
        var faults = new List<string>();
        void OnFault(Exception ex, string where)
        {
            if (ex is Majik.Core.Combat.IllegalCombatDeclarationException) lock (faults) faults.Add($"{where}: {ex.Message}");
        }
        Majik.Core.Game.EngineDiagnostics.Reported += OnFault;
        try
        {
            var (t, run) = await Play(
                new Seat(Battlefield: ["Dauthi Voidwalker", "Razortooth Rats", "River Boa"]),
                new Seat(Battlefield: ["Grizzly Bears", "Centaur Courser", "Island"]),
                aliceAttack: tb => Attack(tb, "Dauthi Voidwalker", "Razortooth Rats", "River Boa"), aliceFallback: null,
                setup: tb => tb.Facade.ReplaceBobAgent(BlockOverride.Create(null)));
            run.Problems.Should().BeEmpty();
            faults.Should().BeEmpty("the bot declares only legal blocks");
            t.Bob.LifeTotal.Should().Be(13, "3 + 2 + 2 unblocked: no green creature may block any of them");
        }
        finally
        {
            Majik.Core.Game.EngineDiagnostics.Reported -= OnFault;
        }
    }
}
