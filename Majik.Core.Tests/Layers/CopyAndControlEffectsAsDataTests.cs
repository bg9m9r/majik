using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Layers.Legacy;
using Majik.Core.Simulation;
using Majik.Core.ValueObjects;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Layers;

/// <summary>
/// #5158 — the engine's copy (layer 1) and control (layer 2) effects are data
/// (<see cref="CopyEffects"/>, <see cref="ControlEffects"/>). The legacy service,
/// which still answers the game, applies the same definitions the layer engine
/// reads, so the two are held to each other here until the switch (6.10, #4592).
/// </summary>
[Trait("Category", "LayerEngine")]
[Trait("Category", "Guard")]
public sealed class CopyAndControlEffectsAsDataTests : IDisposable
{
    private readonly TestGame _game = new();

    public void Dispose() => _game.Dispose();

    [Fact]
    public void EveryCopyAndControlEffect_GivesTheSameBoardInTheViewAsInTheGame()
    {
        var legend = _game.Place(_game.Alice, new Creature(
            "Legend", "{2}{W}", 3, 4,
            subtypes: [CardSubtype.Human], supertypes: [CardSupertype.Legendary]));
        legend.AddAbility(new KeywordAbility("Flying", legend, _game.Alice));
        var clone = Bear("Clone");
        var land = _game.Place(_game.Alice, new Land("Field"));
        var relic = _game.Place(_game.Alice, new Artifact("Relic", "{3}"));
        var taken = Bear("Taken");
        var borrowed = Bear("Borrowed");
        var held = Bear("Held");
        var holder = Bear("Holder");

        using var scope = _game.Game.EnterScope();
        var effects = _game.Services.Effects;
        CopyEffects.RegisterCopy(effects, clone, legend, except: new CopyExceptions(
            Name: "Double", PowerToughness: (5, 5),
            AddTypes: [CardType.Artifact], AddSubtypes: [CardSubtype.Illusion],
            RemoveSupertypes: [CardSupertype.Legendary]));
        CopyEffects.RegisterCopy(effects, land, relic, expiresAtEndOfTurn: true);
        effects.Register(ControlEffects.Gain(taken, _game.Bob));
        effects.Register(ControlEffects.GainUntilEndOfTurn(borrowed, _game.Bob));
        effects.Register(ControlEffects.GainWhileOnBattlefield(held, _game.Bob, holder));

        Compare(clone, "Double", _game.Alice, (5, 5), "Flying");
        Types(clone, CardType.Creature, CardType.Artifact);
        Subtypes(clone, CardSubtype.Human, CardSubtype.Illusion);
        Supertypes(clone);
        Compare(land, "Relic", _game.Alice, null);
        Types(land, CardType.Artifact);
        Compare(taken, "Taken", _game.Bob, (2, 2));
        Compare(borrowed, "Borrowed", _game.Bob, (2, 2));
        Compare(held, "Held", _game.Bob, (2, 2));

        effects.ExpireEndOfTurn();
        _game.Services.Zones.MoveCard(holder, Majik.Core.Zones.ZoneType.Battlefield, Majik.Core.Zones.ZoneType.Graveyard);
        effects.Prune();

        Compare(land, "Field", _game.Alice, null);
        Compare(taken, "Taken", _game.Bob, (2, 2));
        Compare(borrowed, "Borrowed", _game.Alice, (2, 2));
        Compare(held, "Held", _game.Alice, (2, 2));
    }

    [Fact]
    public void Rule613_7_TheLatestControlEffectWins_AndTheyEndInAnyOrder()
    {
        var bear = Bear("Bear");
        using var scope = _game.Game.EnterScope();
        var effects = _game.Services.Effects;
        var first = ControlEffects.Gain(bear, _game.Bob);
        var second = ControlEffects.Gain(bear, _game.Alice);
        effects.Register(first);
        effects.Register(second);
        Compare(bear, "Bear", _game.Alice, (2, 2));

        effects.Unregister(second);
        Compare(bear, "Bear", _game.Bob, (2, 2));
        effects.Unregister(first);
        Compare(bear, "Bear", _game.Alice, (2, 2));
    }

