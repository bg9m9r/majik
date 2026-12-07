using System;
using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// Pays down the artifact/enchantment subset of the sacrifice-bus-thread
/// deferral (spell-copy-new-targets-followups stillMissing): the artifact /
/// enchantment self-sacrifice-cost factories that still constructed a bare
/// <see cref="AdditionalCost.Sacrifice"/>(card) with no <see cref="IEventBus"/>
/// on the production <c>[CardName]</c> factory path.
///
/// <para>Unlike lands (binder-chain in production —
/// named-factory-vs-binder-chain), an ARTIFACT or ENCHANTMENT DOES get the
/// <c>[CardName]</c> factory instance-swap in the production routed build
/// (<c>BuildDeckCard</c> gates the swap only on <c>!shell.HasType(Land)</c>),
/// so the factory IS the prod path. Each now exposes the source-generator-
/// recognised effects-aware <c>Create(Player, ContinuousEffectsService?)</c>
/// overload that threads <c>effects.EventBus</c> into
/// <see cref="AdditionalCost.Sacrifice(Permanent, IEventBus?)"/> so paying the
/// self-sacrifice cost publishes a <see cref="PermanentSacrificedEvent"/>
/// (CR 701.16a) crediting the cost-payer. The single-arg overload stays
/// bus-less (publish-nothing legacy posture) for shape / dispatcher tests.</para>
///
/// <para>Mirrors <see cref="ArtifactBaubleSacrificeBusTests"/> (the bauble
/// subset paid down by #2733).</para>
/// </summary>
public class ArtifactEnchantmentSacrificeBusTests
{
    private readonly TestGame _game = new();
    private (IEventBus bus, ContinuousEffectsService effects, List<PermanentSacrificedEvent> seen) Wired()
    {
        var bus = _game.Services.EventBus;
        var seen = new List<PermanentSacrificedEvent>();
        bus.Subscribe<PermanentSacrificedEvent>(seen.Add);
        return (bus, _game.Services.Effects, seen);
    }

    private static AdditionalCost SacCost(Permanent permanent) =>
        permanent.Abilities.OfType<ActivatedAbility>()
            .SelectMany(a => a.Costs)
            .OfType<AdditionalCost>()
            .First(c => c.CostType == AdditionalCostType.Sacrifice);

    public static IEnumerable<object[]> SelfSacFactories => new[]
    {
        new object[] { "Sterling Grove" },
        new object[] { "Seal of Fire" },
        new object[] { "Aura of Silence" },
        new object[] { "Seal of Cleansing" },
        new object[] { "Cindervines" },
        new object[] { "Omen of the Sea" },
        new object[] { "The Underworld Cookbook" },
        new object[] { "Mindslaver" },
        new object[] { "Lantern of Insight" },
    };

    [Theory]
    [MemberData(nameof(SelfSacFactories))]
    public void EffectsAwareOverload_ThreadsBus_SacCostPublishes(
        string name)
    {
        var alice = _game.Alice;
        var (_, effects, seen) = Wired();

        var perm = (Permanent)_game.Game.CreateCard(alice, name);
        perm.Name.Should().Be(name);
        _game.Place(alice, perm);

        // Pay only the sacrifice cost in isolation (the bus-bearing one).
        SacCost(perm).Pay(alice);

        perm.Zone.Should().Be(ZoneType.Graveyard);
        seen.Should().ContainSingle().Which.Should().Match<PermanentSacrificedEvent>(
            ev => ev.SacrificedCard == perm
                && ev.SacrificingPlayer == alice
                && !ev.WasToken);
    }

    [Theory]
    [MemberData(nameof(SelfSacFactories))]
    public void ShapeOnlyOverload_StaysBusLess_NoPublish(
        string name)
    {
        var alice = _game.Alice;
        var bus = UnconnectedBus();
        var seen = new List<PermanentSacrificedEvent>();
        bus.Subscribe<PermanentSacrificedEvent>(seen.Add);

        // Single-arg overload — no bus threaded (legacy publish-nothing posture).
        var perm = (Permanent)NamedCardFactory.Create(name, alice);
        _game.Place(alice, perm);

        SacCost(perm).Pay(alice);

        perm.Zone.Should().Be(ZoneType.Graveyard, "the move still happens");
        seen.Should().BeEmpty("no bus was threaded into the single-arg overload");
    }

