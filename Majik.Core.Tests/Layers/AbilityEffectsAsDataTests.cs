using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Layers.Legacy;
using Majik.Core.Simulation;
using Majik.Core.Targeting;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Layers;

/// <summary>
/// #4590 — the engine's keyword and "loses all abilities" effects are data
/// (<see cref="AbilityEffects"/>). The legacy service, which still answers the
/// game, applies the same definitions the layer engine reads, so the two are
/// held to each other here until the switch (6.10, #4592).
/// </summary>
[Trait("Category", "LayerEngine")]
public sealed class AbilityEffectsAsDataTests : IDisposable
{
    private readonly TestGame _game = new();

    public void Dispose() => _game.Dispose();

    [Fact]
    public void EveryAbilityEffect_GivesTheSameKeywordsInTheViewAsInTheGame()
    {
        var elf = Place("Elf", "Flying", "Reach");
        var other = Place("Other", "Flying");
        var druid = Place("Druid");
        var sphinx = Place("Sphinx");
        var banner = _game.Place(_game.Alice, new Enchantment("Banner", "{2}"));
        var hammer = _game.Place(_game.Alice, new Artifact("Hammer", "{1}"));
        var rock = _game.Place(_game.Alice, new Artifact("Rock", "{1}"));
        hammer.AttachTo(elf);
        _game.SetTurn(_game.Alice);
        LiveAttack.Declare(_game.Alice, _game.Bob, other);

        using var scope = _game.Game.EnterScope();
        var effects = _game.Services.Effects;
        effects.Register(AbilityEffects.AttachedLoses(hammer, "Flying"));
        effects.Register(AbilityEffects.AttackingCreaturesYouControlHave(banner, "First strike"));
        effects.Register(AbilityEffects.HasDuringYourTurn(druid, "Deathtouch"));
        effects.Register(AbilityEffects.HasWhileUntapped(druid, "Hexproof"));
        effects.Register(AbilityEffects.HasWhileYouHaveCastNoSpell(sphinx, "Hexproof"));
        effects.Register(AbilityEffects.GrantUntilEndOfTurn(elf, "Trample"));
        effects.Register(AbilityEffects.GrantUntilEndOfTurn(rock, "Indestructible"));
        effects.Register(AbilityEffects.RemoveUntilEndOfTurn(elf, "Reach"));
        effects.Register(AbilityEffects.Grant(druid, "Haste"));
        effects.Register(AbilityEffects.GrantUntilNextTurnOf(sphinx, _game.Alice, "Vigilance", "Reach"));
        effects.Register(AbilityEffects.RemoveUntilNextTurnOf(other, "Flying", _game.Alice));
        effects.Register(AbilityEffects.GrantUntilYouLoseControl(elf, "Haste", _game.Alice));
        effects.Register(AbilityEffects.AnimatedKeyword(other, "Menace", untilEndOfTurn: true));

        Compare(elf, "Trample", "Haste");
        Compare(other, "First strike", "Menace");
        Compare(druid, "Deathtouch", "Hexproof", "Haste");
        Compare(sphinx, "Hexproof", "Vigilance", "Reach");
        Compare(rock, "Indestructible");
    }

    [Fact]
    public void Rule613_7_ARemovalTakesWhatIsEarlier_AndALaterGrantStays()
    {
        var bear = Place("Bear", "Flying");

        using var scope = _game.Game.EnterScope();
        var effects = _game.Services.Effects;
        effects.Register(AbilityEffects.GrantUntilEndOfTurn(bear, "Trample"));
        effects.Register(AbilityEffects.LoseAllUntilEndOfTurn(bear));
        effects.Register(AbilityEffects.GrantUntilEndOfTurn(bear, "Haste"));

        Compare(bear, "Haste");
        effects.ExpireEndOfTurn();
        Compare(bear, "Flying");
    }