    /// <summary>CR 707.2 — counters and other effects are not copiable, and the values are
    /// those of the moment the copy is made.</summary>
    [Fact]
    public void Rule707_2_ACopyHasThePrintedValues_NotWhatEffectsDidToTheOriginal()
    {
        var original = Bear("Original");
        var clone = Bear("Clone");
        using var scope = _game.Game.EnterScope();
        var effects = _game.Services.Effects;
        original.Counters.Add(CounterType.PlusOnePlusOne, 2);
        effects.Register(PtEffects.PumpUntilEndOfTurn(original, 3, 3));
        effects.Register(TypeEffects.AddSubtype(original, CardSubtype.Zombie));
        effects.Register(AbilityEffects.GrantUntilEndOfTurn(original, "Trample"));

        CopyEffects.RegisterCopy(effects, clone, original);
        original.AddAbility(new KeywordAbility("Flying", original, _game.Alice));

        Compare(clone, "Original", _game.Alice, (2, 2));
        Subtypes(clone);
    }

    /// <summary>CR 707.3 — what copies a copy takes the copied values, exceptions included.</summary>
    [Fact]
    public void Rule707_3_ACopyOfACopy_HasTheCopiedValuesAndExceptions()
    {
        var original = Bear("Original");
        original.AddAbility(new KeywordAbility("Flying", original, _game.Alice));
        var first = Bear("First");
        var second = Bear("Second");
        using var scope = _game.Game.EnterScope();
        var effects = _game.Services.Effects;
        CopyEffects.RegisterCopy(effects, first, original,
            except: new CopyExceptions(AddTypes: [CardType.Artifact]));

        CopyEffects.RegisterCopy(effects, second, first);

        Compare(second, "Original", _game.Alice, (2, 2), "Flying");
        Types(second, CardType.Creature, CardType.Artifact);
    }

    /// <summary>CR 707.2, 708.2a — face-down status is part of the copiable values.</summary>
    [Fact]
    public void Rule707_2_ACopyOfAFaceDownPermanent_IsANamelessColourlessTwoTwo()
    {
        var hidden = _game.Place(_game.Alice, new Creature(
            "Hidden", "{4}{R}", 6, 6, subtypes: [CardSubtype.Dragon]));
        hidden.AddAbility(new KeywordAbility("Flying", hidden, _game.Alice));
        var clone = Bear("Clone");
        using var scope = _game.Game.EnterScope();
        var effects = _game.Services.Effects;
        hidden.MarkFaceDown();

        CopyEffects.RegisterCopy(effects, clone, hidden);
        hidden.TurnFaceUp();

        Compare(clone, "", _game.Alice, (2, 2));
        Types(clone, CardType.Creature);
        Subtypes(clone);
        effects.Compute(clone).Colors.Should().BeEmpty();
        effects.Compute(clone).ManaCost.Should().BeEmpty();
    }

    /// <summary>CR 613.2b — face-down status applies after a copy effect (layer 1b).</summary>
    [Fact]
    public void Rule613_2b_AFaceDownPermanentThatBecomesACopy_ShowsItOnceTurnedFaceUp()
    {
        var original = _game.Place(_game.Alice, new Creature("Original", "{4}{R}", 6, 6));
        original.AddAbility(new KeywordAbility("Flying", original, _game.Alice));
        var hidden = Bear("Hidden");
        using var scope = _game.Game.EnterScope();
        var effects = _game.Services.Effects;
        hidden.MarkFaceDown();

        CopyEffects.RegisterCopy(effects, hidden, original);

        effects.EffectiveKeywords(hidden).Should().BeEmpty();
        LegacyBoard.Capture(_game.Game).Compute()[hidden.Ref].Keywords.Should().BeEmpty();

        hidden.TurnFaceUp();
        Compare(hidden, "Original", _game.Alice, (6, 6), "Flying");
    }