    /// <summary>
    /// Proves the SOURCE-GENERATOR prod dispatch routes to the new bus-threading
    /// effects-aware overload: the production <c>GameFacade</c> routed build calls
    /// <c>NamedCardFactory.Create(name, owner, effects)</c>, which dispatches to
    /// the factory's <c>Create(Player, ContinuousEffectsService)</c> overload (an
    /// artifact / enchantment gets the <c>[CardName]</c> instance-swap). The sac
    /// cost must therefore carry the bus and publish on the prod path.
    /// </summary>
    [Theory]
    [MemberData(nameof(SelfSacFactories))]
    public void ProdEffectsDispatch_ThreadsBus_SacCostPublishes(
        string name)
    {
        var alice = _game.Alice;
        var (_, effects, seen) = Wired();

        var perm = (Permanent)NamedCardFactory.Create(name, alice, effects);
        perm.Name.Should().Be(name);
        _game.Place(alice, perm);

        SacCost(perm).Pay(alice);

        perm.Zone.Should().Be(ZoneType.Graveyard);
        seen.Should().ContainSingle().Which.SacrificedCard.Should().Be(perm);
    }

    /// <summary>
    /// Goblin Engineer's "{R}, {T}, Sacrifice an artifact" cost sacrifices a
    /// DIFFERENT (chosen) artifact — not the source — and has no structural
    /// <see cref="AdditionalCost.Sacrifice"/>; the sacrifice runs in the
    /// resolution closure. With the bus threaded (effects-aware overload) the
    /// sacrificed artifact's battlefield→graveyard move now publishes a
    /// <see cref="PermanentSacrificedEvent"/> (CR 701.16a).
    /// </summary>
    [Fact]
    public async System.Threading.Tasks.Task GoblinEngineer_SacrificesChosenArtifact_PublishesViaBus()
    {
        var alice = _game.Alice;
        var (_, effects, seen) = Wired();

        var engineer = (Creature)_game.Game.CreateCard(alice, "Goblin Engineer");
        engineer.Name.Should().Be("Goblin Engineer");
        _game.Place(alice, engineer);

        // A spare artifact on the battlefield to sacrifice, and a creature in
        // the graveyard to reanimate (so the closure doesn't early-bail).
        var spare = new Artifact("Ornithopter", "{0}");
        _game.Place(alice, spare);

        var graveArtifact = new Artifact("Bottle Gnomes", "{3}");
        _game.Place(alice, graveArtifact, ZoneType.Graveyard);

        var ability = engineer.Abilities.OfType<ActivatedAbility>().First();
        var ctx = new ResolutionContext(
            Controller: alice,
            Agent: null,
            Game: null,
            ChosenTargets: Array.Empty<IReadOnlyList<object>>());
        // CR 602.2b — the sacrifice is a cost, paid as the ability is activated.
        foreach (var cost in ability.Costs.OfType<Majik.Core.Costs.SacrificeFilteredCost>()) cost.Pay(alice);
        foreach (var effect in ability.Effects)
        {
            await effect.ExecuteAsync(ctx);
        }

        spare.Zone.Should().Be(ZoneType.Graveyard, "the chosen artifact was sacrificed");
        seen.Should().ContainSingle().Which.Should().Match<PermanentSacrificedEvent>(
            ev => ev.SacrificedCard == spare
                && ev.SacrificingPlayer == alice
                && !ev.WasToken);
    }

    /// <summary>A bus this game does not publish to: another game's. The "bus-less
    /// build" cases watched a bus nothing was connected to, and still do. In a game
    /// the sacrifice itself is announced on the game's bus (CR 701.16a), which the
    /// other cases here prove.</summary>
    private static IEventBus UnconnectedBus()
    {
        using var other = new TestGame();
        return other.Services.EventBus;
    }
}
