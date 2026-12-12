using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.Rules;
using Majik.Core.Targeting;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// #3654 stage 1 — the double-registration guard. A factory that declares
/// <c>Create(CardBuildContext)</c> is authoritative for its card: building it
/// through the deck path (factory plus the additive binder overlay) must
/// register exactly what the factory alone registers on every service, and
/// must not end up with a keyword or ability twice. A binder that registers
/// a second enters-tapped replacement, trigger, continuous effect or event
/// handler on top of the factory's own fails here.
/// </summary>
[Trait("Category", "Guard")]
public sealed class CardBuildContextGuardTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    public static TheoryData<string> ContextNames()
    {
        var data = new TheoryData<string>();
        foreach (var n in NamedCardFactory.ContextEntryPointNames) data.Add(n);
        return data;
    }

    [Fact]
    public void SomeFactoriesDeclareTheContextEntryPoint()
        => NamedCardFactory.ContextEntryPointNames.Should().NotBeEmpty();

    [Fact]
    public void TypedStaticCombatRuleRegistersOnceAndLeavesWithItsSource()
    {
        using var game = new TestGame();
        var effects = game.Services.Effects;
        var source = (Permanent)game.Place(game.Alice, "Grizzly Bears", ZoneType.Hand);
        var ctx = new CardBuildContext(game.Alice, null, game.Services);
        var before = effects.EffectCount;
        ctx.ContinuousEffectWhileOnBattlefield(source, CombatRestriction.CannotBlock, Selector.Source);
        effects.EffectCount.Should().Be(before);
        for (var entry = 0; entry < 2; entry++)
        {
            game.Services.Zones.MoveCard(source, source.Zone, ZoneType.Battlefield, game.Alice);
            source.ActiveBattlefieldRegistrations.Should().Be(1);
            effects.EffectCount.Should().Be(before + 1);
            effects.HasRestriction(source, CombatRestriction.CannotBlock).Should().BeTrue();
            game.Leave(source, ZoneType.Exile);
            source.ActiveBattlefieldRegistrations.Should().Be(0);
            effects.EffectCount.Should().Be(before);
            effects.HasRestriction(source, CombatRestriction.CannotBlock).Should().BeFalse();
        }
    }

    [Theory]
    [MemberData(nameof(ContextNames))]
    public void DeckBuild_RegistersExactlyWhatTheFactoryRegisters(string name)
    {
        Repo.GetByName(name).Should().NotBeNull($"{name} must be in the card data");

        var (direct, directServices) = Built(name, deckPath: false);
        var (deck, deckServices) = Built(name, deckPath: true);

        // A permanent deck build binds both faces. Include the independently built
        // land back's entry effects in the factory comparison (CR 712.8f).
        if (direct is Permanent { MdfcState.CastableBackFace: { IsLand: true } back })
            back.BuildCard(direct.Owner!, directServices.Replacements);

        Counts(deckServices).Should().BeEquivalentTo(Counts(directServices),
            $"building {name} through the deck path must register exactly what its factory registers");

        Keywords(deck).Should().OnlyHaveUniqueItems($"{name} must not get a keyword twice");
        Keywords(direct).Except(Keywords(deck)).Should().BeEmpty($"{name} must keep its factory's keywords");

        var directMana = Abilities(direct).OfType<IManaAbility>().Count();
        var deckMana = Abilities(deck).OfType<IManaAbility>().Count();
        if (directMana > 0) deckMana.Should().Be(directMana, $"{name}'s factory gives its mana abilities; the binders must not add more");

        Abilities(deck).Count(a => a is not IManaAbility and not KeywordAbility and not ProtectionAbility { FromCardData: true })
            .Should().Be(Abilities(direct).Count(a => a is not IManaAbility and not KeywordAbility and not ProtectionAbility { FromCardData: true }),
                $"{name}'s factory gives its abilities; the binders must not add more");
    }

    public static TheoryData<string, ZoneType> ContextNamesByDestination()
    {
        var data = new TheoryData<string, ZoneType>();
        foreach (var n in NamedCardFactory.ContextEntryPointNames)
            foreach (var z in Destinations())
                data.Add(n, z);
        return data;
    }

    public static TheoryData<ZoneType> DestinationCases() => new(Destinations());

    private static IEnumerable<ZoneType> Destinations() =>
        Enum.GetValues<ZoneType>().Where(zone => zone is not (ZoneType.Battlefield or ZoneType.None));

    /// <summary>
    /// The lifetime rule (CardBuildContext): what a card registers while on
    /// the battlefield is gone once it leaves, for every destination, whether
    /// the move goes through the ZoneService or straight through the zones
    /// (the 300-odd direct moves in effects). Every service, the rules
    /// registries included, must be back at its registrations from before the
    /// card entered; entering again registers again (CR 400.7).
    /// </summary>
    [Theory]
    [MemberData(nameof(ContextNamesByDestination))]
    public void EnterThenLeave_LeavesEveryServiceAsBeforeEntering(string name, ZoneType destination)
    {
        using var game = new TestGame();
        var owner = game.Alice;
        var s = game.Services;
        var card = game.Place(owner, name, ZoneType.Library);
        PlaceAuraBearers(game, card);
        var before = Counts(s, card);

        s.Zones.MoveCard(card, ZoneType.Library, ZoneType.Battlefield, owner);
        card.ActiveBattlefieldRegistrations.Should().Be(card.BattlefieldRegistrationCount,
            $"{name} makes its battlefield registrations as it enters");
        var onBattlefield = Counts(s, card);

        s.Zones.MoveCard(card, ZoneType.Battlefield, destination, owner);
        card.Zone.Should().Be(destination);
        Counts(s, card).Should().BeEquivalentTo(before,
            $"{name} leaving the battlefield for the {destination} must undo what it registered there");

        // A direct move (no ZoneService, no CardMovedEvent) is undone the same way.
        s.Zones.MoveCard(card, destination, ZoneType.Battlefield, owner);
        card.Zone.Should().Be(ZoneType.Battlefield);
        Counts(s, card).Should().BeEquivalentTo(onBattlefield,
            $"{name} must restore its registrations once when it enters again from {destination}");
        owner.Zones.Battlefield.RemoveCard(card);
        owner.Zones.Graveyard.AddCard(card);
        Counts(s, card).Should().BeEquivalentTo(before,
            $"{name} moved off the battlefield directly must undo what it registered there");
    }

    [Theory]
    [MemberData(nameof(DestinationCases))]
    public void DeckBuiltReplacement_AppliesOnceOnEachEntry(ZoneType destination)
    {
        using var game = new TestGame();
        var owner = game.Alice;
        var card = game.Enter(owner, "Boon Reflection");

        AssertLifeGain(2);
        game.Services.Zones.MoveCard(card, ZoneType.Battlefield, destination, owner);
        AssertLifeGain(1);
        game.Services.Zones.MoveCard(card, destination, ZoneType.Battlefield, owner);
        AssertLifeGain(2);

        void AssertLifeGain(int expected)
        {
            var before = owner.LifeTotal;
            Fx.GainLife(owner, 1);
            (owner.LifeTotal - before).Should().Be(expected, "CR 614.5 applies each replacement exactly once");
        }
    }

    [Theory]
    [MemberData(nameof(ContextNames))]
    public void ControlChange_RedoesTheRegistrations(string name)
    {
        var (card, s, owner) = BuiltInLibrary(name);
        var before = Counts(s, card);
        s.Zones.MoveCard(card, ZoneType.Library, ZoneType.Battlefield, owner);
        var onBattlefield = Counts(s, card);

        ((Card)card).ChangeController(s.Players().First(p => !ReferenceEquals(p, owner)));
        Counts(s, card).Should().BeEquivalentTo(onBattlefield,
            $"{name} under a new controller holds the same registrations, made again (CR 108.4)");

        s.Zones.MoveCard(card, ZoneType.Battlefield, ZoneType.Graveyard, owner);
        Counts(s, card).Should().BeEquivalentTo(before);
    }

    private static (ICard Card, GameServices Services, Player Owner) BuiltInLibrary(string name)
    {
        // Not disposed here: the game's scope stays on the calling test.
        var game = new TestGame();
        var owner = game.Alice;
        var services = game.Services;
        var card = game.Game.CreateCard(owner, name);
        PlaceAuraBearers(game, card);
        game.Place(owner, card, ZoneType.Library);
        return (card, services, owner);
    }

    private static void PlaceAuraBearers(TestGame game, ICard card)
    {
        if (card is not Enchantment { IsAura: true }) return;
        game.Place(game.Alice, "Grizzly Bears");
        game.Place(game.Alice, "Forest");
    }

    private static object Counts(GameServices s, ICard card) => new
    {
        Replacements = s.Replacements.Count,
        // The card's own triggered abilities that work in the zone it is in
        // are registered there by design (CR 603.6d: Prized Amalgam's
        // graveyard trigger; CR 603.10a: Flagstones of Trokair's "put into a
        // graveyard from the battlefield", active in the graveyard to look
        // back); everything else must be undone. On the battlefield nothing is
        // subtracted, so what it registers there is counted.
        Triggers = s.Triggers.RegisteredCount
            - card.Abilities.OfType<ITriggeredAbility>().Count(a => card.Zone != ZoneType.Battlefield && a.ActiveZones.Contains(card.Zone)),
        Effects = s.Effects.EffectCount,
        AttackRestrictions = s.AttackRestrictions.Active.Count,
        Handlers = ((EventBus)s.EventBus).HandlerCount,
        Casting = CastingRestrictions.RegistrationCount,
        Activation = ActivatedAbilityRestrictions.RestrictionCount,
        TriggerSuppressions = s.Triggers.SourceSuppressionCount,
        Battlefield = ((Card)card).ActiveBattlefieldRegistrations,
    };

    private static (ICard Card, GameServices Services) Built(string name, bool deckPath)
    {
        var game = new TestGame();
        var owner = game.Alice;
        var services = game.Services;
        var card = deckPath
            ? game.Game.CreateCard(owner, name)
            : NamedCardFactory.TryCreate(name, new CardBuildContext(owner, Repo.GetByName(name), services))!;
        // The deck path binds a context-built card's triggers to its zone (CR 603.6);
        // bind the factory-only card the same way so the counts compare like for like.
        if (!deckPath) services.Triggers.BindCard(card);
        card.Should().NotBeNull();
        return (card, services);
    }

    private static object Counts(GameServices s) => new
    {
        Replacements = s.Replacements.Count,
        Triggers = s.Triggers.RegisteredCount,
        Effects = s.Effects.EffectCount,
        AttackRestrictions = s.AttackRestrictions.Active.Count,
        Handlers = ((EventBus)s.EventBus).HandlerCount,
    };

    private static IReadOnlyList<string> Keywords(ICard card)
        => card.Abilities.OfType<KeywordAbility>().Select(k => k.Keyword.ToLowerInvariant()).ToList();

    private static IReadOnlyList<object> Abilities(ICard card) => card.Abilities.Cast<object>().ToList();
}