    [Fact]
    public void Rule613_4a_ACopiedCharacteristicDefiningAbility_AppliesInTheViewToo()
    {
        var goyf = _game.Place(_game.Alice, new Creature("Counter", "{1}{G}", 0, 1));
        goyf.DefinePowerToughness(new CharacteristicPowerToughness(
            static c => c.Self.Counters.Count(CounterType.Charge),
            static c => c.Self.Counters.Count(CounterType.Charge) + 1));
        var clone = Bear("Clone");
        using var scope = _game.Game.EnterScope();
        CopyEffects.RegisterCopy(_game.Services.Effects, clone, goyf);

        clone.Counters.Add(CounterType.Charge, 3);

        Compare(clone, "Counter", _game.Alice, (3, 4));
    }

    /// <summary>CR 613.1 — "loses all abilities" is layer 6 and does not undo a copy.</summary>
    [Fact]
    public void Rule613_1_LosingAllAbilities_DoesNotUndoTheCopy()
    {
        var original = _game.Place(_game.Alice, new Creature("Original", "{4}{R}", 6, 6));
        original.AddAbility(new KeywordAbility("Flying", original, _game.Alice));
        var clone = Bear("Clone");
        using var scope = _game.Game.EnterScope();
        var effects = _game.Services.Effects;
        CopyEffects.RegisterCopy(effects, clone, original);

        effects.Register(AbilityEffects.LoseAllUntilEndOfTurn(clone));

        Compare(clone, "Original", _game.Alice, (6, 6));
    }

    /// <summary>A simulated copy (the bot's search) has the effects, bound to its own objects
    /// and players: a control effect that ends there gives its own permanent back to its own
    /// player.</summary>
    [Fact]
    public void ASimulatedCopy_HasTheEffects_BoundToItsOwnObjectsAndPlayers()
    {
        var original = _game.Place(_game.Alice, new Creature("Original", "{4}{R}", 6, 6));
        var clone = Bear("Clone");
        var borrowed = Bear("Borrowed");
        var held = Bear("Held");
        var holder = Bear("Holder");
        var twice = Bear("Twice");
        using var scope = _game.Game.EnterScope();
        var effects = _game.Services.Effects;
        CopyEffects.RegisterCopy(effects, clone, original);
        effects.Register(ControlEffects.GainUntilEndOfTurn(borrowed, _game.Bob));
        effects.Register(ControlEffects.GainWhileOnBattlefield(held, _game.Bob, holder));
        effects.Register(ControlEffects.Gain(twice, _game.Bob));
        effects.Register(ControlEffects.GainUntilEndOfTurn(twice, _game.Alice));
        // A creature that has been its controller's since their last turn.
        borrowed.ClearSummoningSickness();

        var copy = GameStateCloner.Clone([_game.Alice, _game.Bob]);

        Creature Copied(Creature live) => (Creature)copy.CardMap[live.InstanceId];
        var alice = copy.PlayerMap[_game.Alice];
        var bob = copy.PlayerMap[_game.Bob];
        var copiedEffects = Copied(clone).ActiveEffects!;
        Copied(clone).Power.Should().Be(6);
        copiedEffects.Compute(Copied(clone)).Name.Should().Be("Original");
        Copied(borrowed).Controller.Should().BeSameAs(bob);
        Copied(borrowed).HasSummoningSickness.Should().BeFalse("making the copy changes no controller");
        Copied(held).Controller.Should().BeSameAs(bob);
        Copied(twice).Controller.Should().BeSameAs(alice);

        copiedEffects.ExpireEndOfTurn();
        copiedEffects.Prune();
        Copied(borrowed).Controller.Should().BeSameAs(alice);
        Copied(twice).Controller.Should().BeSameAs(bob, "the effect that is left gives it (CR 613.7)");
        Copied(held).Controller.Should().BeSameAs(bob, "the copy's holder is still there");

        var copiedHolder = Copied(holder);
        copiedHolder.Controller!.Game!.Services.Zones.MoveCard(
            copiedHolder, Majik.Core.Zones.ZoneType.Battlefield, Majik.Core.Zones.ZoneType.Graveyard);
        copiedEffects.Prune();
        Copied(held).Controller.Should().BeSameAs(alice);

        borrowed.Controller.Should().BeSameAs(_game.Bob, "the live game is untouched");
        held.Controller.Should().BeSameAs(_game.Bob);
    }

