using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.StateMachine;
using Majik.Core.Tokens;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Rules;

/// <summary>CR 310.11b, 704.5v, 712.11a. Defeating a Siege and casting its back.</summary>
public sealed class SiegeDefeatTests
{
    private const string Gobakhan = "Invasion of Gobakhan // Lightshield Array";
    private const string Alara = "Invasion of Alara // Awaken the Maelstrom";
    private const string Kylem = "Invasion of Kylem // Valor's Reach Tag Team";

    private static async Task<Battle> SiegeAsync(TestGame game, string name = Gobakhan) =>
        (Battle)await game.EnterAsync(game.Alice, name);

    private static void Hit(TestGame game, Permanent siege, int amount = 20)
    {
        var source = game.Place(game.Bob, new Creature("Damage source", "", 1, 1));
        using var scope = game.Game.EnterScope();
        DamageFunnel.Deal(siege, amount, source);
    }

    [Fact]
    public async Task DefeatingGobakhan_CastsLightshieldArray_AndItsSacrificeWorks()
    {
        using var game = new TestGame(alice: new(Deck: ["Plains"]));
        var siege = await SiegeAsync(game);
        var mine = game.Place(game.Alice, new Creature("Mine", "", 1, 1));
        var theirs = game.Place(game.Bob, new Creature("Theirs", "", 1, 1));
        siege.EffectiveAbilities.OfType<IActivatedAbility>().Should().BeEmpty();
        var casts = game.Record<SpellCastEvent>();
        game.Script(game.Alice).QueueYesNo(true);

        Hit(game, siege, 3);
        await game.ResolveAsync();

        casts.Should().ContainSingle(e => ReferenceEquals(e.Spell.Card, siege));
        siege.Zone.Should().Be(ZoneType.Battlefield);
        siege.Name.Should().Be("Lightshield Array");
        CurrentTypes.HasType(siege, CardType.Enchantment).Should().BeTrue();
        CurrentTypes.HasType(siege, CardType.Battle).Should().BeFalse();

        var ability = siege.EffectiveAbilities.OfType<IActivatedAbility>().Single();
        (await game.ActivateAsync(game.Alice, ability)).Should().BeTrue();
        siege.Zone.Should().Be(ZoneType.Graveyard);
        await game.ResolveAsync();
        var late = game.Place(game.Alice, new Creature("Late", "", 1, 1));
        game.Services.Effects.Compute(mine).Keywords.Should().Contain(["Hexproof", "Indestructible"]);
        game.Services.Effects.Compute(theirs).Keywords.Should().NotContain(["Hexproof", "Indestructible"]);
        game.Services.Effects.Compute(late).Keywords.Should().NotContain(["Hexproof", "Indestructible"]);
        await game.RunTurnAsync(game.Alice);
        game.Services.Effects.Compute(mine).Keywords.Should().NotContain(["Hexproof", "Indestructible"]);
    }

    [Fact]
    public async Task Declined_TheCardStaysInExile_WithNoLaterPermission()
    {
        using var game = new TestGame();
        var siege = await SiegeAsync(game);
        game.Script(game.Alice).QueueYesNo(false);

        Hit(game, siege);
        await game.ResolveAsync();

        siege.Zone.Should().Be(ZoneType.Exile);
        siege.Name.Should().Be("Invasion of Gobakhan");
        game.AddMana(game.Alice, "{W}{W}{W}{W}");
        (await game.CastAsync(game.Alice, siege)).Should().BeFalse();
        siege.Zone.Should().Be(ZoneType.Exile);
    }

    [Fact]
    public async Task RedirectedExile_OffersNoCast()
    {
        using var game = new TestGame();
        var siege = await SiegeAsync(game);
        game.Services.Replacements.Register(new ToTheGraveyardInstead(siege));
        game.Script(game.Alice).QueueYesNo(true);
        var casts = game.Record<SpellCastEvent>();

        Hit(game, siege);
        await game.ResolveAsync();

        siege.Zone.Should().Be(ZoneType.Graveyard);
        casts.Should().BeEmpty();
    }

