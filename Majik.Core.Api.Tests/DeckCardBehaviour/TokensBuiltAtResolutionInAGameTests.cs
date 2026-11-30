using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4078, #4080 — an effect acts on the game it resolves in
/// (<see cref="ResolvingGame"/>), never on a service its card captured when
/// it was built. A card built by the dispatcher has no services, so an
/// effect that tested or used the captured one did nothing: Mutable
/// Explorer's Mutavault token did not animate, Karn's −2 and Urza's ETB made
/// no Construct, Bonny Pall's Beau was 0/0 and died (CR 704.5f). Real games,
/// cards built by the dispatcher.
/// </summary>
public sealed class TokensBuiltAtResolutionInAGameTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static string[] Lands(string name, int n) => Enumerable.Repeat(name, n).ToArray();

    private static IEnumerable<Permanent> Tokens(Player p, string name) =>
        p.Zones.Battlefield.GetCards().OfType<Permanent>().Where(c => c.IsToken && c.Name == name);

    // Mutable Explorer: "When this creature enters, create a tapped Mutavault
    // token." The token's "{1}: becomes a 2/2 creature with all creature
    // types until end of turn" animates it, and Giant Growth makes it 5/5.
    [Fact]
    public async Task MutableExplorersMutavaultToken_Animates_AndTakesAPump()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Mutable Explorer", "Giant Growth"], Battlefield: Lands("Forest", 5)), new Seat());
        var explorer = t.In(t.Alice, ZoneType.Hand, "Mutable Explorer");
        var growth = t.In(t.Alice, ZoneType.Hand, "Giant Growth");
        Permanent? token = null;
        int step = 0;
        int? power = null, toughness = null;
        bool? creature = null;
        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            switch (step)
            {
                case 0: step++; return LiveTable.Cast(explorer);
                case 1:
                    token = Tokens(t.Alice, "Mutavault").FirstOrDefault();
                    if (token is null) { step = 9; return null; }
                    step++;
                    foreach (var a in token.Abilities) output.WriteLine($"ABILITY {a.GetType().Name} {(a as ActivatedAbility)?.Effects.FirstOrDefault()?.Description}");
                    var animate = token.Abilities.OfType<ActivatedAbility>().First();
                    return new ActivateAbilityCommand(token.InstanceId, animate.Id);
                case 2:
                    step++;
                    creature = token!.HasType(Majik.Core.Cards.Types.CardType.Creature);
                    output.WriteLine($"AFTER tapped lands {t.Alice.Zones.Battlefield.GetCards().OfType<Land>().Count(l => l.IsTapped)} effects {t.Facade.ContinuousEffects.RegisteredEffects.Count} active {(token.ActiveEffects is null ? "null" : "set")}");
                    t.PreferTargets.Add(token.InstanceId);
                    return LiveTable.Cast(growth);
                case 3:
                    step++;
                    power = token!.GetEffectivePower();
                    toughness = token.GetEffectiveToughness();
                    return null;
                default: return null;
            }
        }, maxTurns: 1);

        t.Problems.Should().BeEmpty();
        token.Should().NotBeNull("Mutable Explorer makes a Mutavault token");
        creature.Should().BeTrue("{1}: it becomes a 2/2 creature until end of turn");
        power.Should().Be(5, "2/2, then Giant Growth's +3/+3");
        toughness.Should().Be(5);
    }

    // Karn, Scion of Urza −2: a 0/0 Construct artifact creature token with
    // "+1/+1 for each artifact you control" (itself included). With
    // Ornithopter it is 2/2; Karn's loyalty goes from 5 to 3.
    [Fact]
    public async Task KarnsMinusTwo_MakesAConstruct_ThatCountsArtifacts()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Karn, Scion of Urza"], Battlefield: ["Ornithopter", .. Lands("Wastes", 4)]), new Seat());
        var karn = t.In(t.Alice, ZoneType.Hand, "Karn, Scion of Urza");
        int step = 0;
        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            switch (step)
            {
                case 0: step++; return LiveTable.Cast(karn);
                case 1:
                    step++;
                    var minus2 = ((Permanent)karn).Abilities.OfType<LoyaltyAbility>().Single(a => a.LoyaltyChange == -2);
                    return new ActivateLoyaltyAbilityCommand(karn.InstanceId, minus2.Id);
                default: return null;
            }
        }, maxTurns: 1);

        t.Problems.Should().BeEmpty();
        var construct = Tokens(t.Alice, "Construct").Should().ContainSingle("the −2 makes one Construct").Subject;
        construct.HasType(Majik.Core.Cards.Types.CardType.Artifact).Should().BeTrue();
        ((Creature)construct).GetEffectivePower().Should().Be(2, "Ornithopter and itself");
        ((Creature)construct).GetEffectiveToughness().Should().Be(2);
        ((Permanent)karn).GetEffectiveLoyalty().Should().Be(3);
    }

    // Urza, Lord High Artificer: "When Urza enters, create a 0/0 colorless
    // Construct artifact creature token with 'This token gets +1/+1 for each
    // artifact you control.'" With Ornithopter: 2/2.
    [Fact]
    public async Task UrzasEtb_MakesAConstruct_ThatCountsArtifacts()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Urza, Lord High Artificer"], Battlefield: ["Ornithopter", .. Lands("Island", 4)]), new Seat());
        var urza = t.In(t.Alice, ZoneType.Hand, "Urza, Lord High Artificer");
        var sent = false;
        await t.RunAsync(t.InMain(() => { if (sent) return null; sent = true; return LiveTable.Cast(urza); }), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        var construct = Tokens(t.Alice, "Construct").Should().ContainSingle().Subject;
        ((Creature)construct).GetEffectivePower().Should().Be(2, "Ornithopter and itself");
    }

    // Bonny Pall, Clearcutter: "When Bonny Pall enters, create Beau, a
    // legendary blue Ox creature token with 'Beau's power and toughness are
    // each equal to the number of lands you control.'" With 6 lands: 6/6.
    [Fact]
    public async Task BonnyPallsBeau_IsAsBigAsHerLands()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Bonny Pall, Clearcutter"], Battlefield: [.. Lands("Forest", 3), .. Lands("Island", 3)]), new Seat());
        var bonny = t.In(t.Alice, ZoneType.Hand, "Bonny Pall, Clearcutter");
        var sent = false;
        await t.RunAsync(t.InMain(() => { if (sent) return null; sent = true; return LiveTable.Cast(bonny); }), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        var beau = Tokens(t.Alice, "Beau").Should().ContainSingle("Beau is 6/6, not 0/0 (CR 704.5f)").Subject;
        ((Creature)beau).GetEffectivePower().Should().Be(6);
        ((Creature)beau).GetEffectiveToughness().Should().Be(6);
    }
}
