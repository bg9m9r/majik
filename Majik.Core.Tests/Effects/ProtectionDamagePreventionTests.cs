using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Rules;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Effects;

/// <summary>
/// #3892 — CR 702.16e: the standing protection prevention every
/// <see cref="ReplacementBus"/> applies. Damage to a protected creature,
/// planeswalker or player from a source with the quality is prevented in full;
/// damage redirected onto a protected object is prevented too; a source
/// without the quality is unaffected.
/// </summary>
public class ProtectionDamagePreventionTests
{
    private readonly TestGame _game = new();

    private static Creature RedSource() => new("Goblin Guide", "{R}", 2, 2);
    private static Creature GreenSource() => new("Grizzly Bears", "{1}{G}", 2, 2);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DamageToACreatureWithProtection_FromTheQuality_IsPrevented(bool red)
    {
        var target = new Creature("Kor Firewalker", "{W}{W}", 2, 2);
        target.AddAbility(new ProtectionAbility("red"));
        var bus = _game.Services.Replacements;

        var result = bus.Apply(new DamageIntent(red ? RedSource() : GreenSource(), 5, TargetCreature: target));

        if (red) result.Should().BeNull("all 5 damage is prevented, not the next N (CR 702.16e)");
        else result!.Amount.Should().Be(5);
    }

    [Fact]
    public void DamageToAPlaneswalkerWithProtection_IsPrevented()
    {
        var walker = new Planeswalker("Test Walker", "{2}{W}", 4);
        walker.AddAbility(new ProtectionAbility("red"));
        var bus = _game.Services.Replacements;

        bus.Apply(new DamageIntent(RedSource(), 3, TargetPlaneswalker: walker)).Should().BeNull();
        bus.Apply(new DamageIntent(GreenSource(), 3, TargetPlaneswalker: walker))!.Amount.Should().Be(3);
    }

    [Fact]
    public void DamageToAPlayerWithProtectionFromCreatures_IsPrevented()
    {
        var alice = _game.Alice;
        var token = new object();
        PlayerStaticAbilities.AddProtectionFromCardType(token, alice, CardType.Creature);
        try
        {
            var bus = _game.Services.Replacements;
            bus.Apply(new DamageIntent(RedSource(), 2, TargetPlayer: alice)).Should().BeNull();
            bus.Apply(new DamageIntent(new Instant("Lightning Bolt", "{R}"), 3, TargetPlayer: alice))!.Amount.Should().Be(3);
        }
        finally
        {
            PlayerStaticAbilities.RemoveProtectionFromCardType(token);
        }
    }

    /// <summary>A redirect onto a protected creature: the bus re-checks after
    /// each replacement, so the redirected damage is prevented.</summary>
    [Fact]
    public void DamageRedirectedOntoAProtectedCreature_IsPrevented()
    {
        var unprotected = new Creature("Grizzly Bears", "{1}{G}", 2, 2);
        var protectedOne = new Creature("Kor Firewalker", "{W}{W}", 2, 2);
        protectedOne.AddAbility(new ProtectionAbility("red"));
        var bus = _game.Services.Replacements;
        bus.Register(new RedirectTo(unprotected, protectedOne));

        bus.Apply(new DamageIntent(RedSource(), 4, TargetCreature: unprotected)).Should().BeNull();
    }

    private sealed class RedirectTo(Creature from, Creature to) : IReplacementEffect<DamageIntent>
    {
        public bool OneShot => false;
        public object? Tag => this;
        public bool Applies(DamageIntent intent, IReadOnlyList<object> history) => ReferenceEquals(intent.TargetCreature, from);
        public DamageIntent? Replace(DamageIntent intent, IReadOnlyList<object> history) => intent with { TargetCreature = to };
    }
}
