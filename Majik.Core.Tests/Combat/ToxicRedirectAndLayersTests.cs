using System.Reflection;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Combat;

/// <summary>
/// CR 702.164 — toxic is a result of the combat damage, so it goes to the
/// player dealt that damage (CR 120.3, 614.9), and its value is read through
/// the layers (CR 613). Three seats, real turns, cards of the pool.
/// </summary>
[Trait("NotAGuard", "reflects only to reach one member")]
public class ToxicRedirectAndLayersTests
{
    private const string Syphoner = "Pestilent Syphoner"; // 1/1 flying, toxic 1

    private static TestGame Table()
    {
        var library = Enumerable.Repeat("Mountain", 10).ToArray();
        return new TestGame(alice: new(Deck: library), bob: new(Deck: library), carol: new(Deck: library));
    }

    private static async Task AttackAsync(TestGame game, Permanent attacker, object defender)
    {
        game.Script(game.Alice).QueueAttackers(new CombatPlan([new AttackerDeclaration(attacker, defender)]));
        await game.RunTurnAsync(game.Alice);
    }

    private static Permanent On(TestGame game, Player player, string name) => (Permanent)game.Place(player, name);

    // ── The player dealt the damage (CR 614.9) ──────────────────────────

    [Fact]
    public async Task DamageRedirectedToAnotherPlayer_PoisonsThatPlayer()
    {
        using var game = Table();
        var attacker = On(game, game.Alice, Syphoner);
        game.Services.Replacements.Register(new Redirect(
            from: i => i.TargetPlayer == game.Bob,
            to: i => i with { TargetPlayer = game.Carol }));

        await AttackAsync(game, attacker, game.Bob);

        game.Carol.PoisonCounters.Should().Be(1, "Carol was dealt the combat damage");
        game.Carol.LifeTotal.Should().Be(19);
        game.Bob.PoisonCounters.Should().Be(0);
        game.Bob.LifeTotal.Should().Be(20);
    }

    [Theory]
    [InlineData(Syphoner)]
    [InlineData("Glistener Elf")] // infect, CR 702.90b-c: counters on the creature, no poison
    public async Task DamageRedirectedFromAPlayerToACreature_PoisonsNobody(string name)
    {
        using var game = Table();
        var attacker = On(game, game.Alice, name);
        var giant = On(game, game.Bob, "Hill Giant");
        game.Services.Replacements.Register(new Redirect(
            from: i => i.TargetPlayer == game.Bob,
            to: i => i with { TargetPlayer = null, TargetCreature = giant }));

        await AttackAsync(game, attacker, game.Bob);

        game.Game.Players.Should().OnlyContain(p => p.PoisonCounters == 0, "no player was dealt damage");
        game.Bob.LifeTotal.Should().Be(20);
        giant.Counters.Count(CounterType.MinusOneMinusOne).Should().Be(name == Syphoner ? 0 : 1);
    }

    [Fact]
    public async Task DamageRedirectedFromAPlaneswalkerToAPlayer_PoisonsThatPlayer()
    {
        using var game = Table();
        var attacker = On(game, game.Alice, Syphoner);
        var jace = (Planeswalker)game.Place(game.Bob, "Jace Beleren");
        game.Services.Replacements.Register(new Redirect(
            from: i => i.TargetPlaneswalker == jace,
            to: i => i with { TargetPlaneswalker = null, TargetPlayer = game.Bob }));

        await AttackAsync(game, attacker, jace);

        game.Bob.PoisonCounters.Should().Be(1, "CR 702.164c: Bob was dealt combat damage");
        game.Bob.LifeTotal.Should().Be(19);
    }

    [Fact]
    public void NoncombatDamage_FromAToxicCreature_GivesNoPoison()
    {
        using var game = Table();
        var source = On(game, game.Alice, Syphoner);

        using (game.Game.EnterScope())
            DamageFunnel.Deal(game.Bob, 1, source);

        game.Bob.LifeTotal.Should().Be(19);
        game.Bob.PoisonCounters.Should().Be(0, "toxic is about combat damage (CR 702.164c)");
    }

    // ── The value is read through the layers (CR 613) ───────────────────

    [Theory]
    [InlineData(Syphoner)]
    [InlineData("Glistener Elf")]
    public async Task ACreatureThatLostAllAbilities_GivesNoPoison(string name)
    {
        using var game = Table();
        var attacker = On(game, game.Alice, name);
        await LoseAllAbilitiesAsync(game, attacker);

        await AttackAsync(game, attacker, game.Bob);

        game.Bob.LifeTotal.Should().Be(19, "the damage is ordinary damage");
        game.Bob.PoisonCounters.Should().Be(0, "CR 613.1f: it has neither toxic nor infect");
    }

