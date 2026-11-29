using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Random;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #3728 — attack taxes in a real game (CR 508.1d, 508.1g): Propaganda,
/// Ghostly Prison and Sphere of Safety, deck-built, on Bob's battlefield; Alice
/// is a remote seat that declares attackers and is asked to pay for each one.
/// Before the fix the tax was registered where the running game never looked,
/// so every attacker attacked for free and no one was asked.
/// </summary>
public sealed class AttackTaxInAGameTests
{
    private sealed class Run
    {
        public List<string> Questions { get; } = new();
        public List<string> Problems { get; } = new();
    }

    private static async Task<(LiveTable Table, Run Run)> Play(
        Seat alice, Seat bob, string[] attack, Func<string, bool> pay, Action<LiveTable>? setup = null)
    {
        var t = LiveTable.Create(alice, bob);
        setup?.Invoke(t);
        var run = new Run();
        var f = t.Facade;
        var attackSent = false;
        using var sub = f.SubscribePrompts(p =>
        {
            var isAlice = p.PlayerId == f.Alice.Id;
            GameCommand answer;
            if (p.ExpectedKinds.Contains(nameof(DeclareAttackersCommand)) && isAlice && !attackSent)
            {
                attackSent = true;
                answer = new DeclareAttackersCommand(attack
                    .Select(n => new AttackerDeclarationDto(t.In(t.Alice, ZoneType.Battlefield, n).InstanceId, t.Bob.Id))
                    .ToList());
            }
            else if (p.ExpectedKinds.Contains(nameof(ChooseYesNoCommand)))
            {
                var q = p.YesNoView?.Question ?? "";
                lock (run.Questions) run.Questions.Add(q);
                answer = new ChooseYesNoCommand(pay(q));
            }
            else
            {
                answer = p.ExpectedKinds.Contains(nameof(MulliganCommand)) ? new MulliganCommand(Keep: true)
                    : p.ExpectedKinds.Contains(nameof(DeclareAttackersCommand)) ? new DeclareAttackersCommand(Array.Empty<AttackerDeclarationDto>())
                    : p.ExpectedKinds.Contains(nameof(DeclareBlockersCommand)) ? new DeclareBlockersCommand(Array.Empty<BlockerDeclarationDto>())
                    : p.ExpectedKinds.Contains(nameof(OrderTriggersCommand)) ? new OrderTriggersCommand(p.TriggerOptions!.Select(o => o.TriggerId).ToList())
                    : p.ExpectedKinds.Contains(nameof(ChooseManaCommand)) ? new ChooseManaCommand(Array.Empty<Guid>())
                    : new PassPriorityCommand();
            }
            var sent = answer with { PlayerId = p.PlayerId };
            _ = f.SubmitAsync(sent).ContinueWith(r =>
            {
                lock (run.Problems) run.Problems.Add($"{sent.GetType().Name} refused: {r.Exception!.GetBaseException().Message}");
            }, TaskContinuationOptions.OnlyOnFaulted);
        });
        await f.StartFullGameAsync(firstPlayerSlot: 0, maxTurns: 1, rng: new GameRandom(1));
        var game = f.FullGameTask!;
        (await Task.WhenAny(game, Task.Delay(TimeSpan.FromSeconds(20)))).Should().BeSameAs(game, "the game finishes");
        await game;
        return (t, run);
    }

    [Theory]
    [InlineData("Propaganda")]
    [InlineData("Ghostly Prison")]
    public async Task APaidAttackerAttacks_AndTheTaxIsPaid(string tax)
    {
        var (t, run) = await Play(
            new Seat(Battlefield: ["Grizzly Bears", "Wastes", "Wastes"]),
            new Seat(Battlefield: [tax]),
            attack: ["Grizzly Bears"], pay: _ => true);

        run.Problems.Should().BeEmpty();
        run.Questions.Should().ContainSingle("Alice is asked to pay for her one attacker (CR 508.1g)")
            .Which.Should().Contain("{2}").And.Contain("Grizzly Bears");
        t.Bob.LifeTotal.Should().Be(18, "Grizzly Bears attacked");
        t.Alice.Zones.Battlefield.GetCards().OfType<Majik.Core.Cards.Land>().Count(l => l.IsTapped)
            .Should().Be(2, "the {2} was paid from her two lands");
    }

