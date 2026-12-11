using Majik.Core.Abilities;
using Majik.Core.Api.Tests.Families;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.Tokens;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;

namespace Majik.Core.Api.Tests.NodePilot;

/// <summary>The permanents a pilot proof builds: each is a real card or token of the game with the traits it was asked for, placed as
/// if it had been there since an earlier turn. The traits are what the proof knows about it; the engine's answers are compared with
/// them (line-shape proof design 4.2, the filter row).</summary>
public sealed class Zoo(Scene scene, Func<bool, Player> seat, bool exchangeOwners)
{
    private static readonly ManaColor[] Colors = [ManaColor.White, ManaColor.Blue, ManaColor.Black, ManaColor.Red, ManaColor.Green];

    /// <summary>The creature type that the permanent a source is attached to and what shares a type with it have.</summary>
    public const Majik.Core.Cards.Types.CardSubtype HostType = Majik.Core.Cards.Types.CardSubtype.Sliver;

    private int _count;

    public IList<(Permanent Object, Traits Traits)> All { get; } = [];

    /// <summary>The name of the ability's source, which an object "with the same name as it" is given (CR 201.2a).</summary>
    public string SourceName { get; set; } = "";

    /// <summary>The player an object is under: "you" for <paramref name="mine"/>, else an opponent.</summary>
    public Player Seat(bool mine) => seat(mine);

    public Permanent Make(Traits traits)
    {
        var game = scene.Game;
        var controller = seat(traits.Mine);
        // A stolen object (controller is not the owner) tells "you control" from "you own" (CR 108.3, 109.5).
        var owner = exchangeOwners ? seat(!traits.Mine) : controller;
        var probe = $"Probe {(char)('A' + _count % 26)}{_count++}";
        var name = traits.Name ?? (traits.SameName ? SourceName : probe);
        var supertypes = traits.Supertypes.ToArray();
        // What the source is attached to, and what shares a creature type with it, have the type the proofs give them for the purpose.
        var subtypes = (traits.IsHost || traits.SharesHost ? traits.Subtypes.Append(HostType) : traits.Subtypes).Distinct().ToArray();
        // A +1/+1 counter is counted in the power and toughness the traits say: the object is built with it taken off.
        var plus = traits.Counters.Contains("+1/+1") ? 1 : 0;
        var minus = traits.Counters.Contains("-1/-1") ? 1 : 0;
        var (power, toughness) = (traits.Power - plus + minus, traits.Toughness - plus + minus);
        var cost = string.Concat(Colors.Where(traits.Colors.Contains).Select(c => $"{{{Symbol(c)}}}"));
        Permanent made;
        if (traits.Token && !traits.Is(CardType.Creature))
        {
            // The token that is no creature (CR 111.10): a Clue.
            made = TokenFactory.CreateClue(controller, game.Services.Zones);
        }
        else if (traits.Token)
        {
            made = TokenFactory.CreateOnBattlefield(
                new TokenFactory.TokenSpec(name, power, toughness, subtypes, traits.Keyword is null ? null : [Capitalise(traits.Keyword)],
                    [.. traits.Colors], ExtraTypes: [.. traits.Extra], Supertypes: supertypes),
                controller, game.Services.Zones);
            made.ClearSummoningSickness();
        }
        else
        {
            Permanent card = traits.Type switch
            {
                CardType.Creature => new Creature(name, cost, power, toughness, supertypes, subtypes),
                CardType.Artifact => new Artifact(name, cost, supertypes, subtypes),
                CardType.Enchantment => new Enchantment(name, cost, supertypes, subtypes),
                CardType.Land => new Land(name, supertypes, subtypes),
                CardType.Planeswalker => new Planeswalker(name, cost, 3, supertypes, subtypes),
                _ => throw new InvalidOperationException($"{traits.Type} is no permanent type the zoo builds."),
            };
            foreach (var extra in traits.Extra) ((Card)card).AddCardType(extra);
            if (traits.Keyword is { } keyword)
                card.AddAbility(new KeywordAbility(Capitalise(keyword), card, owner, keyword == "toxic" ? 1 : null));
            card.SetOwner(owner);
            card.SetController(owner);
            game.Place(owner, card);
            if (!ReferenceEquals(owner, controller)) game.Services.Effects.Register(ControlEffects.Gain(card, controller));
            card.ClearSummoningSickness();
            made = card;
        }

        foreach (var kind in traits.Counters)
            Majik.Core.Services.CountersService.Add(made, kind == "+1/+1" ? Majik.Core.Counters.CounterType.PlusOnePlusOne : Majik.Core.Counters.CounterType.MinusOneMinusOne, 1);
        if (traits.Tapped) made.Tap();
        if (traits.Commander) game.Game.Commanders.Designate(made, owner, cards: null);
        All.Add((made, traits));
        foreach (var attached in traits.Attached)
        {
            if (attached == CardSubtype.Aura)
            {
                var aura = new Enchantment($"Probe Aura {_count++}", "", subtypes: [CardSubtype.Aura]);
                aura.AddAbility(new KeywordAbility("Enchant permanent", aura, controller));
                aura.SetOwner(controller);
                aura.SetController(controller);
                game.Services.Zones.PutNewObjectOntoBattlefield(aura, controller, auraEntry: AuraEntry.AttachedTo(made));
            }
            else Equip(made, attached, traits.Mine);
        }
        return made;
    }