    [Fact]
    public async Task ATokenSiege_IsExiled_AndCannotBeCast()
    {
        using var game = new TestGame();
        var siege = await SiegeAsync(game);
        var context = new ResolutionContext(game.Alice, null, game.Context(), []);
        Permanent token;
        using (game.Game.EnterScope())
            token = (await TokenFactory.CreateCopiesAsync(siege, game.Alice, context)).Single();
        game.Script(game.Alice).QueueYesNo(true);
        var casts = game.Record<SpellCastEvent>();

        Hit(game, token);
        await game.ResolveAsync();

        token.Zone.Should().NotBe(ZoneType.Battlefield);
        casts.Should().BeEmpty();
        siege.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    public async Task ASingleFacedCopyOfASiege_IsExiled_AndCannotBeCast()
    {
        using var game = new TestGame();
        var siege = await SiegeAsync(game);
        var bears = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        using (game.Game.EnterScope()) CopyEffects.RegisterCopy(game.Services.Effects, bears, siege);
        using (game.Game.EnterScope()) CountersService.Add(bears, CounterType.Defense, 3);
        game.Script(game.Alice).QueueYesNo(true);
        var casts = game.Record<SpellCastEvent>();

        bears.IsBattle.Should().BeTrue();
        CurrentTypes.HasSubtype(bears, CardSubtype.Siege).Should().BeTrue();
        Hit(game, bears);
        game.Services.Triggers.PendingCount.Should().Be(1);
        await game.ResolveAsync();

        bears.Zone.Should().Be(ZoneType.Exile);
        casts.Should().BeEmpty();
    }

    [Fact]
    public async Task ASiegeThatHasLostItsAbilities_HasNoDefeatTrigger()
    {
        using var game = new TestGame();
        var siege = await SiegeAsync(game);
        using (game.Game.EnterScope())
            game.Services.Effects.Register(AbilityEffects.LoseAllUntilEndOfTurn(siege));

        Hit(game, siege);
        game.Services.Triggers.PendingCount.Should().Be(0);
        await game.ResolveAsync();

        siege.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public async Task ACounteredTrigger_LeavesTheSiegeToTheStateBasedAction()
    {
        using var game = new TestGame();
        var siege = await SiegeAsync(game);
        var obstructionist = game.Place(game.Bob, "Nimble Obstructionist", ZoneType.Hand);
        game.AddMana(game.Bob, "{U}{U}{U}");
        Hit(game, siege);
        using (game.Game.EnterScope()) game.Services.Triggers.PutPendingTriggersOnStack(game.Alice);
        var trigger = game.Services.Stack.GetAll().Single();
        var cycling = obstructionist.Abilities.OfType<IActivatedAbility>().Single();
        game.Script(game.Bob).QueueTargets([trigger]);

        (await game.ActivateAsync(game.Bob, cycling)).Should().BeTrue();
        await game.ResolveAsync();

        siege.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public async Task DefenseRestoredInResponse_TheTriggerStillResolves()
    {
        using var game = new TestGame();
        var siege = await SiegeAsync(game);
        Hit(game, siege);
        using (game.Game.EnterScope()) CountersService.Add(siege, CounterType.Defense, 2);
        game.Script(game.Alice).QueueYesNo(false);

        await game.ResolveAsync();

        siege.Zone.Should().Be(ZoneType.Exile);
    }

    [Fact]
    public async Task AControlChangeAfterTheTrigger_TheTriggeringControllerCasts()
    {
        using var game = new TestGame();
        var siege = await SiegeAsync(game);
        Hit(game, siege);
        using (game.Game.EnterScope()) siege.ChangeController(game.Bob);
        game.Script(game.Alice).QueueYesNo(true);
        var casts = game.Record<SpellCastEvent>();

        await game.ResolveAsync();

        casts.Single().Spell.Controller.Should().BeSameAs(game.Alice);
        siege.Controller.Should().BeSameAs(game.Alice);
    }

    [Fact]
    public async Task ASiegeStolenBeforeItsDefeat_BelongsToTheThief()
    {
        using var game = new TestGame(carol: new(), dave: new());
        game.Script(game.Alice).QueueChoice(_ => [game.Bob]);
        var siege = await SiegeAsync(game);
        using (game.Game.EnterScope()) siege.ChangeController(game.Carol);
        game.Script(game.Carol).QueueChoice(_ => [game.Bob]);
        game.CheckStateBasedActions();
        game.Script(game.Carol).QueueYesNo(true);
        var casts = game.Record<SpellCastEvent>();

        Hit(game, siege);
        await game.ResolveAsync();

        casts.Single().Spell.Controller.Should().BeSameAs(game.Carol);
        siege.Controller.Should().BeSameAs(game.Carol);
        siege.Owner.Should().BeSameAs(game.Alice);
    }

    [Fact]
    public async Task ABlinkInResponse_MakesANewObjectTheTriggerLeavesAlone()
    {
        using var game = new TestGame();
        var siege = await SiegeAsync(game);
        Hit(game, siege);
        game.Leave(siege, ZoneType.Exile);
        using (game.Game.EnterScope())
        {
            await game.Services.Zones.MoveCardAsync(siege, ZoneType.Exile, ZoneType.Battlefield,
                new ResolutionContext(game.Alice, null, game.Context(), []), game.Alice);
        }
        var casts = game.Record<SpellCastEvent>();
        game.Script(game.Alice).QueueYesNo(true);

        await game.ResolveAsync();

        siege.Zone.Should().Be(ZoneType.Battlefield);
        siege.Counters.Count(CounterType.Defense).Should().Be(3);
        casts.Should().BeEmpty();
    }

    [Fact]
    public async Task RemoveAllCounters_AndACounterCost_BothDefeat()
    {
        using var game = new TestGame();
        var first = await SiegeAsync(game);
        var hexmage = (Permanent)game.Place(game.Bob, "Vampire Hexmage");
        var remove = hexmage.EffectiveAbilities.OfType<IActivatedAbility>().Single();
        game.Script(game.Alice).QueueYesNo(false);
        (await game.ActivateAsync(game.Bob, remove, first)).Should().BeTrue();
        await game.ResolveAsync();
        first.Zone.Should().Be(ZoneType.Exile);

        var second = await SiegeAsync(game);
        using (game.Game.EnterScope())
            Majik.Core.Costs.AdditionalCost.RemoveCounters(second, CounterType.Defense, 3).Pay(game.Alice);
        game.Services.Triggers.PendingCount.Should().Be(1);
    }

    [Fact]
    public async Task TwoSiegesDefeatedAtOnce_EachIsOffered()
    {
        using var game = new TestGame();
        var first = await SiegeAsync(game);
        var second = await SiegeAsync(game, "Invasion of Zendikar // Awakened Skyclave");
        game.Script(game.Alice).QueueYesNo(true);
        game.Script(game.Alice).QueueYesNo(true);
        var casts = game.Record<SpellCastEvent>();

        Hit(game, first);
        Hit(game, second);
        game.Services.Triggers.PendingCount.Should().Be(2);
        await game.ResolveAsync();

        casts.Should().HaveCount(2);
        first.Zone.Should().Be(ZoneType.Battlefield);
        second.Zone.Should().Be(ZoneType.Battlefield);
        second.Name.Should().Be("Awakened Skyclave");
    }

    [Fact]
    public async Task InCombatAgainstSeveralDefenders_TheDefeatedSiegeIsCast()
    {
        using var game = new TestGame(alice: new(Deck: ["Plains"]), carol: new(), dave: new());
        game.Script(game.Alice).QueueChoice(_ => [game.Carol]);
        var siege = await SiegeAsync(game);
        var atSiege = game.Place(game.Alice, new Creature("Siege attacker", "", 4, 4));
        var atBob = game.Place(game.Alice, new Creature("Bob attacker", "", 2, 2));
        var atDave = game.Place(game.Alice, new Creature("Dave attacker", "", 1, 1));
        game.Script(game.Alice).QueueChoice(_ => [game.Carol]);
        var other = await SiegeAsync(game, "Invasion of Zendikar // Awakened Skyclave");
        game.Services.Triggers.Withdraw(game.Services.Triggers.QueuedSince(0));
        var atOther = game.Place(game.Alice, new Creature("Second Siege attacker", "", 3, 3));
        game.Script(game.Alice).QueueAttackers(new CombatPlan(
            [new(atSiege, siege), new(atOther, other), new(atBob, game.Bob), new(atDave, game.Players[3])]));
        game.Script(game.Alice).QueueYesNo(true);
        game.Script(game.Alice).QueueYesNo(true);
        var casts = game.Record<SpellCastEvent>();
        var (bob, dave) = (game.Bob.LifeTotal, game.Players[3].LifeTotal);

        await game.RunTurnAsync(game.Alice);

        casts.Should().HaveCount(2);
        siege.Name.Should().Be("Lightshield Array");
        other.Name.Should().Be("Awakened Skyclave");
        game.Bob.LifeTotal.Should().Be(bob - 2);
        game.Players[3].LifeTotal.Should().Be(dave - 1);
    }

    [Theory]
    [InlineData("Invasion of Ikoria // Zilortha, Apex of Ikoria", "Zilortha, Apex of Ikoria", 2)]
    [InlineData("Invasion of New Phyrexia // Teferi Akosa of Zhalfir", "Teferi Akosa of Zhalfir", 2)]
    public async Task XInTheFrontsCost_IsZeroForTheBack(string name, string back, int manaValue)
    {
        using var game = new TestGame();
        var siege = await SiegeAsync(game, name);
        game.Script(game.Alice).QueueYesNo(true);
        var seen = new List<(string Name, int ManaValue, int? X)>();
        game.Services.EventBus.Subscribe<SpellCastEvent>(e =>
            seen.Add((e.Spell.Card.Name, Majik.Core.Rules.SpellManaValue.Of(e.Spell), e.Spell.ChosenX)));

        Hit(game, siege);
        await game.ResolveAsync();

        seen.Should().ContainSingle();
        seen[0].Name.Should().Be(back);
        seen[0].ManaValue.Should().Be(manaValue);
        (seen[0].X ?? 0).Should().Be(0);
        siege.Zone.Should().Be(ZoneType.Battlefield);
        siege.Name.Should().Be(back);
        // The back entered by the shared preparation: Teferi has its printed loyalty.
        siege.Counters.Count(CounterType.Loyalty).Should().Be(back.StartsWith("Teferi", StringComparison.Ordinal) ? 4 : 0);
    }

    // The bodies of these two sorceries are unread (#5525): proved up to the stack only.
    [Theory]
    [InlineData(Alara, "Awaken the Maelstrom", 5, 5)]
    [InlineData(Kylem, "Valor's Reach Tag Team", 4, 2)]
    public async Task ASorceryBack_IsCastWithItsOwnCharacteristics_AndItsCopyHasManaValueZero(
        string name, string back, int manaValue, int colors)
    {
        using var game = new TestGame();
        var siege = await SiegeAsync(game, name);
        game.Script(game.Alice).QueueYesNo(true);
        var seen = new List<(string Name, int ManaValue, int Colors, bool Sorcery, bool Copy)>();
        game.Services.EventBus.Subscribe<SpellCastEvent>(e =>
        {
            void Note(Majik.Core.Spells.Spell spell) => seen.Add((spell.Card.Name,
                Majik.Core.Rules.SpellManaValue.Of(spell), CardColors.GetColors(spell.Card).Count(),
                CurrentTypes.HasType(spell.Card, CardType.Sorcery), spell.IsCopy));
            var original = (Majik.Core.Spells.Spell)e.Spell;
            Note(original);
            Majik.Core.Services.SpellCopier.PushCopyOfTopSpell(game.Services.Stack, original);
            Note((Majik.Core.Spells.Spell)game.Services.Stack.Top!);
        });

        Hit(game, siege);
        await game.ResolveAsync();

        seen.Should().Equal((back, manaValue, colors, true, false), (back, 0, colors, true, true));
        siege.Zone.Should().Be(ZoneType.Graveyard);
        siege.Name.Should().Be(name.Split(" // ")[0]);
    }

    // CR 604.3: both wordings the pool prints about the face itself; "each permanent you control
    // is all colors" is another ability and gives its bearer nothing here.
    [Theory]
    [InlineData("Test Card", "Test Card is all colors.", 5)]
    [InlineData("Test Card", "Test Card is all colors. This ability doesn't affect its color identity.", 5)]
    [InlineData("Test Card", "Each nonland permanent you control is all colors.", 0)]
    public void AFaceThatSaysItIsAllColors_Is(string name, string text, int colours) =>
        new Majik.Core.Definitions.PrintedFace(name, "", default, default, default, OracleText: text)
            .ToCharacteristics().Colors.Should().HaveCount(colours);

    [Fact]
    public async Task ACopyOfAPermanentBackSpell_EntersAsAToken_WithNoManaValue()
    {
        using var game = new TestGame();
        var siege = await SiegeAsync(game);
        game.Script(game.Alice).QueueYesNo(true);
        game.Services.EventBus.Subscribe<SpellCastEvent>(e =>
            Majik.Core.Services.SpellCopier.PushCopyOfTopSpell(game.Services.Stack, (Majik.Core.Spells.Spell)e.Spell));

        Hit(game, siege);
        await game.ResolveAsync();

        var both = game.Alice.Zones.Battlefield.GetCards().Where(c => c.Name == "Lightshield Array").Cast<Permanent>().ToList();
        both.Should().HaveCount(2);
        var token = both.Single(p => p.IsToken);
        Majik.Core.Rules.SpellManaValue.Of(token).Should().Be(0);
        Majik.Core.Rules.SpellManaValue.Of(siege).Should().Be(2);
    }

    [Fact]
    public async Task ADoubleFacedPermanentSpellCopy_OfTheFront_CanBeDefeatedButNotCast()
    {
        using var game = new TestGame();
        var siege = game.Place(game.Alice, Gobakhan, ZoneType.Hand);
        game.AddMana(game.Alice, "{W}{W}");
        game.Services.EventBus.Subscribe<SpellCastEvent>(e =>
        {
            if (e.Spell.Card.Name == "Invasion of Gobakhan")
                Majik.Core.Services.SpellCopier.PushCopyOfTopSpell(game.Services.Stack, (Majik.Core.Spells.Spell)e.Spell);
        });
        (await game.CastAsync(game.Alice, siege)).Should().BeTrue();
        await game.ResolveAsync();
        var token = game.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Single(p => p.IsToken);
        token.Counters.Count(CounterType.Defense).Should().Be(3);
        game.Script(game.Alice).QueueYesNo(true);
        var casts = game.Record<SpellCastEvent>();

        Hit(game, token);
        await game.ResolveAsync();

        token.Zone.Should().NotBe(ZoneType.Battlefield);
        casts.Should().BeEmpty();
    }

    // CR 202.3b, 712.8e: a permanent that copies the back face has mana value 0, also when its own
    // card is double-faced; the cast card still counts its front face.
    [Theory]
    [InlineData("Grizzly Bears", false)]
    [InlineData("Invasion of Zendikar // Awakened Skyclave", false)]
    [InlineData("Invasion of Zendikar // Awakened Skyclave", true)]
    public async Task APermanentThatCopiesTheBack_HasManaValueZero(string name, bool backUp)
    {
        using var game = new TestGame();
        var siege = await SiegeAsync(game);
        game.Script(game.Alice).QueueYesNo(true);
        Hit(game, siege);
        await game.ResolveAsync();
        var copier = (Permanent)await game.EnterAsync(game.Alice, name);
        if (backUp)
        {
            game.Script(game.Alice).QueueYesNo(true);
            Hit(game, copier);
            await game.ResolveAsync();
            copier.GetEffectiveManaValue().Should().Be(4);
        }

        using (game.Game.EnterScope()) CopyEffects.RegisterCopy(game.Services.Effects, copier, siege);

        copier.GetEffectiveName().Should().Be("Lightshield Array");
        copier.GetEffectiveManaValue().Should().Be(0);
        siege.GetEffectiveManaValue().Should().Be(2);
    }

    // CR 800.4a, 800.4d.
    [Fact]
    public async Task AControllerWhoConcedesWhileTheTriggerWaits_CastsNothing()
    {
        using var game = new TestGame(carol: new(), dave: new());
        game.Script(game.Alice).QueueChoice(_ => [game.Bob]);
        var siege = await SiegeAsync(game);
        var casts = game.Record<SpellCastEvent>();
        Hit(game, siege);
        _ = game.Game.ConcedeWhenNextChecked(game.Alice);

        await game.ResolveAsync();

        casts.Should().BeEmpty();
        game.Services.Stack.Count.Should().Be(0);
        siege.Zone.Should().NotBe(ZoneType.Battlefield);
    }

    [Fact]
    public async Task AControllerWhoConcedesAtTheOffer_CastsNothing()
    {
        using var game = new TestGame(carol: new(), dave: new());
        game.Script(game.Alice).QueueChoice(_ => [game.Bob]);
        var siege = await SiegeAsync(game);
        game.SetAgent(game.Alice, new ConcedesAtTheOffer(game));

        Hit(game, siege);
        await game.ResolveAsync();

        game.Alice.HasLost.Should().BeTrue();
        game.Services.Stack.Count.Should().Be(0);
        game.Players.SelectMany(p => p.Zones.Battlefield.GetCards()).Should().NotContain(siege);
        siege.Name.Should().NotBe("Lightshield Array");
    }

    // Counters leave through one funnel: the other removals still happen exactly once.
    [Fact]
    public async Task LoyaltyAndVanishingRemovals_StillHappenOnce()
    {
        using var game = new TestGame(alice: new(Deck: ["Plains", "Plains", "Plains", "Plains"]));
        var marauders = await game.EnterAsync(game.Alice, "Keldon Marauders");
        var bob = game.Bob.LifeTotal;
        game.Script(game.Alice).QueueTargets([game.Bob]);
        game.Script(game.Alice).QueueTargets([game.Bob]);
        await game.ResolveAsync();
        await game.RunTurnAsync(game.Alice, 2);
        await game.RunTurnAsync(game.Alice, 4);
        marauders.Zone.Should().Be(ZoneType.Graveyard);
        game.Bob.LifeTotal.Should().Be(bob - 2);

        var walker = (Permanent)await game.EnterAsync(game.Alice, "Jace Beleren");
        Hit(game, walker, 3);
        game.CheckStateBasedActions();
        walker.Zone.Should().Be(ZoneType.Graveyard);
        game.Services.Triggers.PendingCount.Should().Be(0);
    }

    // CR 601.3, 601.2f: what stops or taxes any cast does the same to this one.
    [Theory]
    [InlineData("Drannith Magistrate", "", false)]
    [InlineData("Thalia, Guardian of Thraben", "", false)]
    [InlineData("Thalia, Guardian of Thraben", "{W}", true)]
    public async Task ACastTheRulesRefuse_IsNotOffered(string against, string mana, bool cast)
    {
        using var game = new TestGame();
        var siege = await SiegeAsync(game);
        game.Place(game.Bob, against);
        if (mana.Length > 0) game.AddMana(game.Alice, mana);
        if (cast) game.Script(game.Alice).QueueYesNo(true);
        var casts = game.Record<SpellCastEvent>();

        Hit(game, siege);
        await game.ResolveAsync();

        casts.Should().HaveCount(cast ? 1 : 0);
        siege.Zone.Should().Be(cast ? ZoneType.Battlefield : ZoneType.Exile);
    }

    // CR 614.12, 616: the back enters by the awaited preparation, so a choice made as it enters is asked.
    [Fact]
    public async Task AChoiceAsTheBackEnters_IsAsked()
    {
        using var game = new TestGame();
        var siege = await SiegeAsync(game);
        game.Services.Replacements.Register(new AsksWhetherItEntersTapped(siege));
        game.Script(game.Alice).QueueYesNo(true);
        game.Script(game.Alice).QueueYesNo(true);

        Hit(game, siege);
        await game.ResolveAsync();

        siege.Name.Should().Be("Lightshield Array");
        siege.IsTapped.Should().BeTrue();
    }

    // CR 708.2a: face down it is no Siege, so removing its defense defeats nothing.
    [Fact]
    public async Task AFaceDownSiege_HasNoDefeatAbility()
    {
        using var game = new TestGame();
        var siege = await SiegeAsync(game);
        using (game.Game.EnterScope())
        {
            siege.MarkFaceDown();
            CountersService.RemoveAll(siege, CounterType.Defense);
        }

        game.Services.Triggers.PendingCount.Should().Be(0);
    }

    // CR 400.7, 704.3: a Siege that is also a creature, with lethal damage marked as its last counter
    // goes, dies in the next check. The ability finds nothing to exile, and nothing is cast.
    [Fact]
    public async Task ACreatureSiegeThatDiesInTheSameCheck_IsNotExiledOrCast()
    {
        using var game = new TestGame();
        var siege = await SiegeAsync(game);
        using (game.Game.EnterScope())
        {
            game.Services.Effects.Register(Majik.Core.Effects.TypeEffects.Animation(siege, []));
            game.Services.Effects.Register(Majik.Core.Effects.PtEffects.AnimatedBasePt(siege, 1, 1));
        }
        siege.IsEffectivelyCreature().Should().BeTrue();
        siege.IsBattle.Should().BeTrue();
        var removals = game.Record<Majik.Core.Events.CountersRemovedEvent>();
        var casts = game.Record<SpellCastEvent>();

        Hit(game, siege);
        game.CheckStateBasedActions();
        siege.Zone.Should().Be(ZoneType.Graveyard);
        removals.Should().ContainSingle("damage to a creature that is a battle takes its counters once");
        game.Services.Triggers.PendingCount.Should().Be(1);
        await game.ResolveAsync();

        siege.Zone.Should().Be(ZoneType.Graveyard);
        casts.Should().BeEmpty();
    }

    // CR 310.11b, 704.5v: no counter was ever removed from one that enters with none.
    [Fact]
    public async Task ASiegeThatEntersWithNoDefense_IsNotDefeated()
    {
        using var game = new TestGame();
        var siege = new Battle("Spent Siege", "", 0, [], [CardSubtype.Siege]);
        game.Place(game.Alice, siege, ZoneType.Hand);
        using (game.Game.EnterScope())
            await game.Services.Zones.MoveCardAsync(siege, ZoneType.Hand, ZoneType.Battlefield,
                new ResolutionContext(game.Alice, null, game.Context(), []), game.Alice);
        siege.Zone.Should().Be(ZoneType.Battlefield);

        game.Services.Triggers.PendingCount.Should().Be(0);
        game.CheckStateBasedActions();

        siege.Zone.Should().Be(ZoneType.Graveyard);
    }

    // CR 603.2c: one report for each removal that takes counters, none for a new object (CR 122.2).
    [Fact]
    public async Task TheCounterFunnelReportsEachRealRemovalOnce()
    {
        using var game = new TestGame();
        var siege = await SiegeAsync(game);
        var removals = game.Record<Majik.Core.Events.CountersRemovedEvent>();

        Hit(game, siege, 1);
        using (game.Game.EnterScope())
        {
            CountersService.Remove(siege, CounterType.Charge);
            Majik.Core.Costs.AdditionalCost.RemoveCounters(siege, CounterType.Defense, 1).Pay(game.Alice);
            CountersService.RemoveAll(siege);
            CountersService.RemoveAll(siege);
        }

        removals.Select(e => (e.Amount, e.Remaining)).Should().Equal((1, 2), (1, 1), (1, 0));
        game.Services.Triggers.PendingCount.Should().Be(1);

        var second = await SiegeAsync(game);
        removals.Clear();
        game.Leave(second, ZoneType.Graveyard);
        removals.Should().BeEmpty();
    }

    // CR 714.2b, 704.5s: a Saga whose lore counter is removed and put back runs that chapter once more.
    [Fact]
    public async Task ASagaChapter_StillTriggersOncePerPlacement()
    {
        using var game = new TestGame(alice: new(Deck: ["Plains", "Plains"]));
        var saga = (Permanent)await game.EnterAsync(game.Alice, "Fable of the Mirror-Breaker // Reflection of Kiki-Jiki");
        await game.ResolveAsync();
        saga.Counters.Count(CounterType.Lore).Should().Be(1);
        using (game.Game.EnterScope()) CountersService.Remove(saga, CounterType.Lore);
        game.Services.Triggers.PendingCount.Should().Be(0);
        using (game.Game.EnterScope()) CountersService.Add(saga, CounterType.Lore);

        game.Services.Triggers.PendingCount.Should().Be(1);
    }

    // The bot's copy of a game keeps a waiting or stacked defeat, so its Siege is not binned.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASimulationCopy_CarriesTheDefeatAbility_AndResolvesItOnItsOwnGame(bool stacked)
    {
        using var game = new TestGame();
        var siege = await SiegeAsync(game);
        Hit(game, siege);
        if (stacked)
            using (game.Game.EnterScope()) game.Services.Triggers.PutPendingTriggersOnStack(game.Alice);
        var sandbox = Majik.Core.Simulation.SandboxGame.From(game.Players, new Majik.Core.Random.GameRandom(1),
            _ => new TakesTheOffer());
        var copy = (Permanent)sandbox.State.CardMap[siege.InstanceId];
        var alice = sandbox.State.PlayerMap[game.Alice];
        using (sandbox.Game.EnterScope())
        {
            sandbox.Driver.SetPosition(alice, 1, StepStateType.PreCombatMain);
            await sandbox.Driver.PriorityRoundAsync();
        }

        copy.Zone.Should().Be(ZoneType.Battlefield);
        copy.Name.Should().Be("Lightshield Array");
        copy.Controller.Should().BeSameAs(alice);
        siege.Zone.Should().Be(ZoneType.Battlefield);
        siege.Name.Should().Be("Invasion of Gobakhan");
    }

    private sealed class AsksWhetherItEntersTapped(ICard card) : IReplacementEffect<ZoneMoveIntent>
    {
        public bool OneShot => false;
        public object? Tag => this;
        public bool RequiresChoice => true;
        public bool Applies(ZoneMoveIntent intent, IReadOnlyList<object> history) =>
            ReferenceEquals(intent.Card, card) && intent.ToZone == ZoneType.Battlefield
            && intent.FromZone == ZoneType.Stack && !intent.EntersTapped;
        public ZoneMoveIntent? Replace(ZoneMoveIntent intent, IReadOnlyList<object> history) => intent;
        public async ValueTask<ZoneMoveIntent?> ReplaceAsync(
            ZoneMoveIntent intent, IReadOnlyList<object> history, ResolutionContext ctx)
        {
            var player = ctx.Controller;
            var tapped = await ctx.Decisions.Ask(new Majik.Core.Decisions.YesNo(player,
                new Majik.Core.Decisions.DecisionContext(Majik.Core.Decisions.DecisionReason.CastOffer, "Enter tapped?")
                { View = ctx.Game }), ctx.Ct);
            return intent with { EntersTapped = tapped };
        }
    }

    private sealed class TakesTheOffer : StubAgent, IPlayerAgent
    {
        public Task<PriorityAction> ChoosePriorityActionAsync(Majik.Core.Game.GameContext ctx, CancellationToken ct) =>
            Task.FromResult(PriorityAction.Pass);

        public Task<bool> ChooseYesNoAsync(Majik.Core.Game.GameContext? ctx, string question, string? sourceCardName, CancellationToken ct) =>
            Task.FromResult(true);
    }

    private sealed class ToTheGraveyardInstead(ICard card) : IReplacementEffect<ZoneMoveIntent>
    {
        public bool OneShot => false;
        public object? Tag => this;
        public bool Applies(ZoneMoveIntent intent, IReadOnlyList<object> history) =>
            ReferenceEquals(intent.Card, card) && intent.ToZone == ZoneType.Exile;
        public ZoneMoveIntent? Replace(ZoneMoveIntent intent, IReadOnlyList<object> history) =>
            intent with { ToZone = ZoneType.Graveyard };
    }

    private sealed class ConcedesAtTheOffer(TestGame game) : StubAgent, IPlayerAgent
    {
        public Task<PriorityAction> ChoosePriorityActionAsync(Majik.Core.Game.GameContext ctx, CancellationToken ct) =>
            Task.FromResult(PriorityAction.Pass);

        public Task<bool> ChooseYesNoAsync(Majik.Core.Game.GameContext? ctx, string question, string? sourceCardName, CancellationToken ct)
        {
            _ = game.Game.ConcedeWhenNextChecked(game.Alice);
            return Task.FromResult(true);
        }
    }
}
