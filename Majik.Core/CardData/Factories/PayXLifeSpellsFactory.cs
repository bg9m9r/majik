using Majik.Core.Abilities;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.Zones;
using Majik.Core.Services;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// The spells whose X is "As an additional cost to cast this spell, pay X
/// life." (CR 601.2b, 601.2f, 119.4). X is announced with the cast and paid as
/// life by <see cref="PayXLifeAdditionalCost"/>; only Bond of Agony also has
/// {X} in its mana cost. Toxic Deluge, the fourth card of the class, keeps its
/// own factory (<see cref="ToxicDelugeFactory"/>).
/// </summary>
[CardName(ViciousRivalry)]
[CardName(BondOfAgony)]
[CardName(FixWhatsBroken)]
public static class PayXLifeSpellsFactory
{
    public const string ViciousRivalry = "Vicious Rivalry";
    public const string BondOfAgony = "Bond of Agony";
    public const string FixWhatsBroken = "Fix What's Broken";

    public static Sorcery Create(Player owner) => Create(owner, ViciousRivalry);

    public static Sorcery Create(Player owner, string cardName)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var cost = cardName switch
        {
            ViciousRivalry => "{2}{B}{G}",
            BondOfAgony => "{X}{B}",
            FixWhatsBroken => "{2}{W}{B}",
            _ => throw new ArgumentException($"PayXLifeSpellsFactory does not serve '{cardName}'.", nameof(cardName)),
        };
        var card = new Sorcery(cardName, cost);
        card.SetOwner(owner);
        card.SetController(owner);
        return card;
    }

    /// <summary>The live cast path's definition (<see cref="NamedSpellDefinitions"/>).</summary>
    public static SpellDefinition Definition(SpellBindContext ctx) =>
        new(Array.Empty<string>(), HasVariableX: true, Array.Empty<TargetRequest>(),
            p => Resolve(ctx, p.AllPlayers ?? ctx.Players ?? new[] { ctx.Caster }, p.X ?? 0),
            AdditionalCosts: new IAdditionalCost[] { new PayXLifeAdditionalCost() })
        {
            // CR 107.3 — only Bond of Agony's mana cost has {X}.
            XInManaCost = ctx.Entity.Name == BondOfAgony,
        };

    private static IReadOnlyList<IEffect> Resolve(SpellBindContext ctx, IReadOnlyList<Player> players, int x) =>
        ctx.Entity.Name switch
        {
            ViciousRivalry => new IEffect[]
            {
                // "Destroy all artifacts and creatures with mana value X or less." (CR 701.7)
                new Effect($"{ViciousRivalry}: destroy all artifacts and creatures with mana value {x} or less", async rc =>
                {
                    var doomed = ApnapOrdering.PlayersThisTurn(players).SelectMany(pl => pl.Zones.Battlefield.GetCards()).OfType<Permanent>()
                        .Where(p => (p.HasType(CardType.Artifact) || p.IsEffectivelyCreature())
                                    && p.ManaCostValue.TotalValue <= x)
                        .ToList();
                    await OracleSpellBinder.MoveToGraveyardAsync(doomed.ToList<ICard>(), ZoneMoveReason.Destroy, rc).ConfigureAwait(false);
                }),
            },
            BondOfAgony => new IEffect[]
            {
                // "Each other player loses X life." (CR 119.3)
                new Effect($"{BondOfAgony}: each other player loses {x} life", () =>
                {
                    if (x <= 0) return;
                    using var change = Fx.ChangeTogether(ctx.Caster);
                    foreach (var pl in ApnapOrdering.PlayersThisTurn(players).Where(pl => !ReferenceEquals(pl, ctx.Caster))) Fx.LoseLife(pl, x);
                }),
            },
            FixWhatsBroken => new IEffect[]
            {
                // "Return each artifact and creature card with mana value X
                // from your graveyard to the battlefield."
                new Effect($"{FixWhatsBroken}: return each artifact and creature card with mana value {x}", () =>
                {
                    var cards = ctx.Caster.Zones.Graveyard.GetCards().OfType<Card>()
                        .Where(c => (c.HasType(CardType.Artifact) || c.HasType(CardType.Creature))
                                    && c.ManaCostValue.TotalValue == x)
                        .ToList();
                    foreach (var c in cards) Fx.ReturnFromGraveyardToBattlefield(c, ctx.Caster, ctx.Zones);
                }),
            },
            _ => Array.Empty<IEffect>(),
        };
}
