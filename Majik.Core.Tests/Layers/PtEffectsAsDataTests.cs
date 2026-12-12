using System.Reflection;
using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Layers;
using Majik.Core.Layers.Legacy;
using Majik.Core.Targeting;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Layers;

/// <summary>
/// #4588 — the engine's power and toughness effects are data. The legacy service,
/// which still answers the game, reads the same data from the live game
/// (<c>LiveDefinition</c>), so the two readings are held to each other here for
/// every kind of filter and quantity until the switch (6.10, #4592).
/// </summary>
[Trait("Category", "LayerEngine")]
[Trait("Category", "Guard")]
public sealed class PtEffectsAsDataTests
{
    private static readonly ObjectFilter[] Filters =
    [
        ObjectFilter.Any,
        ObjectFilter.Named("Elf"),
        ObjectFilter.OfChosenCreatureType,
        ObjectFilter.Is(CardType.Creature),
        ObjectFilter.Is(CardSubtype.Elf),
        ObjectFilter.Is(CardSupertype.Legendary),
        ObjectFilter.Is(ManaColor.Green),
        ObjectFilter.HasKeyword("Flying"),
        ObjectFilter.YouControl,
        ObjectFilter.OpponentControls,
        ObjectFilter.Other,
        ObjectFilter.Token,
        ObjectFilter.Tapped,
        ObjectFilter.Monstrous,
        ObjectFilter.Attacking,
        new ObjectFilter.Blocking(),
        ObjectFilter.Blocked,
        ObjectFilter.Named("Goblin"),
        ObjectFilter.SharesNameWithSource,
        ObjectFilter.HasAttached(ObjectFilter.Is(CardType.Artifact)),
        new ObjectFilter.IsAttackingAlone(),
        new ObjectFilter.BlocksSource(),
        new ObjectFilter.IsCommander(),
        ObjectFilter.Enchanted,
        new ObjectFilter.ExactPt(2, 2),
        ObjectFilter.DuringYourTurn,
        ObjectFilter.YouHaveCastNoSpellThisTurn,
        ObjectFilter.OwnedByYou,
        ObjectFilter.SourceHasCounters(CounterType.Charge, 2, 4),
        ObjectFilter.HasCounters(),
        ObjectFilter.HasCounters(CounterType.Charge),
        ObjectFilter.PowerAtLeast(3),
        ObjectFilter.PowerAtMost(2),
        ObjectFilter.AttachedHost,
        ObjectFilter.SharesCreatureTypeWithAttachedHost,
        ObjectFilter.SourceAttached,
        ObjectFilter.YouControlA(ObjectFilter.Is(CardSubtype.Elf)),
        ObjectFilter.YouControlA(ObjectFilter.Is(CardSubtype.Forest) & ObjectFilter.Tapped),
        ObjectFilter.AttachedToSource,
        ObjectFilter.UnspentBelow(ManaColor.Green, 2),
        ObjectFilter.UnspentBelow(ManaColor.White, 1, ManaColor.Green),
        ObjectFilter.YourDevotionBelow(2, ManaColor.Green),
        ObjectFilter.YourDevotionBelow(3, ManaColor.White, ManaColor.Green),
        ObjectFilter.Is(CardSubtype.Elf) | ObjectFilter.Tapped,
        ObjectFilter.Is(CardType.Creature) & !ObjectFilter.Tapped,
    ];

    private static Quantity[] Quantities =>
    [
        Quantity.Of(3),
        Quantity.Count(Selector.Permanents(ObjectFilter.Is(CardType.Creature) & ObjectFilter.YouControl)),
        Quantity.Count(Selector.CardsIn(ZoneType.Graveyard, ObjectFilter.OwnedByYou)),
        Quantity.YourLife,
        Quantity.Unspent(),
        Quantity.Unspent(ManaColor.Green),
        Quantity.CountersOnSource(CounterType.Charge),
        Quantity.ByCountersOnSource(CounterType.Charge, [(0, 2, 5), (3, int.MaxValue, 7)]),
        Quantity.Of(10) - Quantity.CountersOnSource(CounterType.Charge),
    ];

