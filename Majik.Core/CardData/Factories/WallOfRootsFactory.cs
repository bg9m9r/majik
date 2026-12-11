using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.ValueObjects;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Wall of Roots (Mirrodin and many reprints).
///
/// Creature — Plant Wall, mana cost {1}{G}, 0/5.
/// Oracle text:
///   "Defender.
///    Put a -0/-1 counter on Wall of Roots: Add {G}. Activate only once
///    each turn."
///
/// ## Implemented (v1)
/// - Card identity: 0/5 Creature — Plant Wall, mana cost {1}{G}.
/// - <b>Defender keyword</b> (CR 702.3) — wired as a
///   <see cref="KeywordAbility"/> marker so <see cref="Majik.Core.Combat.CombatAbilities.HasDefender"/>
///   surfaces it (combat block legality treats the card as a blocker only).
/// - <b>Mana ability</b>: "Put a -0/-1 counter on Wall of Roots: Add {G}."
///   <see cref="ManaAbility"/> built on the new no-tap overload (the
///   permanent's printed cost contains no {T}; the entire cost is the
///   place-counter-on-self side-effect). The
///   <c>additionalCostPayer</c> stamps one
///   <see cref="CounterType.MinusZeroMinusOne"/> on Wall of Roots, which
///   under <see cref="Majik.Core.Effects.ContinuousEffectsService"/>'s
///   layer 7c rule reduces its toughness by 1 (CR 122.1g — counter type
///   handler extended this PR).
/// - <b>"Activate only once each turn"</b> (CR 602.5b) —
///   <see cref="ManaAbility.OnceEachTurnLine"/>.
///
/// ## Source-of-truth — toughness reduction
/// The toughness reduction on a -0/-1 counter is layered (CR 613 layer
/// 7c) — to observe it, the Wall must have an
/// <see cref="Majik.Core.Effects.ContinuousEffectsService"/> wired into
/// <see cref="Creature.ActiveEffects"/>. Without a service the printed
/// 0/5 surfaces unmodified (same posture as +1/+1 / -1/-1 counters on a
/// vanilla creature — see <c>CounterPTTests</c>). The SBA layer treats
/// the working toughness uniformly (<see cref="Creature.IsDead"/> reads
/// <see cref="Creature.Toughness"/>), so a Wall with 5 -0/-1 counters
/// and a wired <c>ActiveEffects</c> service reads toughness 0 and dies
/// on the next SBA pass (CR 704.5f).
///
/// ## Deferred (v1 gaps)
/// - <b>Player-driven activation prompt</b>: the once-per-turn gate
///   only enforces legality, not willingness — the bot's source-picker
///   may pick the ability when it needs {G}, same posture as Aether
///   Hub's {T},Pay{E} mana ability. CR 605.1 mana ability — no stack,
///   no priority pass.
/// - <b>Cleanup-step counter removal</b>: -0/-1 counters persist
///   permanently on Wall of Roots (Wall of Roots' printed wording does
///   NOT cycle them off in the cleanup step — they accumulate across
///   turns). No deferred work; behaviour matches the printed card.
/// </summary>
[CardName("Wall of Roots")]
public static class WallOfRootsFactory
{
    public const string CardName = "Wall of Roots";
    public const string PrintedManaCost = "{1}{G}";
    public const int Power = 0;
    public const int Toughness = 5;

    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            name: CardName,
            manaCost: PrintedManaCost,
            power: Power,
            toughness: Toughness,
            subtypes: new[] { CardSubtype.Plant, CardSubtype.Wall });
        Permanent abilitySource = card;

        card.SetOwner(owner);
        card.SetController(owner);

        // CR 702.3 — Defender keyword marker. Wired so
        // CombatAbilities.HasDefender surfaces it for block-legality
        // (BlockLegality.cs reads this via the KeywordAbility-marker
        // fallback path).
        card.AddAbility(new KeywordAbility("Defender", card, owner));

        // ----------------------------------------------------------------
        // Mana ability — "Put a -0/-1 counter on Wall of Roots: Add {G}."
        //
        // CR 605.1 — mana ability (no stack). The activation cost is the
        // place-counter-on-self side-effect; there is NO {T} component
        // (the no-tap ManaAbility overload). CR 602.5b — OnceEachTurnLine is
        // the once-per-turn limit. The
        // additionalCostPayer stamps a -0/-1 counter; layer 7c on the wired ContinuousEffectsService
        // reduces toughness by 1 (CR 122.1g).
        // ----------------------------------------------------------------
        card.AddAbility(new ManaAbility(
            source: card,
            controller: owner,
            manaGenerated: ManaCost.Parse("{G}"),
            canActivateCheck: ManaRead.Cost(static () => true),
            additionalCostPayer: ManaAbilityCosts.PlacesCounter(CounterType.MinusZeroMinusOne, "Puts a -0/-1 counter on it", _ =>
                CountersService.Add(abilitySource, CounterType.MinusZeroMinusOne, 1, byEffect: false)), // a cost (CR 614.16)
            tapsAsCost: false)
        {
            OnceEachTurnLine = "Put a -0/-1 counter on this creature: Add {G}.",
        });

        return card;
    }
}
