using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.Layers;
using Majik.Core.Layers.Legacy;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Layers;

/// <summary>
/// #4585 — CR 613.7 in real games: every stamp of an object, an attachment, a
/// counter and an effect comes from the game's one
/// <see cref="TimestampAuthority"/>, as the rule that gives it says, and the
/// layer engine's view of the game (<see cref="LegacyBoard"/>) has the same
/// stamps and gives the rules' answer. One region per rule, 613.7a to 613.7n.
/// </summary>
[Trait("Category", "LayerEngine")]
public sealed class TimestampsInAGameTests
{
    private readonly TestGame _game = new();

    private Player Alice => _game.Alice;
    private Player Bob => _game.Bob;

    /// <summary>The layer engine's view of the game as it is now. It answers what the game answers.</summary>
    private CharacteristicsView View()
    {
        var view = LegacyBoard.Capture(_game.Game).Compute();
        LayerViewAgainstLegacy.Compare(_game.Game, view).Should().BeEmpty("the view and the game give the same answers");
        return view;
    }

    private BoardObject OnTheBoard(Card card) => LegacyBoard.Capture(_game.Game).Board.Find(card.Ref)!;

    /// <summary>Bob's Merfolk Trickster resolves on <paramref name="target"/>: it is tapped and
    /// loses all abilities until end of turn, an effect created now (CR 613.7b).</summary>
    private async Task TricksterAsync(Permanent target)
    {
        var trickster = _game.Place(Bob, "Merfolk Trickster", ZoneType.Hand);
        _game.AddMana(Bob, "UU");
        _game.Script(Bob).QueueTargets([target]);
        (await _game.CastAsync(Bob, trickster)).Should().BeTrue();
        await _game.ResolveAsync();
        target.IsTapped.Should().BeTrue("the Trickster's trigger resolved on it");
    }

    private async Task EquipAsync(Permanent equipment, Permanent creature, string mana)
    {
        _game.AddMana(Alice, mana);
        var equip = equipment.Abilities.OfType<EquipActivatedAbility>().First();
        (await _game.ActivateAsync(Alice, equip, creature)).Should().BeTrue();
        await _game.ResolveAsync();
        equipment.AttachedTo.Should().BeSameAs(creature);
    }

    // ---- 613.7a: a static ability's effect has its object's timestamp ----

    /// <summary>The effects of a permanent's own static abilities are ordered by the permanent's
    /// timestamp, whenever the effect objects were made: a Lord that enters after an
    /// ability-removing effect grants its keyword after it.</summary>
    [Fact]
    public async Task Rule613_7a_AStaticAbilitysEffect_HasTheTimestampOfItsObject()
    {
        var drowner = (Permanent)_game.Place(Alice, "Floodpits Drowner");
        await TricksterAsync(drowner);
        var removal = _game.Services.Effects.RegisteredEffects.OfType<LoseAllAbilitiesEffect>().Single();

        var lord = (Permanent)_game.Enter(Alice, "Lord of Atlantis");

        var ofTheLord = _game.Services.Effects.RegisteredEffects.Where(e => ReferenceEquals(e.StaticAbilityOf, lord)).ToList();
        ofTheLord.Should().NotBeEmpty("the Lord's effects are those of its static ability");
        ofTheLord.Should().OnlyContain(e => e.Timestamp == lord.Timestamp, "CR 613.7a");
        (lord.Timestamp > removal.Timestamp).Should().BeTrue("the Lord entered after the removal was created");

        var view = View();
        view[drowner.Ref].HasKeyword("Vigilance").Should().BeFalse("the removal applies");
        view[drowner.Ref].HasKeyword("Islandwalk").Should().BeTrue("the Lord's grant is the later effect (CR 613.7a)");
    }

    // ---- 613.7b: an effect of a resolving spell or ability is stamped as it is created ----

    /// <summary>The effect a resolving ability creates is later than everything stamped before it
    /// resolved and earlier than what is stamped afterwards.</summary>
    [Fact]
    public async Task Rule613_7b_AResolvedEffect_IsStampedAsItIsCreated()
    {
        var bears = (Permanent)_game.Place(Alice, "Grizzly Bears");
        var before = (Permanent)_game.Enter(Alice, "Memnite");

        await TricksterAsync(bears);
        var removal = _game.Services.Effects.RegisteredEffects.OfType<LoseAllAbilitiesEffect>().Single();
        var after = (Permanent)_game.Enter(Alice, "Memnite");

        removal.StaticAbilityOf.Should().BeNull("a resolving ability created it (CR 611.2)");
        removal.Timestamp.Should().Be(removal.CreatedAt);
        (removal.Timestamp > before.Timestamp).Should().BeTrue();
        (removal.Timestamp < after.Timestamp).Should().BeTrue();
        LegacyBoard.Capture(_game.Game).Effects.Should().ContainSingle(e => e.Timestamp == removal.Timestamp);
    }

