using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Mana;
using Majik.Core.ValueObjects;

namespace Majik.Core.Players.Agents;

/// <summary>
/// What happens when a player asked to pay a cost while a spell or ability
/// resolves does not pay it. Read by the bots to answer the question on its
/// merits (<see cref="PaymentOfferPolicy"/>); a person reads the question.
/// </summary>
public enum UnpaidConsequence
{
    /// <summary>"You may pay ... If you do, ...": not paying only forgoes the
    /// benefit (Lightning Rift, Bloodthirsty Adversary, Mana Vault's untap).</summary>
    ForgoBenefit,

    /// <summary>"Counter target spell unless its controller pays ..." (Mana Leak,
    /// Daze, ward): the payer's spell or ability is countered.</summary>
    SpellCountered,

    /// <summary>"Pay ... If you don't, you lose the game" (the Pact cycle).</summary>
    LoseGame,

    /// <summary>"Sacrifice ... unless you pay ..." (echo, Stasis, Kataki, Gateway
    /// Plaza): the payer loses a permanent.</summary>
    SacrificePermanent,

    /// <summary>"... unless that player pays ...": another player gains
    /// something (Esper Sentinel's draw).</summary>
    OpponentBenefits,

    /// <summary>"... loses N life unless they discard a card" (Painful
    /// Quandary): the payer loses <see cref="PaymentOffer.AtStake"/> life.</summary>
    LoseLife,
}

/// <summary>
/// CR 118.3, 605.3a — a cost a player is asked to pay while a spell or ability
/// resolves ("unless its controller pays {N}", "pay {N}. If you don't",
/// "you may pay {N}. If you do", echo). Asked through
/// <see cref="IPlayerAgent.ChooseToPayAsync"/> only when the payer can pay it
/// from the floating pool and their untapped mana sources together with the
/// other parts; a "yes" is followed by the usual mana prompt.
/// </summary>
/// <param name="Payer">The player asked.</param>
/// <param name="Mana">The mana part (may be <see cref="ManaCost.Zero"/>).</param>
/// <param name="OtherCosts">The parts that are not mana (pay life, discard,
/// sacrifice); paid after the mana.</param>
/// <param name="Source">The card whose effect asks (Mana Leak, the Pact, the
/// echo creature); names the prompt and its mana prompt.</param>
/// <param name="Question">The question shown to a person.</param>
/// <param name="IfUnpaid">What not paying costs the payer.</param>
/// <param name="AtStake">The spell, ability or permanent that not paying
/// loses (the spell Mana Leak targets, the echo creature); null when none.</param>
/// <param name="Intent">The legacy intent classification, for agents that
/// answer through <see cref="IPlayerAgent.ChooseYesNoAsync(string,Cards.BotIntent,CancellationToken)"/>.</param>
public sealed record PaymentOffer(
    Player Payer,
    ManaCost Mana,
    IReadOnlyList<ICost> OtherCosts,
    ICard? Source,
    string Question,
    UnpaidConsequence IfUnpaid,
    object? AtStake,
    BotIntent Intent)
{
    internal ManaSpendContext Spend { get; init; }

    /// <summary>The source's name, for the prompt's label.</summary>
    public string? SourceName => Source?.Name;

    /// <summary>"Counter target spell unless its controller pays": the question
    /// names the spell that is countered otherwise (#3948).</summary>
    public static PaymentOffer CounterUnless(Player payer, ManaCost mana, object countered, ICard? source,
        IReadOnlyList<ICost>? otherCosts = null) =>
        Make(payer, mana, otherCosts, source, $"or {NameOf(countered)} is countered", UnpaidConsequence.SpellCountered, countered, BotIntent.None);

    /// <summary>"Pay ... If you don't, you lose the game."</summary>
    public static PaymentOffer LoseUnless(Player payer, ManaCost mana, ICard? source) =>
        Make(payer, mana, null, source, "or lose the game", UnpaidConsequence.LoseGame, null, BotIntent.None);

    /// <summary>"... loses <paramref name="life"/> life unless they pay / discard ..."
    /// (Painful Quandary).</summary>
    public static PaymentOffer LoseLifeUnless(Player payer, ManaCost mana, int life, ICard? source,
        IReadOnlyList<ICost>? otherCosts = null) =>
        Make(payer, mana, otherCosts, source, $"or lose {life} life", UnpaidConsequence.LoseLife, life, BotIntent.None);

    /// <summary>"Sacrifice ... unless you pay ..." (echo, Stasis, Gateway Plaza).</summary>
    public static PaymentOffer SacrificeUnless(Player payer, ManaCost mana, ICard permanent, ICard? source = null,
        IReadOnlyList<ICost>? otherCosts = null) =>
        Make(payer, mana, otherCosts, source ?? permanent, $"or sacrifice {permanent.Name}", UnpaidConsequence.SacrificePermanent, permanent, BotIntent.None);

    /// <summary>"... unless that player pays ...": <paramref name="otherwise"/>
    /// says what the other player gets ("Esper Sentinel's controller draws a card").</summary>
    public static PaymentOffer OpponentBenefitsUnless(Player payer, ManaCost mana, ICard? source, string otherwise) =>
        Make(payer, mana, null, source, $"or {otherwise}", UnpaidConsequence.OpponentBenefits, null, BotIntent.CostToDecline);

    /// <summary>"You may pay ... If you do, <paramref name="benefit"/>."</summary>
    public static PaymentOffer MayPay(Player payer, ManaCost mana, ICard? source, string benefit, BotIntent intent,
        IReadOnlyList<ICost>? otherCosts = null) =>
        Make(payer, mana, otherCosts, source, $"to {benefit}", UnpaidConsequence.ForgoBenefit, null, intent);

    private static PaymentOffer Make(Player payer, ManaCost mana, IReadOnlyList<ICost>? otherCosts, ICard? source,
        string tail, UnpaidConsequence ifUnpaid, object? atStake, BotIntent intent)
    {
        var others = otherCosts ?? Array.Empty<ICost>();
        // Each part is a verb phrase: "pay {2}", "pay 3 life", "discard a card".
        var parts = new List<string>();
        if (mana.TotalValue > 0) parts.Add($"pay {mana.ToBraceString()}");
        parts.AddRange(others.Select(c => Phrase(c.Description)));
        var what = parts.Count == 0 ? "pay {0}" : string.Join(" and ", parts);
        var prefix = source is null ? "" : $"{source.Name}: ";
        return new PaymentOffer(payer, mana, others, source, $"{prefix}{what} {tail}?", ifUnpaid, atStake, intent);
    }

    // A cost's description as a lower-case verb phrase ("Pay 3 life" -> "pay 3 life").
    private static string Phrase(string description)
    {
        var d = description.Trim().TrimEnd('.');
        return d.Length == 0 ? d : char.ToLowerInvariant(d[0]) + d[1..];
    }

    private static string NameOf(object o) => o switch
    {
        Majik.Core.Spells.ISpell s => s.Card.Name,
        ICard c => c.Name,
        _ => "that ability",
    };
}
