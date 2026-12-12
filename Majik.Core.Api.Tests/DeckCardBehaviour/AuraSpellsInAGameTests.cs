using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4191: an Aura spell cast in a real game targets what it can enchant and
/// enters the battlefield attached to it (CR 303.4a, 608.3, 601.2c). Before,
/// every Aura was cast with no target, entered unattached and was put into
/// the graveyard (CR 704.5m). The Auras cast here are the proved ones
/// (<c>UnimplementedCards.ProvedAuras</c>): each has a test below of every
/// printed line, which its done record names (<c>[Validates]</c>, #4886).
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class AuraSpellsInAGameTests
{
    private static async Task<LiveTable> CastAura(Seat alice, Seat bob, string aura, Func<LiveTable, Guid> target,
        Action<LiveTable>? setUp = null, int maxTurns = 1)
    {
        var t = LiveTable.Create(alice, bob);
        t.PreferTargets.Add(target(t));
        setUp?.Invoke(t);
        await t.RunAsync(t.InMain(() => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, aura))), maxTurns: maxTurns);
        t.Problems.Should().BeEmpty();
        return t;
    }

    private static Permanent OnBattlefield(LiveTable t, Majik.Core.Players.Player p, string name) =>
        (Permanent)p.Zones.Battlefield.GetCards().Single(c => c.Name == name);

    /// <summary>An Aura that is not proved line by line stays refused (owner
    /// decision, 2026-12-07; #4895): Bound in Gold is not offered, and a cast sent
    /// anyway is rejected and leaves it in hand.</summary>
    [Fact]
    public async Task AnUnprovedAura_IsNotOffered_AndACastSentAnywayIsRejected()
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Bound in Gold" }, Battlefield: new[] { "Plains", "Plains", "Plains" }),
            new Seat(Battlefield: new[] { "Grizzly Bears" }));
        var aura = t.In(t.Alice, ZoneType.Hand, "Bound in Gold");
        t.PreferTargets.Add(t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears").InstanceId);
        bool? offered = null;
        var sent = false;
        GameCommand? Alice(PromptDto p)
        {
            if (sent || !t.AliceTurn || !t.IsMain || t.StackCount != 0 || p.LegalActions is null) return null;
            offered = p.LegalActions.CastableCardIds?.Contains(aura.InstanceId) ?? false;
            sent = true;
            return LiveTable.Cast(aura);
        }
        await t.RunAsync(Alice, _ => null, maxTurns: 1);

        offered.Should().BeFalse();
        t.Problems.Should().ContainSingle().Which.Should().Contain("Bound in Gold is not implemented in full");
        t.Alice.Zones.Hand.GetCards().Should().Contain(aura);
    }

    private static IReadOnlyCollection<string> KeywordsOf(Permanent p) =>
        p.ActiveEffects?.Compute(p).Keywords.ToList() ?? new List<string>();

    /// <summary>Ethereal Armor on Alice's Grizzly Bears, with Ghostly Prison
    /// also on her battlefield: "+1/+1 for each enchantment you control" is
    /// +2/+2 (Ghostly Prison and the Armor itself), "and has first strike".</summary>
    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Ethereal Armor", 1)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Ethereal Armor", 2)]
    public async Task EtherealArmor_PumpsPerEnchantment_AndGrantsFirstStrike()
    {
        var t = await CastAura(
            new Seat(Hand: new[] { "Ethereal Armor" }, Battlefield: new[] { "Grizzly Bears", "Ghostly Prison", "Plains" }),
            new Seat(),
            "Ethereal Armor", t => t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears").InstanceId);

        OnBattlefield(t, t.Alice, "Ethereal Armor").AttachedTo!.Name.Should().Be("Grizzly Bears");
        var bears = OnBattlefield(t, t.Alice, "Grizzly Bears");
        bears.GetEffectivePower().Should().Be(4);
        bears.GetEffectiveToughness().Should().Be(4);
        KeywordsOf(bears).Should().Contain("First Strike");
    }

    /// <summary>All That Glitters on Alice's Grizzly Bears with Mind Stone:
    /// "+1/+1 for each artifact and/or enchantment you control" is +2/+2.</summary>
    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("All That Glitters", 1)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("All That Glitters", 2)]
    public async Task AllThatGlitters_PumpsPerArtifactAndEnchantment()
    {
        var t = await CastAura(
            new Seat(Hand: new[] { "All That Glitters" }, Battlefield: new[] { "Grizzly Bears", "Mind Stone", "Plains", "Plains" }),
            new Seat(),
            "All That Glitters", t => t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears").InstanceId);

        var bears = OnBattlefield(t, t.Alice, "Grizzly Bears");
        bears.GetEffectivePower().Should().Be(4);
        bears.GetEffectiveToughness().Should().Be(4);
    }

    /// <summary>Dead Weight on Bob's Grizzly Bears: -2/-2, so the Bears die
    /// (CR 704.5f).</summary>
    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Dead Weight", 1)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Dead Weight", 2)]
    public async Task DeadWeight_KillsATwoTwo()
    {
        var t = await CastAura(
            new Seat(Hand: new[] { "Dead Weight" }, Battlefield: new[] { "Swamp" }),
            new Seat(Battlefield: new[] { "Grizzly Bears" }),
            "Dead Weight", t => t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears").InstanceId);

        t.Bob.Zones.Graveyard.GetCards().Should().Contain(c => c.Name == "Grizzly Bears");
        t.Alice.Zones.Graveyard.GetCards().Should().Contain(c => c.Name == "Dead Weight", "its creature left (CR 704.5m)");
    }

    /// <summary>Madcap Skills on Alice's Grizzly Bears: +3/+0 and menace.</summary>
    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Madcap Skills", 1)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Madcap Skills", 2)]
    public async Task MadcapSkills_PumpsAndGrantsMenace()
    {
        var t = await CastAura(
            new Seat(Hand: new[] { "Madcap Skills" }, Battlefield: new[] { "Grizzly Bears", "Mountain", "Mountain" }),
            new Seat(),
            "Madcap Skills", t => t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears").InstanceId);

        var bears = OnBattlefield(t, t.Alice, "Grizzly Bears");
        bears.GetEffectivePower().Should().Be(5);
        bears.GetEffectiveToughness().Should().Be(2);
        KeywordsOf(bears).Should().Contain("Menace");
    }

    /// <summary>The block prompt of the defending seat, and the refusal of
    /// <paramref name="illegal"/> sent at it before the table's own answer.</summary>
    private sealed class BlockWatch
    {
        public PromptDto? Prompt { get; private set; }
        public string? Refusal { get; private set; }

        public static BlockWatch On(LiveTable t, Func<BlockerDeclarationDto[]>? illegal = null)
        {
            var w = new BlockWatch();
            t.Observe = p =>
            {
                if (w.Prompt is not null || !p.ExpectedKinds.Contains(nameof(DeclareBlockersCommand))) return;
                w.Prompt = p;
                if (illegal is null) return;
                try
                {
                    t.Facade.SubmitAsync(new DeclareBlockersCommand(illegal()) { PlayerId = p.PlayerId }).GetAwaiter().GetResult();
                }
                catch (Exception ex) { w.Refusal = ex.GetBaseException().Message; }
            };
            return w;
        }
    }

    /// <summary>"has menace", in combat (CR 702.111b): Alice's Grizzly Bears
    /// with Madcap Skills attack; Bob's one Hill Giant cannot block them
    /// alone (the block is refused and the prompt asks for two blockers), so
    /// the 5/2 Bears connect.</summary>
    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Madcap Skills", 2)]
    public async Task MadcapSkills_Menace_OneCreatureCannotBlockTheEnchantedCreature()
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Madcap Skills" }, Battlefield: new[] { "Grizzly Bears", "Mountain", "Mountain" }),
            new Seat(Battlefield: new[] { "Hill Giant" }));
        var bears = t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears").InstanceId;
        var giant = t.In(t.Bob, ZoneType.Battlefield, "Hill Giant").InstanceId;
        t.PreferTargets.Add(bears);
        t.Attack.Add(bears);
        var watch = BlockWatch.On(t, () => new[] { new BlockerDeclarationDto(giant, bears) });

        await t.RunAsync(t.InMain(() => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Madcap Skills"))));

        t.Problems.Should().BeEmpty();
        watch.Refusal.Should().Contain("Illegal block").And.Contain("2 or more creatures");
        watch.Prompt!.AttackerBlockRules.Should().ContainSingle(r => r.MinBlockers == 2);
        t.Bob.LifeTotal.Should().Be(15, "the Bears are unblocked and deal 2 + 3");
        t.In(t.Bob, ZoneType.Battlefield, "Hill Giant").Should().NotBeNull();
    }

    /// <summary>"has menace": two creatures can block the enchanted creature
    /// (CR 702.111b), and the 5/2 Bears die to them.</summary>
    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Madcap Skills", 2)]
    public async Task MadcapSkills_Menace_TwoCreaturesCanBlockTheEnchantedCreature()
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Madcap Skills" }, Battlefield: new[] { "Grizzly Bears", "Mountain", "Mountain" }),
            new Seat(Battlefield: new[] { "Hill Giant", "Runeclaw Bear" }));
        var bears = t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears").InstanceId;
        t.PreferTargets.Add(bears);
        t.Attack.Add(bears);
        t.Blocks.Add((t.In(t.Bob, ZoneType.Battlefield, "Hill Giant").InstanceId, bears));
        t.Blocks.Add((t.In(t.Bob, ZoneType.Battlefield, "Runeclaw Bear").InstanceId, bears));

        await t.RunAsync(t.InMain(() => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Madcap Skills"))));

        t.Problems.Should().BeEmpty();
        t.Bob.LifeTotal.Should().Be(20);
        t.Alice.Zones.Graveyard.GetCards().Select(c => c.Name).Should().Contain(new[] { "Grizzly Bears", "Madcap Skills" },
            "the blocked Bears die, and the Aura follows (CR 704.5m)");
    }

    /// <summary>"and has first strike", in combat (CR 702.7b, 510.4):
    /// Alice's Grizzly Bears with Ethereal Armor are 3/3 with first strike.
    /// Blocked by Bob's 3/3 Hill Giant they kill it in the first combat
    /// damage step and take no damage; without first strike both would die.</summary>
    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Ethereal Armor", 2)]
    public async Task EtherealArmor_FirstStrike_KillsTheBlockerBeforeItDealsDamage()
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Ethereal Armor" }, Battlefield: new[] { "Grizzly Bears", "Plains" }),
            new Seat(Battlefield: new[] { "Hill Giant" }));
        var bears = t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears").InstanceId;
        t.PreferTargets.Add(bears);
        t.Attack.Add(bears);
        t.Blocks.Add((t.In(t.Bob, ZoneType.Battlefield, "Hill Giant").InstanceId, bears));

        await t.RunAsync(t.InMain(() => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Ethereal Armor"))));

        t.Problems.Should().BeEmpty();
        t.Bob.Zones.Graveyard.GetCards().Should().Contain(c => c.Name == "Hill Giant");
        var survivor = OnBattlefield(t, t.Alice, "Grizzly Bears");
        survivor.Attachments.Should().ContainSingle(a => a.Name == "Ethereal Armor");
        t.Bob.LifeTotal.Should().Be(20);
    }

    /// <summary>"for each artifact and/or enchantment you control": "you" is
    /// the Aura's controller (CR 109.5). All That Glitters on Bob's Grizzly
    /// Bears counts Alice's Mind Stone and itself, not Bob's Ghostly Prison
    /// and Mind Stone: 4/4.</summary>
    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("All That Glitters", 1)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("All That Glitters", 2)]
    public async Task AllThatGlitters_OnAnOpponentsCreature_CountsItsControllersPermanents()
    {
        var t = await CastAura(
            new Seat(Hand: new[] { "All That Glitters" }, Battlefield: new[] { "Mind Stone", "Plains", "Plains" }),
            new Seat(Battlefield: new[] { "Grizzly Bears", "Ghostly Prison", "Mind Stone" }),
            "All That Glitters", t => t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears").InstanceId);

        var bears = OnBattlefield(t, t.Bob, "Grizzly Bears");
        OnBattlefield(t, t.Alice, "All That Glitters").AttachedTo.Should().BeSameAs(bears);
        bears.GetEffectivePower().Should().Be(4);
        bears.GetEffectiveToughness().Should().Be(4);
    }

    /// <summary>Curiosity on Alice's Grizzly Bears, which attack Bob
    /// unblocked on her first turn: "Whenever enchanted creature deals damage
    /// to an opponent, you may draw a card." Alice is asked (CR 603.5); on
    /// yes she draws one card, on no none. (She has no draw step on the
    /// first turn, so her hand is what Curiosity drew.)</summary>
    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Curiosity", 1)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Curiosity", 2)]
    public async Task Curiosity_AsksYouMay_AndDrawsOnYes(bool yes, int draws)
    {
        var t = await CastAura(
            new Seat(Hand: new[] { "Curiosity" }, Battlefield: new[] { "Grizzly Bears", "Island" }),
            new Seat(),
            "Curiosity", t => t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears").InstanceId,
            setUp: t =>
            {
                t.YesNoAnswer = yes;
                t.Attack.Add(t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears").InstanceId);
            });

        t.Bob.LifeTotal.Should().Be(18);
        CuriosityPrompts(t, t.Alice).Should().Be(1, "\"you may\" is asked of Curiosity's controller");
        t.Alice.Zones.Hand.GetCards().Should().HaveCount(draws);
    }

    /// <summary>CR 109.5: Curiosity's trigger is its own, so "an opponent"
    /// means an opponent of Curiosity's controller. Alice's Curiosity on
    /// Bob's Grizzly Bears: when the Bears hit Alice on Bob's turn, nothing
    /// triggers and nobody draws (Bob draws only in his draw step).</summary>
    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Curiosity", 1)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Curiosity", 2)]
    public async Task Curiosity_OnAnOpponentsCreature_DoesNotTriggerWhenItDamagesYou()
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Curiosity" }, Battlefield: new[] { "Island" }),
            new Seat(Battlefield: new[] { "Grizzly Bears" }));
        var bears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears").InstanceId;
        t.PreferTargets.Add(bears);
        t.BobAttacks.Add((bears, () => t.Alice.Id));
        await t.RunAsync(t.InMain(() => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Curiosity"))), maxTurns: 2);

        t.Problems.Should().BeEmpty();
        ((Permanent)t.In(t.Alice, ZoneType.Battlefield, "Curiosity")).AttachedTo!.InstanceId.Should().Be(bears);
        t.Alice.LifeTotal.Should().Be(18, "Bob's enchanted Bears hit Alice");
        CuriosityPrompts(t, t.Alice).Should().Be(0);
        CuriosityPrompts(t, t.Bob).Should().Be(0);
        t.Alice.Zones.Hand.GetCards().Should().BeEmpty("Alice is not an opponent of Curiosity's controller");
        t.Bob.Zones.Hand.GetCards().Should().HaveCount(1, "Bob's draw step only");
    }

    private static int CuriosityPrompts(LiveTable t, Majik.Core.Players.Player p) =>
        t.Prompts.Count(x => x.PlayerId == p.Id
            && (x.YesNoView?.Question ?? (x.ChoiceView?.Kind == "YesNo" ? x.Label : null))?.Contains("Curiosity") == true);

    /// <summary>Alice casts <paramref name="aura"/> at Bob's or her own
    /// <paramref name="target"/>; while it is on the stack Bob casts
    /// <paramref name="response"/> at the same permanent.</summary>
    private static async Task<LiveTable> CastAuraWithResponse(
        Seat alice, Seat bob, string aura, Func<LiveTable, Guid> target, string response)
    {
        var t = LiveTable.Create(alice, bob);
        var card = t.In(t.Alice, ZoneType.Hand, aura);
        var targetId = target(t);
        t.PreferTargets.Add(targetId);
        bool cast = false, responded = false;
        GameCommand? Alice(PromptDto p)
        {
            if (!cast && t.AliceTurn && t.IsMain && t.StackCount == 0)
            {
                cast = true;
                return LiveTable.Cast(card);
            }
            return null;
        }
        GameCommand? Bob(PromptDto p)
        {
            if (responded || t.Facade.LiveStack.Top is not Majik.Core.Spells.Spell s || !ReferenceEquals(s.Card, card)) return null;
            responded = true;
            return LiveTable.Cast(t.In(t.Bob, ZoneType.Hand, response));
        }
        await t.RunAsync(Alice, Bob, maxTurns: 1);
        responded.Should().BeTrue("Bob responded while the Aura was on the stack");
        return t;
    }

    /// <summary>CR 608.2b, 702.11: Dead Weight targets Bob's Grizzly Bears;
    /// Bob gives the Bears hexproof in response. Dead Weight's only target
    /// is illegal, so it is countered and goes to the graveyard; the Bears
    /// live.</summary>
    [Theory]
    [InlineData("Snakeskin Veil")]
    [InlineData("Tamiyo's Safekeeping")]
    public async Task AnAura_IsCountered_WhenItsTargetGainsHexproofInResponse(string response)
    {
        var t = await CastAuraWithResponse(
            new Seat(Hand: new[] { "Dead Weight" }, Battlefield: new[] { "Swamp" }),
            new Seat(Hand: new[] { response }, Battlefield: new[] { "Grizzly Bears", "Forest" }),
            "Dead Weight", t => t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears").InstanceId, response);

        t.Bob.Zones.Graveyard.GetCards().Should().Contain(c => c.Name == response);
        t.Bob.Zones.Battlefield.GetCards().Should().Contain(c => c.Name == "Grizzly Bears");
        t.Alice.Zones.Battlefield.GetCards().Should().NotContain(c => c.Name == "Dead Weight");
        t.Alice.Zones.Graveyard.GetCards().Should().Contain(c => c.Name == "Dead Weight", "it was countered on resolution");
        OnBattlefield(t, t.Bob, "Grizzly Bears").Attachments.Should().BeEmpty();
    }

    /// <summary>CR 303.4a, 601.2c: Daybreak Coronet enchants only a creature
    /// with another Aura attached, a restriction the engine does not read
    /// (#4895). It is not offered as castable, and a cast sent anyway does
    /// not attach it to a bare Grizzly Bears.</summary>
    [Fact]
    public async Task DaybreakCoronet_WithNoEnchantedCreature_IsNotCastable_AndNeverAttaches()
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Daybreak Coronet" }, Battlefield: new[] { "Grizzly Bears", "Plains", "Plains", "Plains" }),
            new Seat());
        var coronet = t.In(t.Alice, ZoneType.Hand, "Daybreak Coronet");
        bool? offered = null;
        var sent = false;
        GameCommand? Alice(PromptDto p)
        {
            if (sent || !t.AliceTurn || !t.IsMain || t.StackCount != 0 || p.LegalActions is null) return null;
            offered = p.LegalActions.CastableCardIds?.Contains(coronet.InstanceId) ?? false;
            sent = true;
            return LiveTable.Cast(coronet);
        }
        await t.RunAsync(Alice, _ => null, maxTurns: 1);

        offered.Should().BeFalse("no creature has another Aura attached (CR 303.4a)");
        t.Alice.Zones.Battlefield.GetCards().Should().NotContain(c => c.Name == "Daybreak Coronet");
    }
}
