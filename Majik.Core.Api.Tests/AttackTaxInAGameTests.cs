using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Random;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #3728 — attack taxes in a real game (CR 508.1d, 508.1g): Propaganda,
/// Ghostly Prison and Sphere of Safety, deck-built, on Bob's battlefield; Alice
/// is a remote seat that declares attackers and is asked to pay the attack's
/// total cost once (CR 508.1h).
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
        Seat alice, Seat bob, string[] attack, Func<string, bool> pay, Action<LiveTable>? setup = null,
        string[]? afterRefusal = null, Action<LiveTable>? refused = null)
    {
        var t = LiveTable.Create(alice, bob);
        setup?.Invoke(t);
        var run = new Run();
        var f = t.Facade;
        var attackSent = false;
        DeclareAttackersCommand Declare(string[] names) => new(names
            .Select(n => new AttackerDeclarationDto(t.In(t.Alice, ZoneType.Battlefield, n).InstanceId, t.Bob.Id))
            .ToList());
        using var sub = f.SubscribePrompts(p =>
        {
            var isAlice = p.PlayerId == f.Alice.Id;
            GameCommand answer;
            if (p.ExpectedKinds.Contains(nameof(DeclareAttackersCommand)) && isAlice && !attackSent)
            {
                attackSent = true;
                answer = Declare(attack);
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
                // A refused attack leaves the prompt open: declare again.
                if (sent is DeclareAttackersCommand)
                {
                    refused?.Invoke(t);
                    _ = f.SubmitAsync(Declare(afterRefusal ?? []) with { PlayerId = p.PlayerId }).ContinueWith(_ => { });
                }
            }, TaskContinuationOptions.OnlyOnFaulted);
        });
        await f.StartFullGameAsync(firstPlayerSlot: 0, maxTurns: 1, rng: new GameRandom(1));
        var game = f.FullGameTask!;
        (await Task.WhenAny(game, Task.Delay(HangGuard.Bound))).Should().BeSameAs(game, "the game finishes");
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
    public async Task ADeclinedTax_ReversesTheAttack()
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

    // CR 508.1h-j — no creature of an attack whose total cannot be paid
    // attacks: the declaration is refused and nothing is tapped for it.
    [Fact]
    public async Task AnAttackWhoseTaxCantBePaid_IsRefused_AndNothingIsTapped()
    {
        var (t, run) = await Play(
            new Seat(Battlefield: ["Grizzly Bears", "Wastes", "Wastes", "Wastes"]),
            new Seat(Battlefield: ["Sphere of Safety", "Propaganda"]),
            attack: ["Grizzly Bears"], pay: _ => true);

        run.Problems.Should().ContainSingle().Which.Should().Contain("can't pay {4}");
        run.Questions.Should().BeEmpty("three lands can't pay {4}, so there is nothing to ask");
        t.Bob.LifeTotal.Should().Be(20);
        t.Alice.Zones.Battlefield.GetCards().OfType<Majik.Core.Cards.Permanent>()
            .Should().OnlyContain(p => !p.IsTapped);
    }

    // CR 508.1h, 732.1 — #4607: two attackers under {2} each with 3 mana. The
    // declaration of both is refused, nothing is tapped for it, and the player
    // declares again.
    [Fact]
    public async Task TwoAttackersWithManaForOne_AreRefused_AndThePlayerDeclaresAgain()
    {
        var tappedAtRefusal = -1;
        var (t, run) = await Play(
            new Seat(Battlefield: ["Grizzly Bears", "Centaur Courser", "Wastes", "Wastes", "Wastes"]),
            new Seat(Battlefield: ["Propaganda"]),
            attack: ["Grizzly Bears", "Centaur Courser"], pay: _ => true,
            afterRefusal: ["Centaur Courser"],
            refused: table => tappedAtRefusal = table.Alice.Zones.Battlefield.GetCards()
                .OfType<Majik.Core.Cards.Permanent>().Count(p => p.IsTapped));

        run.Problems.Should().ContainSingle().Which.Should().Contain("can't pay {4}");
        tappedAtRefusal.Should().Be(0);
        run.Questions.Should().ContainSingle().Which.Should().Contain("{2}").And.Contain("Centaur Courser");
        t.Bob.LifeTotal.Should().Be(17, "the Courser attacked alone");
        t.Alice.Zones.Battlefield.GetCards().OfType<Majik.Core.Cards.Land>().Count(l => l.IsTapped).Should().Be(2);
    }

    // CR 508.1f, 508.1i — an attacking creature is tapped before mana abilities
    // are activated, so it cannot pay for the attack it is in.
    [Fact]
    public async Task AnAttackingManaCreature_CannotPayForItsOwnAttack()
    {
        var (t, run) = await Play(
            new Seat(Battlefield: ["Llanowar Elves", "Wastes"]),
            new Seat(Battlefield: ["Propaganda"]),
            attack: ["Llanowar Elves"], pay: _ => true);

        run.Problems.Should().ContainSingle().Which.Should().Contain("can't pay {2}");
        t.Bob.LifeTotal.Should().Be(20);
    }

    // CR 508.1h, 506.5 — the cost is one total: declined, the whole attack is
    // reversed, so Mogg Flunkies is never left attacking alone.
    [Fact]
    public async Task ADeclinedTotal_ReversesTheWholeAttack_SoNoCreatureIsLeftAttackingAlone()
    {
        using var faults = Majik.Core.Game.EngineDiagnostics.Collect();
        var (t, run) = await Play(
            new Seat(Battlefield: ["Mogg Flunkies", "Grizzly Bears", "Wastes", "Wastes", "Wastes", "Wastes"]),
            new Seat(Battlefield: ["Propaganda"]),
            attack: ["Mogg Flunkies", "Grizzly Bears"], pay: _ => false);

        run.Problems.Should().BeEmpty();
        run.Questions.Should().ContainSingle().Which.Should().Contain("{4}");
        t.Bob.LifeTotal.Should().Be(20);
        t.Alice.Zones.Battlefield.GetCards().OfType<Majik.Core.Cards.Permanent>()
            .Should().OnlyContain(p => !p.IsTapped);
        faults.Faults.Should().BeEmpty("a declined cost is the rules working");
    }
}