    /// <summary>The engine's copy, control and text effects are definitions; a card factory's
    /// own classes are step 6.9 (#4591).</summary>
    [Fact]
    public void NoEngineClass_IsACopyControlOrTextEffect()
    {
        var declares = new Regex(@"override\s+Layer\s+Layer\b[^;{]*(=>|\{)[^;]*Layer\.(Copy|Control|Text)\b");
        var offenders = Ratchet.Working.Files("Majik.Core")
            .Where(f => f.EndsWith(".cs", StringComparison.Ordinal) && !f.Contains("/CardData/Factories/", StringComparison.Ordinal))
            .Where(f => declares.IsMatch(Ratchet.Working.Read(f) ?? string.Empty))
            .Select(f => Path.GetFileNameWithoutExtension(f));

        offenders.Should().BeEmpty("write the effect with CopyEffects or ControlEffects, which make data the layer engine reads");
        declares.IsMatch("public override Layer Layer => Layer.Copy;").Should().BeTrue("the scan finds one");
        declares.IsMatch("public sealed override Layer Layer => Layer.Control;").Should().BeTrue("the scan finds one");
        declares.IsMatch("public override Layer Layer => Layer.Text;").Should().BeTrue("the scan finds one");
    }

    private void Compare(
        Permanent permanent, string name, Majik.Core.Players.Player controller,
        (int Power, int Toughness)? numbers, params string[] keywords)
    {
        var view = LegacyBoard.Capture(_game.Game).Compute()[permanent.Ref];
        var effects = _game.Services.Effects;
        var game = effects.Compute(permanent);

        view.Name.Should().Be(name, "the view's name");
        game.Name.Should().Be(name, "the game's name");
        view.Controller.Should().Be(controller.Ref, $"the view's controller of {name}");
        permanent.Controller.Should().BeSameAs(controller, $"the game's controller of {name}");
        view.Keywords.Distinct(StringComparer.OrdinalIgnoreCase).Should().BeEquivalentTo(keywords, $"the view's keywords of {name}");
        effects.EffectiveKeywords(permanent).Should().BeEquivalentTo(keywords, $"the game's keywords of {name}");
        view.Types.Should().BeEquivalentTo(game.Types, $"the types of {name}");
        view.Subtypes.Should().BeEquivalentTo(game.Subtypes, $"the subtypes of {name}");
        view.Supertypes.Should().BeEquivalentTo(game.Supertypes, $"the supertypes of {name}");
        view.Colors.Should().BeEquivalentTo(game.Colors, $"the colours of {name}");
        view.ManaCost.Should().Be(game.ManaCost, $"the mana cost of {name}");
        if (numbers is not { } expected) return;
        (view.Power, view.Toughness).Should().Be((expected.Power, expected.Toughness), $"the view's numbers of {name}");
        var creature = (CreatureCharacteristics)game;
        (creature.Power, creature.Toughness).Should().Be(expected, $"the game's numbers of {name}");
    }

    private void Types(Permanent permanent, params CardType[] expected) =>
        _game.Services.Effects.Compute(permanent).Types.Should().BeEquivalentTo(expected);

    private void Subtypes(Permanent permanent, params CardSubtype[] expected) =>
        _game.Services.Effects.Compute(permanent).Subtypes.Should().BeEquivalentTo(expected);

    private void Supertypes(Permanent permanent, params CardSupertype[] expected) =>
        _game.Services.Effects.Compute(permanent).Supertypes.Should().BeEquivalentTo(expected);

    private Creature Bear(string name) => _game.Place(_game.Alice, new Creature(name, "{1}{G}", 2, 2));
}