    [Fact]
    public void YouHaveCastNoSpell_ReadsTheSameFromTheGameAsFromTheView_OnceASpellIsCast()
    {
        var sphinx = Place("Sphinx");
        using var scope = _game.Game.EnterScope();
        _game.Services.Effects.Register(AbilityEffects.HasWhileYouHaveCastNoSpell(sphinx, "Hexproof"));
        Compare(sphinx, "Hexproof");

        _game.Alice.RecordSpellCast();
        _game.Services.Effects.BumpGeneration();

        Compare(sphinx);
    }

    /// <summary>A simulated copy (the bot's search) has the effects, bound to its own
    /// objects and players: "until you lose control" asks about the copy's player.</summary>
    [Fact]
    public void ASimulatedCopy_HasTheEffects_BoundToItsOwnObjectsAndPlayers()
    {
        var bear = Place("Bear", "Flying");
        var drake = Place("Drake", "Flying");
        using var scope = _game.Game.EnterScope();
        var effects = _game.Services.Effects;
        effects.Register(AbilityEffects.GrantUntilEndOfTurn(bear, "Trample"));
        effects.Register(AbilityEffects.GrantUntilYouLoseControl(bear, "Haste", _game.Alice));
        effects.Register(AbilityEffects.LoseAll(drake));

        var copy = GameStateCloner.Clone([_game.Alice, _game.Bob]);

        var copiedBear = (Creature)copy.CardMap[bear.InstanceId];
        var copiedDrake = (Creature)copy.CardMap[drake.InstanceId];
        copiedBear.ActiveEffects!.EffectiveKeywords(copiedBear).Should().BeEquivalentTo("Flying", "Trample", "Haste");
        copiedDrake.ActiveEffects!.EffectiveKeywords(copiedDrake).Should().BeEmpty();
    }

    /// <summary>The engine's keyword effects are definitions. What is left in layer 6 as a class
    /// is listed with the item that ports it; a card factory's own classes are step 6.9 (#4591).</summary>
    [Fact]
    public void NoEngineClass_IsALayer6Effect_BeyondTheListed()
    {
        var declares = new Regex(@"override\s+Layer\s+Layer\b[^;{]*(=>|\{)[^;]*Layer\.Abilities");
        var offenders = Ratchet.Working.Files("Majik.Core")
            .Where(f => f.EndsWith(".cs", StringComparison.Ordinal) && !f.Contains("/CardData/Factories/", StringComparison.Ordinal))
            .Where(f => declares.IsMatch(Ratchet.Working.Read(f) ?? string.Empty))
            .Select(f => Path.GetFileNameWithoutExtension(f));

        offenders.Should().BeEquivalentTo(
            [
                // Abilities that are not keywords, #5159.
                "GrantAbilityEffect",
                "GrantAbilityToGroupStaticEffect",
                // They change no characteristic (CR 613.11), #5160.
                "ActivationRestrictionEffect",
                "CantBeBlockedExceptByEffect",
                "CombatRestrictionEffect",
                "LeoninArbiterSearchRestrictionEffect",
                "PlayerHexproofUntilEndOfTurnEffect",
                "SaddledEffect",
                "UntilNextTurnTeardownEffect",
            ],
            "write a keyword effect with AbilityEffects, which makes data the layer engine reads");
        declares.IsMatch("public override Layer Layer => Layer.Abilities;").Should().BeTrue("the scan finds one");
    }

    private void Compare(Permanent permanent, params string[] expected)
    {
        var view = LegacyBoard.Capture(_game.Game).Compute();
        view[permanent.Ref].Keywords.Distinct(StringComparer.OrdinalIgnoreCase)
            .Should().BeEquivalentTo(expected, $"the view's keywords of {permanent.Name}");
        _game.Services.Effects.EffectiveKeywords(permanent)
            .Should().BeEquivalentTo(expected, $"the game's keywords of {permanent.Name}");
    }

    private Creature Place(string name, params string[] keywords)
    {
        var creature = new Creature(name, "{1}{G}", 2, 2);
        foreach (var keyword in keywords)
            creature.AddAbility(new KeywordAbility(keyword, creature, _game.Alice));
        return _game.Place(_game.Alice, creature);
    }
}
