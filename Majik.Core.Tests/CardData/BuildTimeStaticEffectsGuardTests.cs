using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.Zones;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// #3805 — the class guard. Every implemented card that registers continuous
/// effects when it is built (in the library, before it ever enters) keeps them
/// while other permanents come and go, before it enters and after it has
/// entered: a static ability's effect ends only with its source object
/// (CR 611.3a, 400.7), never because it does not apply at that moment. The
/// pruning that runs whenever any permanent leaves the battlefield deleted
/// them on main, so Equipment bonuses, lords and anthems and conditional
/// statics (delirium, threshold, counters) stopped working for the rest of
/// the game after the first creature died.
/// </summary>
public sealed class BuildTimeStaticEffectsGuardTests(ITestOutputHelper output)
{
    private static readonly EmbeddedCardRepository Repo = new();

    /// <summary>Cards whose build-time effects a departure still deletes. The
    /// list is exact and may only shrink.</summary>
    private static readonly HashSet<string> KnownDropped = new(StringComparer.Ordinal)
    {
    };

    [Fact]
    public void BuildTimeEffects_SurviveOtherPermanentsLeaving_BeforeAndAfterTheCardEnters()
    {
        var withBuildTimeEffects = 0;
        var staticEffects = 0;
        var dropped = new SortedSet<string>(StringComparer.Ordinal);
        var unbuildable = 0;
        var withEnterEffects = 0;
        var implementedWithWording = 0;

        foreach (var name in ImplementedCardNames.All.Order(StringComparer.Ordinal))
        {
            if (Repo.GetByName(name) is null) continue;
            using var scope = CastingRestrictions.PushScope();
            using var activation = ActivatedAbilityRestrictions.PushScope();
            var owner = new Player("Alice");
            var opponent = new Player("Bob");
            var s = GameServices.Scratch(() => new[] { owner, opponent });
            ICard card;
            try
            {
                card = DeckCardBuilder.Build(name, owner, Repo, s.Replacements, s.Effects,
                    s.Triggers, s.Zones, s.EventBus, routeThroughNamedFactories: true, services: s);
            }
            catch
            {
                unbuildable++;
                continue;
            }
            owner.Zones.Library.AddCard(card);
            card.SetZone(ZoneType.Library);

            var built = s.Effects.RegisteredEffects.ToList();
            if (built.Count > 0)
            {
                withBuildTimeEffects++;
                if (built.All(e => e is StaticAbilityEffect)) staticEffects++;
            }
            if (Wording.IsMatch(Repo.GetByName(name)!.OracleText ?? "")) implementedWithWording++;

            try
            {
                // Another permanent leaves while the card is still in the library ...
                SomethingDies(s, opponent);
                var ok = built.All(s.Effects.RegisteredEffects.Contains);
                // ... and again once the card is on the battlefield, for what it
                // registered at build time and as it entered (a condition that is
                // false now, Dragon's Rage Channeler without delirium).
                if (ok && card is Permanent)
                {
                    s.Zones.MoveCard(card, ZoneType.Library, ZoneType.Battlefield, owner);
                    var onBattlefield = s.Effects.RegisteredEffects.ToList();
                    if (onBattlefield.Count > built.Count) withEnterEffects++;
                    SomethingDies(s, opponent);
                    ok = onBattlefield.All(s.Effects.RegisteredEffects.Contains);
                }
                if (!ok) dropped.Add(name);
            }
            catch
            {
                unbuildable++;
            }
        }

        output.WriteLine($"CLASS implemented cards with static wording: {implementedWithWording}; registering effects at build time: {withBuildTimeEffects} (all static-ability effects: {staticEffects}); registering more as they enter: {withEnterEffects}; not buildable in isolation: {unbuildable}; dropped: {dropped.Count}");
        foreach (var n in dropped) output.WriteLine($"DROPPED {n}");

        withBuildTimeEffects.Should().BeGreaterThan(50, "the class is large; the scan must reach it");
        dropped.Except(KnownDropped).Should().BeEmpty(
            "a card's build-time effects must survive another permanent leaving the battlefield (CR 611.3a)");
        KnownDropped.Except(dropped).Should().BeEmpty("a fixed card must leave the known list");
    }

    /// <summary>The class by wording: a permanent's own continuous static ability.</summary>
    internal static readonly System.Text.RegularExpressions.Regex Wording = new(
        @"\b(as long as|equipped creature (gets|has)|enchanted creature (gets|has)|creatures? you control (get|have)|other [a-z ]+ you control (get|have)|delirium|threshold|metalcraft)\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    private static void SomethingDies(GameServices s, Player owner)
    {
        var bears = new Creature("Grizzly Bears", "{1}{G}", 2, 2);
        bears.SetOwner(owner);
        bears.SetController(owner);
        owner.Zones.Library.AddCard(bears);
        bears.SetZone(ZoneType.Library);
        s.Zones.MoveCard(bears, ZoneType.Library, ZoneType.Battlefield, owner);
        s.Zones.MoveCard(bears, ZoneType.Battlefield, ZoneType.Graveyard, owner);
    }
}
