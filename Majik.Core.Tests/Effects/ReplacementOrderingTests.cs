using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Tokens;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Effects;

/// <summary>
/// #4618 — CR 616.1 is one rule on the <see cref="ReplacementBus"/>, for every
/// would-happen event: the affected player orders replacements whose order
/// changes what happens. A "can't" comes first (CR 614.17). Orders are tried
/// without doing anything.
/// </summary>
[Trait("Category", "Guard")]
public sealed class ReplacementOrderingTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;

    // Two rewrites of a number, "twice" and "plus one", for each kind of event
    // that carries one. The better order for the affected player is listed first.

    [Theory]
    [InlineData(null, 8)] // no game: the best order, (3 + 1) * 2
    [InlineData(0, 8)]
    [InlineData(1, 7)]    // 3 * 2 + 1
    public void LifeGain_TheAffectedPlayerOrders(int? answer, int expected)
    {
        var bus = _game.Services.Replacements;
        var asked = Ask(bus, answer);
        bus.Register(Rewrite<LifeGainIntent>(i => i with { Amount = i.Amount * 2 }));
        bus.Register(Rewrite<LifeGainIntent>(i => i with { Amount = i.Amount + 1 }));

        bus.Apply(new LifeGainIntent(_alice, 3))!.Amount.Should().Be(expected);

        AskedOnce(asked, answer);
    }

    [Theory]
    [InlineData(null, 7)] // damage: the fewest, 3 * 2 + 1
    [InlineData(0, 7)]
    [InlineData(1, 8)]
    public void Damage_TheAffectedPlayerOrders(int? answer, int expected)
    {
        var bus = _game.Services.Replacements;
        var asked = Ask(bus, answer);
        bus.Register(Rewrite<DamageIntent>(i => i with { Amount = i.Amount + 1 }));
        bus.Register(Rewrite<DamageIntent>(i => i with { Amount = i.Amount * 2 }));

        bus.Apply(new DamageIntent(new object(), 3, TargetPlayer: _alice))!.Amount.Should().Be(expected);

        AskedOnce(asked, answer);
    }

    [Theory]
    [InlineData(null, 8)]
    [InlineData(1, 7)]
    public void TokenCreation_TheAffectedPlayerOrders(int? answer, int expected)
    {
        var bus = _game.Services.Replacements;
        var asked = Ask(bus, answer);
        bus.Register(Rewrite<TokenCreationIntent>(i => i with { Count = i.Count * 2 }));
        bus.Register(Rewrite<TokenCreationIntent>(i => i with { Count = i.Count + 1 }));
        var spec = new TokenFactory.TokenSpec("Soldier", 1, 1);

        bus.Apply(new TokenCreationIntent(_alice, spec, 3))!.Count.Should().Be(expected);

        AskedOnce(asked, answer);
    }

    [Theory]
    [InlineData(null, 8)]
    [InlineData(1, 7)]
    public void DrawCount_TheAffectedPlayerOrders(int? answer, int expected)
    {
        var bus = _game.Services.Replacements;
        var asked = Ask(bus, answer);
        bus.Register(Rewrite<DrawCountIntent>(i => i with { Count = i.Count * 2 }));
        bus.Register(Rewrite<DrawCountIntent>(i => i with { Count = i.Count + 1 }));

        bus.Apply(new DrawCountIntent(_alice, 3))!.Count.Should().Be(expected);

        AskedOnce(asked, answer);
    }

    [Fact]
    public void AMoveThatCannotAsk_TakesTheOrderBestForTheAffectedPlayer()
    {
        var bus = _game.Services.Replacements;
        var asked = Ask(bus, 1);
        bus.Register(Rewrite<LifeGainIntent>(i => i with { Amount = i.Amount * 2 }));
        bus.Register(Rewrite<LifeGainIntent>(i => i with { Amount = i.Amount + 1 }));

        bus.ApplyWithoutChoices(new LifeGainIntent(_alice, 3))!.Amount.Should().Be(8);

        asked.Should().BeEmpty();
    }

    [Fact]
    public void TryingTheOrders_UsesUpNoPreventionShield()
    {
        var bus = _game.Services.Replacements;
        var creature = OnBattlefield(new Creature("Bear", "1G", 2, 2));
        var shield = new PreventNextNDamageToCreatureShield(creature, 3);
        bus.Register<DamageIntent>(Rewrite<DamageIntent>(i => i with { Amount = i.Amount * 2 }));
        bus.Register<DamageIntent>(shield);

        var result = bus.Apply(new DamageIntent(new object(), 2, TargetCreature: creature));

        result.Should().BeNull("the shield first prevents all of it");
        shield.RemainingPool.Should().Be(1, "only the chosen order used it, once");
    }

    [Theory]
    [InlineData(0, 1, 2)] // the first shield prevents it all
    [InlineData(1, 3, 0)] // the second one does
    public void TwoShields_ThatEachPreventItAll_AreAChoice(int answer, int firstLeft, int secondLeft)
    {
        // CR 616.1 — both orders prevent all of it, but use up a different
        // shield, so they are different orders and the controller chooses.
        var bus = _game.Services.Replacements;
        var asked = Ask(bus, answer);
        var creature = OnBattlefield(new Creature("Bear", "1G", 2, 2));
        var first = new PreventNextNDamageToCreatureShield(creature, 3, new Creature("Salve", "W", 1, 1));
        var second = new PreventNextNDamageToCreatureShield(creature, 2, new Creature("Balm", "W", 1, 1));
        bus.Register<DamageIntent>(first);
        bus.Register<DamageIntent>(second);

        bus.Apply(new DamageIntent(new object(), 2, TargetCreature: creature)).Should().BeNull();

        var (_, orders) = asked.Should().ContainSingle().Subject;
        orders.Should().HaveCount(2);
        orders[0].Should().StartWith("Salve:").And.Contain("Salve prevents 2");
        orders[1].Should().StartWith("Balm:").And.Contain("Balm prevents 2");
        first.RemainingPool.Should().Be(firstLeft);
        second.RemainingPool.Should().Be(secondLeft);
    }

    [Fact]
    public void ACant_ComesFirst_AndIsNotAChoice()
    {
        var bus = _game.Services.Replacements;
        var asked = Ask(bus, 1);
        bus.Register(Rewrite<LifeGainIntent>(i => i with { Amount = i.Amount + 1 }));
        bus.Register(new CantGainLife(_ => true));

        bus.Apply(new LifeGainIntent(_alice, 3))!.Amount.Should().Be(0);

        asked.Should().BeEmpty();
    }

    [Fact]
    public void AReplacementThatAsks_IsNeverTriedBeforeItIsApplied()
    {
        var bus = _game.Services.Replacements;
        var asked = Ask(bus, 1);
        var ran = 0;
        bus.Register<LifeGainIntent>(new LambdaReplacement<LifeGainIntent>(
            (_, _) => true,
            (i, _) => { ran++; return i with { Amount = i.Amount * 2 }; },
            (i, _, _) => new ValueTask<LifeGainIntent?>(i)));
        bus.Register(Rewrite<LifeGainIntent>(i => i with { Amount = i.Amount + 1 }));

        bus.Apply(new LifeGainIntent(_alice, 3))!.Amount.Should().Be(8,
            "the affected player chose the second effect before the prompting effect");

        ran.Should().Be(1);
        AskedOnce(asked, 1);
    }

    /// <summary>Replacements whose <c>Replace</c> only rewrites the event, so it
    /// is its own preview.</summary>
    private static readonly HashSet<string> PureRewrites = new(StringComparer.Ordinal)
    {
        nameof(ReplaceColoredMana),
        // damage
        "DamageDoubleReplacement", "DamageIncreaseReplacement", "DamageHalveRoundedUpReplacement",
        "WorshipDamageReplacement", "ProtectionDamagePrevention", "PreventAllCombatDamageShield",
        "PreventAllCombatDamageToPlayersShield", "PreventAllDamageFromColoredSourcesToControlledCreaturesShield",
        "PreventAllDamageFromColoredSourcesToCreatureShield", "PreventAllDamageToCreatureShield",
        "PreventAllDamageToPlayerShield", "PreventAllDamageToYouAndYourPermanentsShield",
        "PreventDamageToPlayerFromCardTypeShield",
        // life, tokens, draw counts
        "CantGainLife", "LifeGainLock", "SkullcrackLifeGainBlocker", "TokenDoublerReplacement",
        "QuantumRiddlerDrawCountReplacement",
        // zone changes
        "AngerOfTheGodsExileInsteadReplacement", "GraveyardToExileReplacement", "GraveyardExileReplacement",
        "FestivalOfEmbersGraveToExileReplacement", "ExileNonCastCreatureUntilEndOfTurnReplacement",
        "NecropotenceDiscardExileReplacement", "YawgmothsWillGraveToExileReplacement", "MadnessReplacement",
        "BloodthirstReplacement", "ConditionalEntersTappedReplacement", "EntersTappedReplacement",
        "EntersWithCountersReplacement", "RevoltEntersWithCountersReplacement", "UnearthExileReplacement",
    };

    [Fact]
    public void EveryReplacement_SaysWhetherReplaceCanBeTried()
    {
        var undeclared = typeof(ReplacementBus).Assembly.GetTypes()
            .Where(t => t is { IsAbstract: false, IsInterface: false })
            .Where(t => t.GetInterfaces().Any(IsReplacement))
            .Where(t => !Declares(t, "Preview") && !Declares(t, "RequiresChoice"))
            .Where(t => !IsCounterAmount(t)) // its Replace only changes the number
            .Select(t => t.Name.Split('`')[0])
            .Where(n => !PureRewrites.Contains(n))
            .ToList();

        undeclared.Should().BeEmpty(
            "Replace is tried before an order is chosen (CR 616.1): override Preview if it does anything besides rewriting the event, else add it to PureRewrites");
    }

    [Fact]
    public void EveryReplaceableEvent_SaysWhoItAffects()
    {
        var events = typeof(ReplacementBus).Assembly.GetTypes()
            .SelectMany(t => t.GetInterfaces().Where(IsReplacement))
            .Select(i => i.GetGenericArguments()[0])
            .Where(t => !t.IsGenericParameter)
            .Distinct()
            .ToList();

        events.Should().NotBeEmpty();
        events.Where(t => !typeof(IReplaceableEvent).IsAssignableFrom(t)).Should().BeEmpty();
    }

    private static bool IsReplacement(Type i) =>
        i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IReplacementEffect<>);

    private static bool IsCounterAmount(Type type)
    {
        for (var t = type.BaseType; t != null; t = t.BaseType)
        {
            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(CounterAmountReplacement<>)) return true;
        }
        return false;
    }

    private static bool Declares(Type type, string member)
    {
        const System.Reflection.BindingFlags Flags = System.Reflection.BindingFlags.Instance
            | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
            | System.Reflection.BindingFlags.DeclaredOnly;
        for (var t = type; t != null && t != typeof(object); t = t.BaseType)
        {
            if (t.GetMember(member, Flags).Length > 0) return true;
        }
        return false;
    }

    private static LambdaReplacement<T> Rewrite<T>(Func<T, T> change) where T : class =>
        new((_, _) => true, (i, _) => change(i));

    private static List<(Player Player, IReadOnlyList<string> Orders)> Ask(ReplacementBus bus, int? answer)
    {
        var asked = new List<(Player, IReadOnlyList<string>)>();
        bus.OrderChooser = null; // the null case has no chooser at all
        if (answer is { } pick) bus.OrderChooser = (p, orders) => { asked.Add((p, orders)); return pick; };
        return asked;
    }

    private void AskedOnce(List<(Player Player, IReadOnlyList<string> Orders)> asked, int? answer)
    {
        if (answer is null) return;
        var (player, orders) = asked.Should().ContainSingle().Subject;
        player.Should().BeSameAs(_alice);
        orders.Should().HaveCount(2);
    }

    private Creature OnBattlefield(Creature card)
    {
        return _game.Place(_alice, card);
    }
}
