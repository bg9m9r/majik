using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Combat;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Rules;
using Majik.Core.Services;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Effects;

/// <summary>
/// CR 502.1 — untap-skip primitive coverage. Exercises the
/// <see cref="UntapStepRestrictions"/> registry through the
/// <see cref="DoesNotUntapStaticEffect"/> / <see cref="SubtypeDoesNotUntapStaticEffect"/>
/// lifecycle binders, and end-to-end via <see cref="TurnDriver"/>'s
/// UntapStep so the registry actually gates the per-permanent untap loop.
/// The registry is the game's own, so nothing leaks between cases.
/// </summary>
public class UntapSkipTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;
    private IEventBus _bus => _game.Services.EventBus;
    private ZoneService _zones => _game.Services.Zones;

    // ------------------------------------------------------------------
    // Registry-level: predicate semantics + idempotency
    // ------------------------------------------------------------------

    [Fact]
    public void Registry_PermanentSkip_BlocksUntap()
    {
        var bear = new Creature("Bear", "1G", 2, 2) { Owner = _alice, Controller = _alice };
        var token = new object();

        UntapStepRestrictions.ShouldSkipUntap(bear, _alice).Should().BeFalse();
        UntapStepRestrictions.MarkPermanentDoesNotUntap(token, bear);
        UntapStepRestrictions.ShouldSkipUntap(bear, _alice).Should().BeTrue();

        UntapStepRestrictions.RemoveAll(token);
        UntapStepRestrictions.ShouldSkipUntap(bear, _alice).Should().BeFalse();
    }

    [Fact]
    public void Registry_PermanentSkip_Idempotent()
    {
        var bear = new Creature("Bear", "1G", 2, 2) { Owner = _alice, Controller = _alice };
        var token = new object();

        // Same (token, permanent) re-add must not require multiple removes.
        UntapStepRestrictions.MarkPermanentDoesNotUntap(token, bear);
        UntapStepRestrictions.MarkPermanentDoesNotUntap(token, bear);
        UntapStepRestrictions.MarkPermanentDoesNotUntap(token, bear);

        UntapStepRestrictions.ShouldSkipUntap(bear, _alice).Should().BeTrue();
        UntapStepRestrictions.RemoveAll(token);
        UntapStepRestrictions.ShouldSkipUntap(bear, _alice).Should().BeFalse();
    }

    [Fact]
    public void Registry_SubtypeSkip_Symmetric_AcrossControllers()
    {
        var aliceIsland = new Land("Island", subtypes: new[] { CardSubtype.Island })
            { Owner = _alice, Controller = _alice };
        var bobIsland = new Land("Island", subtypes: new[] { CardSubtype.Island })
            { Owner = _bob, Controller = _bob };
        var mountain = new Land("Mountain", subtypes: new[] { CardSubtype.Mountain })
            { Owner = _bob, Controller = _bob };
        var token = new object();

        UntapStepRestrictions.MarkSubtypeDoesNotUntap(token, CardSubtype.Island);

        // Symmetric: both players' Islands are gated regardless of whose
        // untap step is current.
        UntapStepRestrictions.ShouldSkipUntap(aliceIsland, _alice).Should().BeTrue();
        UntapStepRestrictions.ShouldSkipUntap(aliceIsland, _bob).Should().BeTrue();
        UntapStepRestrictions.ShouldSkipUntap(bobIsland, _alice).Should().BeTrue();
        UntapStepRestrictions.ShouldSkipUntap(bobIsland, _bob).Should().BeTrue();

        // Non-Island unaffected.
        UntapStepRestrictions.ShouldSkipUntap(mountain, _alice).Should().BeFalse();
    }

    [Fact]
    public void Registry_MultipleSources_RemoveOne_KeepsOthers()
    {
        var island = new Land("Island", subtypes: new[] { CardSubtype.Island })
            { Owner = _alice, Controller = _alice };
        var tokenA = new object();
        var tokenB = new object();

        UntapStepRestrictions.MarkSubtypeDoesNotUntap(tokenA, CardSubtype.Island);
        UntapStepRestrictions.MarkSubtypeDoesNotUntap(tokenB, CardSubtype.Island);

        UntapStepRestrictions.ShouldSkipUntap(island, _alice).Should().BeTrue();

        // One source leaving doesn't lift the other's restriction.
        UntapStepRestrictions.RemoveAll(tokenA);
        UntapStepRestrictions.ShouldSkipUntap(island, _alice).Should().BeTrue();

        UntapStepRestrictions.RemoveAll(tokenB);
        UntapStepRestrictions.ShouldSkipUntap(island, _alice).Should().BeFalse();
    }

    // ------------------------------------------------------------------
    // Lifecycle binders: ETB attaches, LTB lifts
    // ------------------------------------------------------------------

    [Fact]
    public void DoesNotUntapLifecycle_AttachesOnEnter_LiftsOnLeave()
    {
        var vault = ManaVaultFactory.Create(_alice, triggers: null, eventBus: _bus);
        // ETB: a real move to the battlefield, which publishes CardMovedEvent.
        _game.Enter(_alice, vault);

        UntapStepRestrictions.ShouldSkipUntap(vault, _alice).Should().BeTrue();

        // LTB: move to graveyard; lifecycle should unregister.
        _zones.MoveCard(vault, ZoneType.Battlefield, ZoneType.Graveyard);

        UntapStepRestrictions.ShouldSkipUntap(vault, _alice).Should().BeFalse();
    }

    [Fact]
    public void ChokeLifecycle_AttachesOnEnter_LiftsOnLeave()
    {
        var island = _game.Place(_bob, new Land("Island", subtypes: new[] { CardSubtype.Island }));

        // The overload that attaches the static: a deck-built Choke does nothing
        // (#4786), so with it the lifting could not be seen.
        var choke = _game.Enter(_alice, ChokeFactory.Create(_alice, eventBus: _bus));

        UntapStepRestrictions.ShouldSkipUntap(island, _bob).Should().BeTrue();

        _zones.MoveCard(choke, ZoneType.Battlefield, ZoneType.Graveyard);

        UntapStepRestrictions.ShouldSkipUntap(island, _bob).Should().BeFalse();
    }

    // ------------------------------------------------------------------
    // End-to-end: TurnDriver.UntapStep honours the registry
    // ------------------------------------------------------------------

    [Fact]
    public async Task ManaVault_OnBattlefield_Tapped_IsNotUntappedByUntapStep()
    {
        var vault = _game.Enter(_alice, ManaVaultFactory.Create(_alice, triggers: null, eventBus: _bus));
        vault.Tap();
        vault.IsTapped.Should().BeTrue();

        SeedLibrary(_alice, 3);
        await RunAlicesTurnAsync();

        vault.IsTapped.Should().BeTrue("Mana Vault doesn't untap during your untap step (CR 502.1)");
    }

    [Fact]
    public async Task ManaVault_AfterLeavingBattlefield_NoLongerSkips()
    {
        // Build + put on battlefield + take off battlefield.
        var vault = _game.Enter(_alice, ManaVaultFactory.Create(_alice, triggers: null, eventBus: _bus));
        _zones.MoveCard(vault, ZoneType.Battlefield, ZoneType.Graveyard);

        // After LTB the restriction must lift — a fresh tapped permanent
        // of the same identity untaps normally.
        var fresh = _game.Place(_alice, new Creature("Bear", "1G", 2, 2));
        fresh.Tap();

        SeedLibrary(_alice, 3);
        await RunAlicesTurnAsync();

        fresh.IsTapped.Should().BeFalse("restriction lifted on LTB");
    }

    [Fact]
    public async Task Choke_OnBattlefield_AllIslands_DontUntap()
    {
        _game.Enter(_alice, "Choke");

        var aliceIsland = _game.Place(_alice, new Land("Island", subtypes: new[] { CardSubtype.Island }));
        aliceIsland.Tap();

        var bobIsland = _game.Place(_bob, new Land("Island", subtypes: new[] { CardSubtype.Island }));
        bobIsland.Tap();

        SeedLibrary(_alice, 3);
        SeedLibrary(_bob, 3);

        // Run Alice's untap step.
        await RunAlicesTurnAsync();

        ExpectedFailure.Because(4786, () =>
            aliceIsland.IsTapped.Should().BeTrue("Choke gates Alice's own Islands too (symmetric)"));
        // Bob's Island isn't on Alice's battlefield, so it's not even
        // visited by Alice's untap loop — but the registry would have
        // gated it regardless. Assert the predicate directly.
        ExpectedFailure.Because(4786, () =>
            UntapStepRestrictions.ShouldSkipUntap(bobIsland, _bob).Should().BeTrue());
    }

    [Fact]
    public async Task Choke_NonIsland_UntapsNormally()
    {
        // The overload that attaches the static: a deck-built Choke does nothing
        // (#4786), so with it this test could not fail.
        _game.Enter(_alice, ChokeFactory.Create(_alice, eventBus: _bus));

        var mountain = _game.Place(_alice, new Land("Mountain", subtypes: new[] { CardSubtype.Mountain }));
        mountain.Tap();

        SeedLibrary(_alice, 3);
        await RunAlicesTurnAsync();

        mountain.IsTapped.Should().BeFalse("Mountain is not an Island — Choke's filter doesn't apply");
    }

    [Fact]
    public async Task MultipleChokes_StackIdempotent_OneLeaves_OthersStillFilter()
    {
        // The overload that attaches the static (#4786), as above.
        var chokeA = _game.Enter(_alice, ChokeFactory.Create(_alice, eventBus: _bus));
        var chokeB = _game.Enter(_bob, ChokeFactory.Create(_bob, eventBus: _bus));

        var island = _game.Place(_alice, new Land("Island", subtypes: new[] { CardSubtype.Island }));
        island.Tap();

        // Both Chokes registered — Island gated.
        UntapStepRestrictions.ShouldSkipUntap(island, _alice).Should().BeTrue();

        // One Choke leaves — the other still gates.
        _zones.MoveCard(chokeA, ZoneType.Battlefield, ZoneType.Graveyard);

        UntapStepRestrictions.ShouldSkipUntap(island, _alice).Should().BeTrue();

        // Second Choke leaves — gate finally lifts.
        _zones.MoveCard(chokeB, ZoneType.Battlefield, ZoneType.Graveyard);

        UntapStepRestrictions.ShouldSkipUntap(island, _alice).Should().BeFalse();
    }

    [Fact]
    public async Task MultipleManaVaults_Independent_PerPermanentSkip()
    {
        var v1 = _game.Enter(_alice, ManaVaultFactory.Create(_alice, triggers: null, eventBus: _bus));
        var v2 = _game.Enter(_alice, ManaVaultFactory.Create(_alice, triggers: null, eventBus: _bus));

        v1.Tap();
        v2.Tap();

        SeedLibrary(_alice, 3);
        await RunAlicesTurnAsync();

        v1.IsTapped.Should().BeTrue();
        v2.IsTapped.Should().BeTrue();

        // One leaves — the other's restriction is independent (per-permanent token).
        _zones.MoveCard(v1, ZoneType.Battlefield, ZoneType.Graveyard);

        UntapStepRestrictions.ShouldSkipUntap(v1, _alice).Should().BeFalse();
        UntapStepRestrictions.ShouldSkipUntap(v2, _alice).Should().BeTrue();
    }

    // ------------------------------------------------------------------
    // Extra-untap: "untap this permanent during each OTHER player's untap
    // step" (Endbringer — CR 502.1 + the printed static).
    // ------------------------------------------------------------------

    [Fact]
    public void Registry_ExtraUntap_ReportedForNonControllerUntapStep()
    {
        // Endbringer controlled by Bob, tapped, on the battlefield.
        // The overload that attaches the static: a deck-built Endbringer does
        // nothing (#4787), so with it the exclusion below could not fail.
        var endbringer = _game.Enter(_bob, EndbringerFactory.Create(_bob, eventBus: _bus));
        endbringer.Tap();

        // During ALICE's untap step it is an extra-untap candidate (Bob is
        // "another player" relative to Alice).
        UntapStepRestrictions.ExtraUntapsDuring(_alice).Should().Contain(endbringer);

        // During BOB's OWN untap step it is NOT an extra-untap candidate —
        // the normal pass handles its controller's own untap.
        UntapStepRestrictions.ExtraUntapsDuring(_bob).Should().NotContain(endbringer);
    }

    [Fact]
    public void Registry_ExtraUntap_OnlyWhenTappedAndOnBattlefield()
    {
        // The overload that attaches the static (#4787), as above.
        var endbringer = _game.Enter(_bob, EndbringerFactory.Create(_bob, eventBus: _bus));

        // Untapped — nothing to untap, so not a candidate.
        endbringer.IsTapped.Should().BeFalse();
        UntapStepRestrictions.ExtraUntapsDuring(_alice).Should().NotContain(endbringer);

        // Tapped — now a candidate.
        endbringer.Tap();
        UntapStepRestrictions.ExtraUntapsDuring(_alice).Should().Contain(endbringer);

        // Leaves the battlefield — rider lifts, no longer a candidate.
        _zones.MoveCard(endbringer, ZoneType.Battlefield, ZoneType.Graveyard);
        UntapStepRestrictions.ExtraUntapsDuring(_alice).Should().BeEmpty();
    }

    [Fact]
    public async Task Endbringer_ControlledByOpponent_UntapsDuringActivePlayersUntapStep()
    {
        // Endbringer controlled by Bob; Alice is the active player. During
        // Alice's untap step the extra pass untaps Bob's Endbringer.
        var endbringer = (Creature)_game.Enter(_bob, "Endbringer");
        endbringer.Tap();
        endbringer.IsTapped.Should().BeTrue();

        SeedLibrary(_alice, 3);
        SeedLibrary(_bob, 3);

        await RunAlicesTurnAsync();

        ExpectedFailure.Because(4787, () => endbringer.IsTapped.Should().BeFalse(
            "Endbringer untaps during each OTHER player's untap step (Alice's)"));
    }

    [Fact]
    public async Task OpponentVanillaCreature_StaysTapped_DuringActivePlayersUntapStep()
    {
        // Control: a vanilla creature Bob controls is NOT untapped during
        // Alice's untap step — only the extra-untap rider does that.
        var bear = _game.Place(_bob, new Creature("Bear", "1G", 2, 2));
        bear.Tap();

        SeedLibrary(_alice, 3);
        SeedLibrary(_bob, 3);

        await RunAlicesTurnAsync();

        bear.IsTapped.Should().BeTrue(
            "an opponent's vanilla creature does not untap during the active player's untap step");
    }

    // ------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------

    private async Task RunAlicesTurnAsync()
    {
        _game.SetAgent(_alice, new DeterministicBotAgent());
        _game.SetAgent(_bob, new DeterministicBotAgent());
        await _game.RunTurnAsync(_alice, turn: 2);
    }

    private void SeedLibrary(Player p, int n)
    {
        for (var i = 0; i < n; i++)
        {
            _game.Place(p, "Mountain", ZoneType.Library);
        }
    }
}