    // ---- 613.7c: a counter is stamped as it is put on ----

    /// <summary>Each counter is stamped as it is put on the object, and the counters of that kind
    /// already there take the new stamp. The board has the same stamps.</summary>
    [Fact]
    public async Task Rule613_7c_ACounter_IsStampedAsItIsPutOn_AndTheOthersOfItsKindWithIt()
    {
        var ravager = (Permanent)_game.Enter(Alice, "Arcbound Ravager");
        var fodder = (Permanent)_game.Enter(Alice, "Memnite");
        ravager.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1, "modular 1 (CR 702.43a)");
        var first = ravager.Counters.Since(CounterType.PlusOnePlusOne);
        (first > ravager.Timestamp).Should().BeTrue("the counter was put on it as it entered, after it was stamped");
        (first < fodder.Timestamp).Should().BeTrue();

        var sacrifice = ravager.Abilities.OfType<ActivatedAbility>().First(a => a is not IManaAbility);
        _game.Script(Alice).QueueTargets([fodder]);
        (await _game.ActivateAsync(Alice, sacrifice)).Should().BeTrue();
        await _game.ResolveAsync();

        ravager.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(2);
        var second = ravager.Counters.Since(CounterType.PlusOnePlusOne);
        (second > first).Should().BeTrue("CR 613.7c — a new stamp, for both counters");
        (second > fodder.Timestamp).Should().BeTrue();
        OnTheBoard(ravager).Counters.Should().ContainSingle()
            .Which.Should().Be(new CounterOnObject(CounterType.PlusOnePlusOne, 2, second));
        ravager.Counters.Since(CounterType.MinusOneMinusOne).Should().Be(default(Timestamp), "no counter, no stamp");
        View();
    }

    /// <summary>A keyword counter is a layer 6 effect with the counter's stamp (CR 122.1b): put
    /// on after "loses all abilities" it gives the keyword, put on before it does not.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Rule613_7c_AKeywordCounter_AppliesByWhenItWasPutOn(bool counterAfterRemoval)
    {
        var flying = new CounterType("Flying");
        var drowner = (Permanent)_game.Place(Alice, "Floodpits Drowner");
        if (!counterAfterRemoval) CountersService.Add(drowner, flying, 1);
        await TricksterAsync(drowner);
        if (counterAfterRemoval) CountersService.Add(drowner, flying, 1);

        var view = LegacyBoard.Capture(_game.Game).Compute();

        view[drowner.Ref].HasKeyword("Vigilance").Should().BeFalse("the removal applies");
        view[drowner.Ref].HasKeyword("Flying").Should().Be(counterAfterRemoval, "CR 613.7c");
    }

    // ---- 613.7d: an object is stamped as it enters a zone ----

    /// <summary>Every card of every zone has a stamp from the moment the game is built, and each
    /// zone change gives the new object a later one (CR 400.7).</summary>
    [Fact]
    public async Task Rule613_7d_AnObject_IsStampedAsItEntersEachZone()
    {
        var game = new TestGame(alice: new TestSeat(Deck: ["Island", "Island", "Island"]));
        var inLibrary = game.Alice.Zones.Library.GetCards().Cast<Card>().ToList();
        inLibrary.Should().OnlyContain(c => c.Timestamp != default, "a card is stamped as it enters the library");
        inLibrary.Select(c => c.Timestamp).Should().OnlyHaveUniqueItems();

        var bears = game.Place(game.Alice, "Grizzly Bears", ZoneType.Hand);
        var inGraveyard = game.Place(game.Alice, "Shock", ZoneType.Graveyard);
        var inHand = bears.Timestamp;
        (inHand > inLibrary.Max(c => c.Timestamp)).Should().BeTrue();
        (inGraveyard.Timestamp > inHand).Should().BeTrue();

        game.AddMana(game.Alice, "1G");
        (await game.CastAsync(game.Alice, bears)).Should().BeTrue();
        var onStack = bears.Timestamp;
        (onStack > inGraveyard.Timestamp).Should().BeTrue("the spell is a new object on the stack");
        await game.ResolveAsync();
        bears.Zone.Should().Be(ZoneType.Battlefield);
        var onBattlefield = bears.Timestamp;
        (onBattlefield > onStack).Should().BeTrue("the permanent is a new object");

        game.Services.Zones.MoveCard(bears, ZoneType.Battlefield, ZoneType.Exile);
        game.Services.Zones.MoveCard(bears, ZoneType.Exile, ZoneType.Battlefield, game.Alice);
        (bears.Timestamp > onBattlefield).Should().BeTrue("flickered: a new object with a new timestamp");

        var board = LegacyBoard.Capture(game.Game).Board;
        board.Objects.Should().OnlyContain(o => o.Timestamp != default, "the board has a stamp for every object, in every zone");
        board.Find(bears.Ref)!.Timestamp.Should().Be(bears.Timestamp);
        board.Find(inGraveyard.Ref)!.Timestamp.Should().Be(inGraveyard.Timestamp);
    }

    /// <summary>A card of a deck is stamped by its game as the game is set up, though it never
    /// enters its library. A run that brings its own clock stamps the set-up cards again, so
    /// no stamp of the clock the game was built with is compared with one of the run's.</summary>
    [Fact]
    public void Rule613_7d_ARunWithItsOwnClock_StampsTheSetUpCardsAgain()
    {
        var game = new TestGame(alice: new TestSeat(Deck: ["Island", "Island", "Island"]), bob: new TestSeat(Deck: ["Forest", "Forest"]));
        var setUp = game.Game.Players.SelectMany(p => p.Zones.Library.GetCards()).Cast<Card>().ToList();
        setUp.Should().HaveCount(5).And.OnlyContain(c => c.Timestamp != default);
        var builtWith = setUp.Select(c => c.Timestamp).ToList();
        var ofTheRun = new LogicalClock();
        for (var i = 0; i < 1000; i++) ofTheRun.NextOrder();

        game.Game.UseClock(ofTheRun);

        setUp.Select(c => c.Timestamp).Should().OnlyHaveUniqueItems()
            .And.OnlyContain(stamp => stamp > builtWith.Max(), "the run's clock stamped each of them again");
        var placed = game.Place(game.Alice, "Grizzly Bears", ZoneType.Hand);
        setUp.Should().OnlyContain(c => c.Timestamp < placed.Timestamp, "one clock orders every stamp of the game");
    }

    /// <summary>A token is stamped as it enters the battlefield, like any other object.</summary>
    [Fact]
    public void Rule613_7d_AToken_IsStampedAsItEnters()
    {
        var bears = (Permanent)_game.Enter(Alice, "Grizzly Bears");

        var token = Majik.Core.Tokens.TokenFactory.CreateTreasure(Alice, _game.Services.Zones);

        token.Zone.Should().Be(ZoneType.Battlefield);
        (token.Timestamp > bears.Timestamp).Should().BeTrue();
    }

    // ---- 613.7e: an Aura, Equipment or Fortification is stamped each time it becomes attached ----

    /// <summary>Shadowspear is older than the removal. Equipped after it, the Spear has a new
    /// timestamp and its keywords apply after the removal; the +1/+1 is layer 7c either way.</summary>
    [Fact]
    public async Task Rule613_7e_AnEquipment_IsStampedAsItBecomesAttached()
    {
        var spear = (Permanent)_game.Place(Alice, "Shadowspear");
        var bears = (Permanent)_game.Place(Alice, "Grizzly Bears");
        var entered = spear.Timestamp;
        await TricksterAsync(bears);
        var removal = _game.Services.Effects.RegisteredEffects.OfType<LoseAllAbilitiesEffect>().Single();
        (spear.Timestamp < removal.Timestamp).Should().BeTrue();

        await EquipAsync(spear, bears, "2");

        (spear.Timestamp > entered).Should().BeTrue("CR 613.7e");
        (spear.Timestamp > removal.Timestamp).Should().BeTrue();
        OnTheBoard(spear).Timestamp.Should().Be(spear.Timestamp);
        var view = View();
        view[bears.Ref].HasKeyword("Trample").Should().BeTrue("the Spear's grant is later than the removal");
        view[bears.Ref].HasKeyword("Lifelink").Should().BeTrue();
        (view[bears.Ref].Power, view[bears.Ref].Toughness).Should().Be((3, 3));
    }

    /// <summary>"Each time": equipped before the removal the Spear's keywords are removed, and
    /// they stay removed while it is on the creature. Moved to another creature and back, the
    /// Spear became attached to the first one again after the removal, so the keywords apply.
    /// The order is the attach's own, not the order the cards were built in.</summary>
    [Fact]
    public async Task Rule613_7e_AnEquipmentAttachedAgain_IsStampedAgain()
    {
        var bears = (Permanent)_game.Place(Alice, "Grizzly Bears");
        var memnite = (Permanent)_game.Place(Alice, "Memnite");
        var spear = (Permanent)_game.Place(Alice, "Shadowspear");
        await EquipAsync(spear, bears, "2");
        var first = spear.Timestamp;
        await TricksterAsync(bears);

        var removed = View();
        removed[bears.Ref].HasKeyword("Trample").Should().BeFalse("equipped before the removal (CR 613.7e)");
        removed[bears.Ref].HasKeyword("Lifelink").Should().BeFalse();
        (removed[bears.Ref].Power, removed[bears.Ref].Toughness).Should().Be((3, 3));

        await EquipAsync(spear, memnite, "2");
        var second = spear.Timestamp;
        await EquipAsync(spear, bears, "2");

        (second > first).Should().BeTrue();
        (spear.Timestamp > second).Should().BeTrue("a new timestamp each time it becomes attached");
        var again = View();
        again[bears.Ref].HasKeyword("Trample").Should().BeTrue("attached again after the removal");
        again[bears.Ref].HasKeyword("Lifelink").Should().BeTrue();
        again[memnite.Ref].HasKeyword("Trample").Should().BeFalse("the Spear is no longer on it");
    }

    // ---- 613.7g: a double-faced permanent is stamped each time it transforms ----

    /// <summary>Delver of Secrets transforms in its controller's upkeep: the same permanent
    /// (no zone change), with a new timestamp.</summary>
    [Fact]
    public async Task Rule613_7g_ATransformingPermanent_IsStampedAgain()
    {
        var game = new TestGame(alice: new TestSeat(Deck: ["Lightning Bolt", "Island"]));
        var delver = (Permanent)game.Place(game.Alice, "Delver of Secrets");
        var other = (Permanent)game.Enter(game.Alice, "Memnite");
        var entered = delver.Timestamp;
        var reference = delver.Ref;
        game.Script(game.Alice).QueueYesNo(true);

        game.SetTurn(game.Alice, StepStateType.Untap, turn: 3);
        await game.BeginStepAsync(StepStateType.Upkeep);

        delver.MdfcState!.IsBackFace.Should().BeTrue("it revealed an instant and transformed");
        delver.Ref.Should().Be(reference, "the same object: transforming is no zone change (CR 712.18)");
        (delver.Timestamp > entered).Should().BeTrue("CR 613.7g");
        (delver.Timestamp > other.Timestamp).Should().BeTrue();
        LegacyBoard.Capture(game.Game).Board.Find(delver.Ref)!.Timestamp.Should().Be(delver.Timestamp);
    }

    // ---- 613.7n: an object's own static ability before an effect created with it ----

    /// <summary>An object is stamped as it enters, before anything can create an effect on it: the
    /// effect a spell or ability creates for a permanent it has just put onto the battlefield is
    /// the later one (CR 611.2e, 613.7n). No two stamps of a game are equal, so the order never
    /// falls to a tie-break.</summary>
    [Fact]
    public async Task Rule613_7n_AnEffectCreatedForAnObjectThatJustEntered_IsLaterThanTheObject()
    {
        var lord = (Permanent)_game.Enter(Alice, "Lord of Atlantis");
        var ofTheLord = _game.Services.Effects.RegisteredEffects.Where(e => ReferenceEquals(e.StaticAbilityOf, lord)).ToList();
        await TricksterAsync(lord);
        var created = _game.Services.Effects.RegisteredEffects.OfType<LoseAllAbilitiesEffect>().Single();

        ofTheLord.Should().NotBeEmpty();
        ofTheLord.Should().OnlyContain(e => e.Timestamp < created.Timestamp);
        var stamps = LegacyBoard.Capture(_game.Game).Board.Objects.Select(o => o.Timestamp)
            .Concat(_game.Services.Effects.RegisteredEffects.Select(e => e.CreatedAt)).ToList();
        stamps.Should().OnlyHaveUniqueItems("the authority gives every stamp a place of its own");
    }

    // ---- The authority itself ----

    /// <summary>The game owns the authority, and a simulated copy has its own, which goes on from
    /// the same moment and never advances the game's.</summary>
    [Fact]
    public void TheGameOwnsItsAuthority_AndACopyHasItsOwn()
    {
        var bears = (Permanent)_game.Enter(Alice, "Grizzly Bears");
        _game.Game.Timestamps.Should().BeSameAs(_game.Game.Timestamps);
        TimestampAuthority.For(bears).Should().BeSameAs(_game.Game.Timestamps);

        var copy = GameBuilder.BuildCopy(_game.Game.Players);
        var copied = (Permanent)copy.Game.TryGet(bears.Ref)!;
        copied.Timestamp.Should().Be(bears.Timestamp, "the copy starts with the game's stamps");
        copy.Game.Timestamps.Should().NotBeSameAs(_game.Game.Timestamps);

        using (copy.Game.EnterScope())
            copy.Game.Services.Zones.MoveCard(copied, ZoneType.Battlefield, ZoneType.Graveyard);
        copied.Timestamp.Should().NotBe(bears.Timestamp);
        (copied.Timestamp > bears.Timestamp).Should().BeTrue("what moves in the copy is stamped by the copy's authority");
        bears.Zone.Should().Be(ZoneType.Battlefield, "the game did not move");

        _game.Services.Zones.MoveCard(bears, ZoneType.Battlefield, ZoneType.Graveyard);
        bears.Timestamp.Should().Be(copied.Timestamp, "the copy went on from the same moment and did not advance the game's clock");
    }
}