    [Fact]
    public void EveryFilterAndQuantity_ReadsTheSameFromTheGameAsFromTheView()
    {
        using var game = new TestGame();
        var elf = game.Place(game.Alice, Creature("Elf", CardSubtype.Elf));
        var other = game.Place(game.Alice, Creature("Other Elf", CardSubtype.Elf));
        var theirs = game.Place(game.Bob, Creature("Goblin", CardSubtype.Goblin));
        theirs.IsMonstrous = true;
        var token = game.Place(game.Bob, Creature("Token", CardSubtype.Elf));
        token.IsToken = true;
        var source = game.Place(game.Alice, new Artifact("Blade", "{2}"));
        source.AttachTo(elf);
        new CreatureTypeChoice(source).Choose("Elf");
        var aura = game.Place(game.Alice, new Enchantment("Aura", "{G}", subtypes: [CardSubtype.Aura]));
        aura.AttachTo(elf);
        game.Game.Commanders.Designate(elf, game.Alice, cards: null);
        source.Counters.Add(CounterType.Charge, 3);
        game.Place(game.Alice, Creature("Dead", CardSubtype.Elf), ZoneType.Graveyard);
        game.SetTurn(game.Alice);
        other.Tap();
        other.IsMonstrous = true;
        game.Place(game.Bob, new Artifact("Blade", "{2}"));
        LiveAttack.Declare(game.Alice, game.Bob, elf);
        LiveAttack.Block(theirs, elf);

        using var scope = game.Game.EnterScope();
        var capture = LegacyBoard.Capture(game.Game);
        var view = capture.Compute();
        Permanent[] permanents = [elf, other, theirs, token, source, aura];

        foreach (var bearer in new Permanent[] { source, elf })
        {
            var live = new LiveScope(bearer, game.Alice, game.Services.Effects);
            var data = new EffectScope(view, bearer.Ref, game.Alice.Ref);
            foreach (var filter in Filters)
            {
                var picked = Selector.Permanents(filter).Select(data);
                foreach (var permanent in permanents)
                    LiveDefinition.Matches(filter, live, permanent)
                        .Should().Be(picked.Contains(permanent.Ref), $"{filter} of {permanent.Name}");
            }
            foreach (var quantity in Quantities)
                LiveDefinition.Evaluate(quantity, live)
                    .Should().Be(quantity.Evaluate(data, bearer.Ref), quantity.ToString());
        }
    }

    [Theory]
    [InlineData("Wear // Tear", ZoneType.Hand, "Wear", "Tear")]
    [InlineData("Bottomless Pool // Locker Room", ZoneType.Battlefield, "Bottomless Pool", "Locker Room")]
    [InlineData("Island // Island", ZoneType.Hand, "Island", "Island")]
    public void BothEvaluatorsMatchTheActiveNamesOfAnObject_CR201_2a_CR709(
        string display, ZoneType zone, string first, string second)
    {
        using var game = new TestGame();
        var card = (Card)game.Place(game.Alice, display, zone);
        if (zone == ZoneType.Battlefield && card is Permanent room)
        {
            room.SetDoor(0, true);
            room.SetDoor(1, true);
        }
        var source = game.Place(game.Alice, new Artifact(second, "{2}"));
        using var scope = game.Game.EnterScope();

        Check(ObjectFilter.Named(first), true);
        Check(ObjectFilter.Named(second), true);
        Check(ObjectFilter.SharesNameWithSource, true);
        Check(ObjectFilter.Named(display), false);

        if (zone == ZoneType.Battlefield && card is Permanent locking)
        {
            locking.SetDoor(1, false);
            Check(ObjectFilter.Named(first), true);
            Check(ObjectFilter.Named(second), false);
            Check(ObjectFilter.SharesNameWithSource, false);
            locking.MarkFaceDown();
            Check(ObjectFilter.Named(first), false);
        }

        void Check(ObjectFilter filter, bool expected)
        {
            var live = new LiveScope(source, game.Alice, game.Services.Effects);
            LiveDefinition.Matches(filter, live, card).Should().Be(expected);
            var capture = LegacyBoard.Capture(game.Game);
            var view = capture.Compute();
            var data = new EffectScope(view, source.Ref, game.Alice.Ref);
            filter.Matches(data, capture.Board.Find(card.Ref)!, view[card.Ref]).Should().Be(expected);
        }
    }

    [Fact]
    public void ADepartedRoomKeepsOnlyTheNamesItLastHad_CR608_2h()
    {
        using var game = new TestGame();
        using var scope = game.Game.EnterScope();
        var room = (Permanent)game.Place(game.Alice, "Bottomless Pool // Locker Room");
        var copy = game.Place(game.Alice, new Artifact("Copy", "{2}"));
        var locker = game.Place(game.Alice, new Artifact("Locker Room", "{2}"));
        var pool = game.Place(game.Alice, new Artifact("Bottomless Pool", "{2}"));
        room.SetDoor(0, true);
        CopyEffects.RegisterCopy(game.Services.Effects, copy, room);
        copy.SetDoor(1, true);
        var departed = copy.Ref;
        game.Services.Zones.MoveCard(copy, ZoneType.Battlefield, ZoneType.Graveyard, game.Alice);
        var known = game.Game.Memory.Of(departed)!;

        var live = new LiveScope(copy, game.Alice, game.Services.Effects, AttachmentState: known.Status, SourceHasLeft: true) { LastNames = known.Names };
        var capture = LegacyBoard.Capture(game.Game);
        var view = capture.Compute();
        var data = new EffectScope(view, departed, game.Alice.Ref);
        var filter = ObjectFilter.SharesNameWithSource;
        foreach (var (card, expected) in new[] { (locker, true), (pool, false) })
        {
            LiveDefinition.Matches(filter, live, card).Should().Be(expected);
            filter.Matches(data, capture.Board.Find(card.Ref)!, view[card.Ref]).Should().Be(expected);
        }
    }

