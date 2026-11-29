using System.Reflection;
using FluentAssertions;
using Majik.Core.Api;
using Majik.Core.Game;
using Majik.Core.Players.Agents;
using Xunit;

namespace Majik.Bot.Tests.FullGameGate;

/// <summary>
/// Review of #3905 — the bot chooses from <see cref="OfferedPriorityActions"/>,
/// so an action the engine offers a person but that list drops is one the bot
/// can never take. At every priority in real games, each land, cast option and
/// non-mana ability in the person's list (<see cref="PriorityLegalActions"/>)
/// is exactly one offered action; mana abilities are paid while casting (CR
/// 605.3a) and are the only ones left out.
/// </summary>
[Collection(HandlerHookCollection.Name)]
public sealed class OfferedActionsAreTheWholeOfferTests
{
    public class Audit : DispatchProxy
    {
        public IPlayerAgent Inner = null!;
        public List<string> Mismatches = new();
        public int[] Checked = new int[1];
        protected override object? Invoke(MethodInfo? m, object?[]? args)
        {
            if (m!.Name == nameof(IPlayerAgent.ChoosePriorityActionAsync)) Check((GameContext)args![0]!);
            try { return m.Invoke(Inner, args); }
            catch (TargetInvocationException e) when (e.InnerException != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
                throw;
            }
        }

        private void Check(GameContext ctx)
        {
            var layers = ctx.AllPlayers.SelectMany(p => p.Zones.Battlefield.GetCards()).OfType<Majik.Core.Cards.Permanent>()
                .Select(p => p.ActiveEffects).FirstOrDefault(e => e != null);
            var dto = PriorityLegalActions.Build(ctx, layers);
            var offered = OfferedPriorityActions.For(ctx, layers);
            var expected = (
                Lands: dto.PlayableLandIds.Count,
                Casts: dto.CastOptions?.Count ?? 0,
                Abilities: dto.ActivatableAbilities.Count(a => a.Kind != PriorityLegalActions.ManaKind));
            var actual = (
                Lands: offered.OfType<PriorityAction.PlayLand>().Count(),
                Casts: offered.OfType<PriorityAction.CastSpell>().Count(),
                Abilities: offered.Count(a => a is PriorityAction.ActivateAbility or PriorityAction.ActivateLoyaltyAbility));
            lock (Mismatches)
            {
                Checked[0]++;
                if (expected != actual) Mismatches.Add($"{ctx.Self.Name}: offered {expected}, listed {actual}");
            }
        }
    }

    [Fact]
    public async Task EveryOfferedAction_IsOneTheBotCanChoose()
    {
        var mismatches = new List<string>();
        var checkedCount = new int[1];
        var decks = new[] { "Yawg", "Burn", "Affinity", "EsperBlink", "LivingEnd", "GrixisReanimator", "EldraziTron", "DomainZoo" };
        for (var i = 0; i < decks.Length; i++)
        {
            var game = new GateGame(decks[i], decks[(i + 3) % decks.Length], i + 1);
            await FullGameGateRunner.RunAsync(game, 30, TimeSpan.FromSeconds(90), facade =>
            {
                foreach (var (p, deck) in new[] { (facade.Alice, game.DeckA), (facade.Bob, game.DeckB) })
                {
                    var proxy = DispatchProxy.Create<IPlayerAgent, Audit>();
                    var audit = (Audit)(object)proxy;
                    audit.Inner = new BotPlayerAgent(p, new BotConfig(deck, RandomSeed: game.Seed));
                    audit.Mismatches = mismatches;
                    audit.Checked = checkedCount;
                    if (ReferenceEquals(p, facade.Alice)) facade.ReplaceAliceAgent(proxy); else facade.ReplaceBobAgent(proxy);
                }
            });
        }

        checkedCount[0].Should().BeGreaterThan(100, "the games reached many priority decisions");
        mismatches.Should().BeEmpty("every land, cast option and non-mana ability the engine offers is an action the bot can choose");
    }
}
