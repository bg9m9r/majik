using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Counters;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Api.Tests.IndependentReprove;

/// <summary>
/// Small helpers for the independent re-proof probes (Majik-Gaming-LLC/majik#3825,
/// #3827). Every probe plays a real game through <see cref="LiveTable"/>:
/// cards are built by the dispatcher from deck shells, and every action is a
/// wire command a client could send. The helpers only find ids and read state.
/// </summary>
internal static class ReproveKit
{
    public static ICard Bf(this LiveTable t, Player p, string name) => t.In(p, ZoneType.Battlefield, name);

    public static ICard Hand(this LiveTable t, Player p, string name) => t.In(p, ZoneType.Hand, name);

    public static IEnumerable<ICard> Cards(this Player p, ZoneType zone) => p.Zones.GetZone(zone).GetCards();

    public static bool Has(this Player p, ZoneType zone, string name) => p.Cards(zone).Any(c => c.Name == name);

    public static int Count(this Player p, ZoneType zone) => p.Zones.GetZone(zone).GetCards().Count();

    /// <summary>The <paramref name="index"/>-th activated (non-mana, non-loyalty) ability of a card.</summary>
    public static ActivateAbilityCommand Act(ICard card, int index = 0) =>
        new(card.InstanceId, card.Abilities.OfType<IActivatedAbility>().ElementAt(index).Id);

    public static ActivateLoyaltyAbilityCommand Loyalty(ICard card, int change) =>
        new(card.InstanceId, card.Abilities.OfType<LoyaltyAbility>().First(a => a.LoyaltyChange == change).Id);

    public static int Plus(ICard c) => ((Permanent)c).Counters.Count(CounterType.PlusOnePlusOne);

    public static int Minus(ICard c) => ((Permanent)c).Counters.Count(CounterType.MinusOneMinusOne);

    public static bool Tapped(ICard c) => ((Permanent)c).IsTapped;

    public static Creature Cr(ICard c) => (Creature)c;

    /// <summary>The activatable non-mana abilities the prompt offers for a card.</summary>
    public static IEnumerable<AbilityRefDto> Offered(PromptDto p, ICard card, string kind = "Activated") =>
        (p.LegalActions?.ActivatableAbilities ?? Array.Empty<AbilityRefDto>())
            .Where(a => a.PermanentInstanceId == card.InstanceId && a.Kind == kind);

    public static bool Castable(PromptDto p, ICard card) =>
        p.LegalActions?.CastableCardIds.Contains(card.InstanceId) == true;

    public static CastOptionDto? Option(PromptDto p, ICard card, string kind) =>
        p.LegalActions?.CastOptions?.FirstOrDefault(o => o.CardInstanceId == card.InstanceId && o.Kind == kind);

    public static CastSpellCommand Cast(ICard card, int? x = null, string? option = null) =>
        new(card.InstanceId, Array.Empty<Guid>(), x, null, option);

    /// <summary>The problems a probe tolerates: none.</summary>
    public static void NoProblems(LiveTable t) =>
        Xunit.Assert.True(t.Problems.Count == 0, "problems: " + string.Join(" | ", t.Problems));
}