    // An Equipment of the same player's, attached to it (CR 301.5): an object of the scene like any other.
    private void Equip(Permanent bearer, Majik.Core.Cards.Types.CardSubtype type, bool mine)
    {
        if (type != Majik.Core.Cards.Types.CardSubtype.Equipment)
            throw new InvalidOperationException($"The zoo attaches no {type}.");
        var equipment = Make(new Traits
        {
            Type = CardType.Artifact, TypeAsked = true, Mine = mine,
            Subtypes = new HashSet<Majik.Core.Cards.Types.CardSubtype> { type },
        });
        equipment.AttachTo(bearer);
    }

    /// <summary>Attackers and blockers are declared after every object is placed: one attacking player at a time (CR 506.2).</summary>
    public void Fight(Permanent? blockedSource = null)
    {
        var attackers = All.Where(o => o.Traits.Attacking).Select(o => o.Object).ToList();
        Permanent? otherAttacker = null;
        if (blockedSource is not null)
        {
            var controller = blockedSource.Controller!;
            otherAttacker = scene.Game.Place(controller, new Creature($"Probe attacker {_count++}", "", 1, 1));
            attackers.AddRange([blockedSource, otherAttacker]);
        }
        if (attackers.Count > 0)
        {
            var attacking = attackers[0].Controller!;
            if (attackers.Any(a => !ReferenceEquals(a.Controller, attacking)))
                throw new InvalidOperationException("Only one player attacks in a combat (CR 506.2).");
            var defending = seat(!ReferenceEquals(attacking, seat(true)));
            LiveAttack.Declare(attacking, defending, [.. attackers]);
        }

        // A blocked creature has a blocker: one of the defending player's (CR 509.1h).
        foreach (var blocked in All.Where(o => o.Traits.Blocked).ToList())
        {
            var defender = !ReferenceEquals(blocked.Object.Controller, seat(true));
            Make(new Traits { Mine = defender, Blocking = true, Blocks = blocked.Object });
        }

        var blockers = All.Where(o => o.Traits.Blocking && o.Traits.Blocks is null).ToList();
        foreach (var (blocker, traits) in All.Where(o => o.Traits.Blocks is not null).ToList())
            LiveAttack.Block(blocker, traits.Blocks!);
        if (blockers.Count > 0)
        {
            var blockerSeat = blockers[0].Object.Controller!;
            Permanent? attacked = attackers.Count > 0 ? attackers[0] : null;
            if (attacked is null)
            {
                // A blocker needs an attacker of the other side to block.
                var other = seat(!ReferenceEquals(blockerSeat, seat(true)));
                attacked = scene.Game.Place(other, new Creature($"Probe attacker {_count++}", "", 1, 1));
                LiveAttack.Declare(other, blockerSeat, attacked);
            }

            foreach (var (blocker, traits) in blockers)
                LiveAttack.Block(blocker, traits.BlocksSource ? blockedSource! : otherAttacker ?? attacked);
        }
    }

    private static string Capitalise(string word) => char.ToUpperInvariant(word[0]) + word[1..];

    private static char Symbol(ManaColor color) => color switch
    {
        ManaColor.White => 'W',
        ManaColor.Blue => 'U',
        ManaColor.Black => 'B',
        ManaColor.Red => 'R',
        ManaColor.Green => 'G',
        _ => throw new InvalidOperationException(color.ToString()),
    };
}