    /// <summary>A kind added without a case above is not held to anything.</summary>
    [Fact]
    public void EveryKindOfFilterAndQuantity_IsComparedAbove()
    {
        var seen = new HashSet<Type>();
        foreach (var filter in Filters) Walk(filter, typeof(ObjectFilter));
        foreach (var quantity in Quantities) Walk(quantity, typeof(Quantity));

        // A function, and the card-type count that only a characteristic-defining
        // ability uses (6.9), are not read from the live game.
        Kinds(typeof(ObjectFilter)).Concat(Kinds(typeof(Quantity)))
            .Where(t => t.Name is not ("CustomQuantity" or "CardTypesOf" or "IsSuspected"))
            .Should().BeSubsetOf(seen);

        void Walk(object node, Type kind)
        {
            seen.Add(node.GetType());
            foreach (var inner in node.GetType().GetProperties().Where(p => p.PropertyType == kind))
                Walk(inner.GetValue(node)!, kind);
        }

        static IEnumerable<Type> Kinds(Type closed) =>
            closed.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic).Where(t => t.IsSubclassOf(closed));
    }

    /// <summary>CR 613.4c-d — a counter applies in 7c, before power and toughness are
    /// switched: a 2/2 with a -0/-1 counter is 2/1, and switched it is 1/2.</summary>
    [Fact]
    public void Rule613_4_ACounterAppliesBeforeTheSwitch()
    {
        using var game = new TestGame();
        var bear = game.Place(game.Alice, Creature("Bear", CardSubtype.Bear));
        bear.Counters.Add(new CounterType("-0/-1"), 1);

        using var scope = game.Game.EnterScope();
        game.Services.Effects.Register(PtEffects.SwitchPt(bear));

        (bear.Power, bear.Toughness).Should().Be((1, 2));
        var view = LegacyBoard.Capture(game.Game).Compute();
        (view[bear.Ref].Power, view[bear.Ref].Toughness).Should().Be((1, 2));
    }

    /// <summary>CR 613.1f — a keyword a "gets +1/+1 and has ..." effect gives is an
    /// ability of layer 6, so the reads that stop there (hexproof for targeting) see it (#4645).</summary>
    [Fact]
    public void Rule613_1f_AKeywordGivenWithABonus_IsThereInLayer6()
    {
        using var game = new TestGame();
        var lord = game.Place(game.Alice, Creature("Lord", CardSubtype.Elf));
        var elf = game.Place(game.Alice, Creature("Elf", CardSubtype.Elf));
        var blade = game.Place(game.Alice, new Artifact("Blade", "{2}"));
        blade.AttachTo(elf);

        using var scope = game.Game.EnterScope();
        game.Services.Effects.Register(PtEffects.Lord(lord, CardSubtype.Elf, grantedKeywords: ["Hexproof"]));
        game.Services.Effects.Register(PtEffects.AttachedBoost(blade, 1, 0, ["Flying"]));

        elf.HasEffectiveKeyword("Hexproof").Should().BeTrue();
        elf.HasEffectiveKeyword("Flying").Should().BeTrue();
        (elf.Power, elf.Toughness).Should().Be((4, 3));
        game.Services.Effects.Compute(elf).Keywords.Should().Contain(["Hexproof", "Flying"]);
    }

    /// <summary>The engine's power and toughness effects are definitions: no class of
    /// the engine's own is in a layer 7 sublayer. A card factory's own classes are
    /// ported by step 6.9 (#4591).</summary>
    [Fact]
    public void NoEngineClass_IsAPowerOrToughnessEffect()
    {
        var declares = new Regex(@"override\s+Layer\s+Layer\b[^;{]*(=>|\{)[^;]*Layer\.PT_");
        var offenders = Ratchet.Working.Files("Majik.Core")
            .Where(f => f.EndsWith(".cs", StringComparison.Ordinal) && !f.Contains("/CardData/Factories/", StringComparison.Ordinal))
            .Where(f => declares.IsMatch(Ratchet.Working.Read(f) ?? string.Empty))
            .ToList();

        offenders.Should().BeEmpty("write the effect with PtEffects, which makes data the layer engine reads");
        declares.IsMatch("public override Layer Layer => Layer.PT_Modify;").Should().BeTrue("the scan finds one");
    }

    private static Creature Creature(string name, CardSubtype subtype)
    {
        var creature = new Creature(name, "{1}{G}", 2, 2);
        creature.AddSubtype(subtype);
        return creature;
    }
}