    [Fact]
    public async Task GrantedToxic_AddsToPrintedToxic()
    {
        using var game = Table();
        var attacker = On(game, game.Alice, Syphoner);
        Grant(game, attacker, 2);

        await AttackAsync(game, attacker, game.Bob);

        game.Bob.PoisonCounters.Should().Be(3, "CR 702.164b: toxic 1 and toxic 2");
        game.Bob.LifeTotal.Should().Be(19);
    }

    [Fact]
    public async Task GrantedToxic_OnACreatureWithNone_GivesItsValue()
    {
        using var game = Table();
        var attacker = On(game, game.Alice, "Hill Giant");
        Grant(game, attacker, 2);

        await AttackAsync(game, attacker, game.Bob);

        game.Bob.PoisonCounters.Should().Be(2);
        game.Bob.LifeTotal.Should().Be(17);
    }

    [Theory]
    [InlineData("Hill Giant", Syphoner, 1)]
    [InlineData(Syphoner, "Hill Giant", 0)]
    public async Task ACopy_HasTheCopiedToxic_NotItsOwn(string copier, string copied, int poison)
    {
        using var game = Table();
        var attacker = On(game, game.Alice, copier);
        var original = On(game, game.Carol, copied);
        using (game.Game.EnterScope())
            CopyEffects.RegisterCopy(game.Services.Effects, attacker, original);

        await AttackAsync(game, attacker, game.Bob);

        game.Bob.PoisonCounters.Should().Be(poison, "CR 707.2: abilities are copiable values");
        game.Bob.LifeTotal.Should().BeLessThan(20);
    }

    // ── Guard ───────────────────────────────────────────────────────────

    /// <summary>
    /// Every reader of <see cref="CombatAbilities"/> reads through the layers.
    /// A new reader fails the first half until its keyword is listed here, and
    /// the second half if it reads the markers alone.
    /// </summary>
    [Fact]
    public async Task NoCombatAbilitiesReader_SeesAnAbilityTheCreatureHasLost()
    {
        using var game = Table();
        var creature = On(game, game.Alice, "Hill Giant");
        string[] keywords =
        [
            "First strike", "Double strike", "Trample", "Deathtouch", "Vigilance", "Haste", "Reach", "Flying",
            "Lifelink", "Indestructible", "Menace", "Defender", "Shadow", "Horsemanship", "Fear", "Intimidate",
            "Skulk", "CantBlock", "Wither", "Infect", "Toxic", "CantBeBlockedExceptByMinBlockers",
            "CanBlockOnlyFlying", "MustBeBlockedByAllAble", "AttacksEachCombat",
        ];
        using var scope = game.Game.EnterScope();
        foreach (var keyword in keywords)
            creature.AddAbility(new KeywordAbility(keyword, creature, game.Alice, arg: 2));
        var readers = typeof(CombatAbilities).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(m => m.GetParameters() is [var only] && only.ParameterType == typeof(Permanent))
            .ToList();
        // False, 0 or null is "does not have it".
        bool Sees(MethodInfo reader) => reader.Invoke(null, [creature]) is not (null or false or 0);

        readers.Should().NotBeEmpty();
        readers.Where(r => !Sees(r)).Select(r => r.Name).Should().BeEmpty("list the keyword a new reader reads");

        await LoseAllAbilitiesAsync(game, creature);

        readers.Where(Sees).Select(r => r.Name).Should().BeEmpty("CR 613.1f: read through the layers");
    }

    // "When this creature enters, tap target creature an opponent controls. It
    // loses all abilities until end of turn." Dress Down is #3773.
    private static async Task LoseAllAbilitiesAsync(TestGame game, Permanent creature)
    {
        game.Script(game.Bob).QueueTargets([creature]);
        game.Enter(game.Bob, "Merfolk Trickster");
        await game.ResolveAsync();
    }

    private static void Grant(TestGame game, Permanent creature, int toxic)
    {
        using var scope = game.Game.EnterScope();
        var effect = AbilityEffects.Gains(creature, GrantedAbility.Keyword("toxic", toxic), untilEndOfTurn: false);
        game.Services.Effects.Register(effect);
        effect.Sync();
    }

    /// <summary>CR 614.9 — a redirection effect.</summary>
    private sealed class Redirect(Func<DamageIntent, bool> from, Func<DamageIntent, DamageIntent> to)
        : IReplacementEffect<DamageIntent>
    {
        public bool OneShot => false;
        public object? Tag => null;
        public bool Applies(DamageIntent intent, IReadOnlyList<object> history) => from(intent);
        public DamageIntent? Replace(DamageIntent intent, IReadOnlyList<object> history) => to(intent);
    }
}