    [Fact]
    public async Task AnAttackerWhoseTaxGoesUnpaid_IsRemovedFromCombat()
    {
        var (t, run) = await Play(
            new Seat(Battlefield: ["Grizzly Bears", "Wastes", "Wastes"]),
            new Seat(Battlefield: ["Propaganda"]),
            attack: ["Grizzly Bears"], pay: _ => false);

        run.Problems.Should().BeEmpty();
        run.Questions.Should().ContainSingle();
        t.Bob.LifeTotal.Should().Be(20, "the unpaid attacker never attacked");
        ((Majik.Core.Cards.Permanent)t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears")).IsTapped
            .Should().BeFalse("it was never declared, so it does not tap (CR 508.1f)");
    }

    [Fact]
    public async Task SphereOfSafety_CostsOneForEachEnchantmentItsControllerControls()
    {
        var (t, run) = await Play(
            new Seat(Battlefield: ["Grizzly Bears", "Wastes", "Wastes", "Wastes", "Wastes"]),
            new Seat(Battlefield: ["Sphere of Safety", "Propaganda"]),
            attack: ["Grizzly Bears"], pay: _ => true);

        run.Problems.Should().BeEmpty();
        run.Questions.Should().ContainSingle("both taxes are charged in one payment")
            .Which.Should().Contain("{4}", "Propaganda's {2} and Sphere of Safety's {X}, X = 2 enchantments");
        t.Bob.LifeTotal.Should().Be(18, "the {4} was paid");
        t.Alice.Zones.Battlefield.GetCards().OfType<Majik.Core.Cards.Land>().Count(l => l.IsTapped).Should().Be(4);
    }

    [Fact]
    public async Task AnAttackerWhoseTaxCantBePaid_IsNotOffered_AndDoesNotAttack()
    {
        var (t, run) = await Play(
            new Seat(Battlefield: ["Grizzly Bears", "Wastes", "Wastes", "Wastes"]),
            new Seat(Battlefield: ["Sphere of Safety", "Propaganda"]),
            attack: ["Grizzly Bears"], pay: _ => true);

        run.Problems.Should().BeEmpty();
        run.Questions.Should().BeEmpty("three lands can't pay {4}, so there is nothing to ask (CR 508.1g)");
        t.Bob.LifeTotal.Should().Be(20);
    }

    /// <summary>CR 506.5 / 508.1g — after the taxes, the declaration is checked
    /// again: Mogg Flunkies can't attack alone, so when Grizzly Bears' tax
    /// goes unpaid, the Flunkies doesn't attack alone.</summary>
    [Fact]
    public async Task ACreatureThatCantAttackAlone_DoesNotAttackAlone_WhenItsCompanionsTaxGoesUnpaid()
    {
        var faults = new List<string>();
        void OnFault(Exception ex, string where) { lock (faults) faults.Add($"{where}: {ex.Message}"); }
        Majik.Core.Game.EngineDiagnostics.Reported += OnFault;
        try
        {
            var (t, run) = await Play(
                new Seat(Battlefield: ["Mogg Flunkies", "Grizzly Bears", "Wastes", "Wastes", "Wastes", "Wastes"]),
                new Seat(Battlefield: ["Propaganda"]),
                attack: ["Mogg Flunkies", "Grizzly Bears"],
                pay: q => q.Contains("Mogg Flunkies"));

            run.Problems.Should().BeEmpty();
            run.Questions.Should().HaveCount(2);
            t.Bob.LifeTotal.Should().Be(20, "Grizzly Bears was removed for its unpaid tax, and Mogg Flunkies can't attack alone");
            ((Majik.Core.Cards.Permanent)t.In(t.Alice, ZoneType.Battlefield, "Mogg Flunkies")).IsTapped
                .Should().BeFalse("it was taken out of the attack before attackers tap");
            faults.Should().BeEmpty("removing it is the rules working, not an illegal declaration");
        }
        finally
        {
            Majik.Core.Game.EngineDiagnostics.Reported -= OnFault;
        }
    }
}
